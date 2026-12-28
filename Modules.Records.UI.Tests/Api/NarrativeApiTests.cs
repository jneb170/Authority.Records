using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// One narrative through the HTTP API (roadmap 1.25, slice A): read, edit under its own lock, delete and restore,
/// sending the requests the narrative editor sends.
/// </summary>
public sealed class NarrativeApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_LocksEditsAndReleases_Supervisor_DeletesAndRestores()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await AddNarrativeAsync(officer, await CreateIncidentAsync(officer));

        var read = await JsonAsync(await officer.GetAsync($"/api/v1/narratives/{id}"));
        Assert.Equal("Statement", read.GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/narratives/{id}/lock/renew")).StatusCode);
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/narratives/{id}", new { title = "Statement (amended)", content = "The witness saw a blue car." }));
        Assert.Equal("Statement (amended)", saved.GetProperty("title").GetString());
        Assert.Equal("The witness saw a blue car.", saved.GetProperty("content").GetString());
        Assert.Equal(officerAccount.UserId, saved.GetProperty("lockedByUserId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/narratives/{id}/lock")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.DeleteAsync($"/api/v1/narratives/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/narratives/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/narratives/{id}")).StatusCode);

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/narratives/{id}/restore"));
        Assert.Equal("The witness saw a blue car.", restored.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Save_WithTooLongATitle_Is400WithTheValidatorsFieldName()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await AddNarrativeAsync(officer, await CreateIncidentAsync(officer));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);

        var problem = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/narratives/{id}", new { title = new string('t', 201), content = "x" }),
            HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("Title", out _), problem.GetRawText());
    }

    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_SaveIs409NamingTheHolder()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await AddNarrativeAsync(holder, await CreateIncidentAsync(holder));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);

        var problem = await Problem.ReadAsync(await other.SaveAsync($"/api/v1/narratives/{id}", new { title = "Mine", content = "Mine" }),
            HttpStatusCode.Conflict);

        Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Contains(holderAccount.DisplayName, problem.GetProperty("detail").GetString());
    }

    /// <summary>
    /// 1.25 PR 6: a narrative is not deleted while another user edits it under its lock (their save would fail with
    /// not found): the lock refusal, naming the holder and saying whether the caller may take the lock over. Once the
    /// holder releases it, the delete goes through.
    /// </summary>
    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_DeleteIs409NamingTheHolder_AndDeletesNothing()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await AddNarrativeAsync(holder, await CreateIncidentAsync(holder));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);

        var problem = await Problem.ReadAsync(await supervisor.DeleteAsync($"/api/v1/narratives/{id}"), HttpStatusCode.Conflict);

        Assert.Equal("record.locked", Problem.Code(problem));
        Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(problem.GetProperty("canTakeOver").GetBoolean());
        var saved = await JsonAsync(await holder.SaveAsync($"/api/v1/narratives/{id}", new { title = "Statement", content = "Still mine." }));
        Assert.Equal("Still mine.", saved.GetProperty("content").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/narratives/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/narratives/{id}")).StatusCode);
    }

    [Fact]
    public async Task ReadOnlyRole_Gets403ForChanges()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst));
        var id = await AddNarrativeAsync(officer, await CreateIncidentAsync(officer));

        Assert.Equal(HttpStatusCode.OK, (await analyst.GetAsync($"/api/v1/narratives/{id}")).StatusCode);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await analyst.PostAsync($"/api/v1/narratives/{id}/lock"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await analyst.SaveAsync($"/api/v1/narratives/{id}", new { title = "x", content = "x" }), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task AnotherAgencysNarrative_IsNotFound_NotData()
    {
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var supervisorB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var secret = $"secret-{Guid.NewGuid():N}";
        var id = await AddNarrativeAsync(officerA, await CreateIncidentAsync(officerA), secret);

        foreach (var response in new[]
        {
            await supervisorB.GetAsync($"/api/v1/narratives/{id}"),
            await supervisorB.PostAsync($"/api/v1/narratives/{id}/lock"),
            await supervisorB.SaveAsync($"/api/v1/narratives/{id}", new { title = "x", content = "x" }),
            await supervisorB.DeleteAsync($"/api/v1/narratives/{id}"),
            await supervisorB.PostAsync($"/api/v1/narratives/{id}/restore"),
            await supervisorB.PostAsync($"/api/v1/narratives/{id}/lock/take-over", new { reason = "Not mine" }),
        })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.DoesNotContain(secret, problem.GetRawText());
        }

        Assert.Equal(secret, (await JsonAsync(await officerA.GetAsync($"/api/v1/narratives/{id}"))).GetProperty("content").GetString());
    }

    [Fact]
    public async Task OnAClosedReport_ASupplementIsTheCasesAndItsAuthors_WhereTheAgencyKeepsTheCasesRule()
    {
        // Under the Case choice of who writes supplements (post-MVP item 3), as before it: on a closed report only the case's
        // investigator or a supervisor writes, their own supplements, never a delete. The commands hold that rule, so the
        // API does too.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.SupplementWriting, SupplementWriters.Case);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        // An agency of its own holds the default roles, where case.supervise is the administrator's and the investigations
        // supervisor's, not the patrol supervisor's: the administrator works every case here.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var otherSupervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var incidentId = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/open")); // the agency's case queue opens a case
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/close"));

        var notOnTheCase = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Follow-up", content = "Canvass done", asSupplement = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.supplement.case", Problem.Code(notOnTheCase));

        var supplement = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Follow-up", content = "Canvass done", asSupplement = true }), HttpStatusCode.Created);
        var id = supplement.GetProperty("id").GetGuid();

        foreach (var (client, response, code) in new[]
        {
            (officer, await officer.SaveAsync($"/api/v1/narratives/{id}", new { title = "Follow-up", content = "Rewritten" }), "incident.supplement.case"),
            (officer, await officer.PostAsync($"/api/v1/narratives/{id}/lock"), "incident.supplement.case"),
            (otherSupervisor, await otherSupervisor.SaveAsync($"/api/v1/narratives/{id}", new { title = "Follow-up", content = "Rewritten" }), "incident.supplement.author"),
            (supervisor, await supervisor.DeleteAsync($"/api/v1/narratives/{id}"), "incident.supplement.remove"),
        })
        {
            Assert.Equal(code, Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity)));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);
        var saved = await JsonAsync(await supervisor.SaveAsync($"/api/v1/narratives/{id}", new { title = "Follow-up", content = "Canvass done; no witnesses" }));
        Assert.Equal("Canvass done; no witnesses", saved.GetProperty("content").GetString());
    }

    [Fact]
    public async Task ByDefault_TheReportsWriterSupplementsItsClosedReport_AndAnOfficerOnNeitherReportNorCaseIsToldWho()
    {
        // The default choice (Involved, post-MVP item 3): the officer who wrote the report writes a supplement on it once it is
        // closed, without working its case; another patrol officer, whose incident.write reaches only their own reports, is refused, and the
        // report's review and actions say so before anything is typed.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var otherOfficer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incidentId = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/close"));

        var mine = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/review"));
        Assert.True(mine.GetProperty("actions").GetProperty("canWriteSupplement").GetBoolean());
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Supplement", content = "Owner called back with serial numbers.", asSupplement = true }), HttpStatusCode.Created);

        var theirs = await JsonAsync(await otherOfficer.GetAsync($"/api/v1/incidents/{incidentId}/actions"));
        Assert.False(theirs.GetProperty("writeSupplement").GetProperty("allowed").GetBoolean());
        Assert.Equal("incident.supplement.writer", theirs.GetProperty("writeSupplement").GetProperty("code").GetString());
        var refused = await Problem.ReadAsync(await otherOfficer.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Supplement", content = "Text", asSupplement = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.supplement.writer", Problem.Code(refused));
    }

    [Fact]
    public async Task ASupplementWrittenOnAClosedReport_IsItsWritersToFinish_UntilSubmitted()
    {
        // Post-MVP item 3, PR 2: the home page's "My supplements to finish". Only supplements are reviewed here, so the report
        // opens and closes without review and the supplement written on it waits to be submitted.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Supplement);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var otherOfficer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incidentId = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/close"));
        var supplement = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Supplement", content = "Owner called back with serial numbers.", asSupplement = true }), HttpStatusCode.Created);
        var narrativeId = supplement.GetProperty("id").GetGuid();

        const string route = "/api/v1/incidents/reviews/supplements/to-finish";
        var page = await JsonAsync(await officer.GetAsync(route));
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal((incidentId, narrativeId), (item.GetProperty("incidentId").GetGuid(), item.GetProperty("narrativeId").GetGuid()));
        Assert.Equal(("NotSubmitted", "Not submitted", "Supplement"),
            (item.GetProperty("reviewStatus").GetString(), item.GetProperty("reviewStatusLabel").GetString(), item.GetProperty("title").GetString()));
        Assert.Empty((await JsonAsync(await otherOfficer.GetAsync(route))).GetProperty("items").EnumerateArray());
        // Command writes no records, so it owes none and the list is refused; another agency's user owes nothing here.
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await command.GetAsync(route)).StatusCode);
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Empty((await JsonAsync(await stranger.GetAsync(route))).GetProperty("items").EnumerateArray());

        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/supplements/{narrativeId}/review/submit"));
        Assert.Equal(0, (await JsonAsync(await officer.GetAsync(route))).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task ARoleThatMayWriteRecordsButNotIncidents_CannotChangeAnIncidentsNarratives()
    {
        // The incident page needs incident.write to edit a report; records.write alone is not enough there or here.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentWrite).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await AddNarrativeAsync(supervisor, await CreateIncidentAsync(supervisor));

        foreach (var response in new[]
        {
            await clerk.PostAsync($"/api/v1/narratives/{id}/lock"),
            await clerk.SaveAsync($"/api/v1/narratives/{id}", new { title = "Statement", content = "Rewritten" }),
        })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        }

        Assert.Equal("The witness saw a car.", (await JsonAsync(await clerk.GetAsync($"/api/v1/narratives/{id}"))).GetProperty("content").GetString());
    }

    [Fact]
    public async Task ADeletedIncidentsNarratives_AreNotEdited_ButMayBeDeletedWithIt()
    {
        // A deleted incident is read-only on its page.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var incidentId = await CreateIncidentAsync(officer);
        var id = await AddNarrativeAsync(officer, incidentId);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{incidentId}")).StatusCode);

        // Roadmap 1.3, D30: for a user without incident.delete the deleted incident is not found, nor is its narrative.
        foreach (var response in new[]
        {
            await officer.GetAsync($"/api/v1/narratives/{id}"),
            await officer.PostAsync($"/api/v1/narratives/{id}/lock"),
            await officer.SaveAsync($"/api/v1/narratives/{id}", new { title = "Statement", content = "Rewritten after the delete" }),
        })
        {
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
        }

        // Whoever may see and restore it is told why the narrative can't be changed.
        foreach (var response in new[]
        {
            await supervisor.PostAsync($"/api/v1/narratives/{id}/lock"),
            await supervisor.SaveAsync($"/api/v1/narratives/{id}", new { title = "Statement", content = "Rewritten after the delete" }),
        })
        {
            Assert.Equal("incident.narrative.deleted", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity)));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/narratives/{id}")).StatusCode);
    }

    /// <summary>
    /// Post-MVP item 12: a narrative takes a kind of the agency's list when it is added, a save changes the kind only where it says
    /// so (<c>changeKind</c>), and the answer names the kind and the writer: a name, and no e-mail address.
    /// </summary>
    [Fact]
    public async Task ANarrative_TakesAKindOfTheAgencysList_ASaveChangesItOnlyWhenItSaysSo_AndTheWriterIsNamedWithoutAnAddress()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        var kinds = await JsonAsync(await officer.GetAsync($"/api/v1/picklists/{PicklistTypes.NarrativeKind}"));
        Guid Kind(string value) => kinds.EnumerateArray().Single(k => k.GetProperty("value").GetString() == value).GetProperty("id").GetGuid();
        var incidentId = await CreateIncidentAsync(officer);

        var added = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Initial report", content = "The witness saw a car.", kindId = Kind(NarrativeKinds.Report) }), HttpStatusCode.Created);
        var id = added.GetProperty("id").GetGuid();
        Assert.Equal((Kind(NarrativeKinds.Report), "Report"), (added.GetProperty("kindId").GetGuid(), added.GetProperty("kind").GetString()));

        var listed = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/narratives"))).EnumerateArray());
        Assert.Equal("Report", listed.GetProperty("kind").GetString());
        Assert.Equal($"{RoleNames.Officer} Tester", listed.GetProperty("writtenBy").GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("changedBy").ValueKind);
        Assert.DoesNotContain(officerAccount.Email, listed.GetRawText(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/narratives/{id}/lock")).StatusCode);
        // As an older screen saves: the text alone, which leaves the kind as it is.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/narratives/{id}", new { title = "Initial report", content = "The witness saw a blue car." }));
        Assert.Equal("Report", saved.GetProperty("kind").GetString());
        var changed = await JsonAsync(await officer.SaveAsync($"/api/v1/narratives/{id}",
            new { title = "Initial report", content = "The witness saw a blue car.", kindId = Kind(NarrativeKinds.Statement), changeKind = true }));
        Assert.Equal("Statement", changed.GetProperty("kind").GetString());

        var refused = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/narratives/{id}",
            new { title = "Initial report", content = "The witness saw a blue car.", kindId = Guid.NewGuid(), changeKind = true }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(refused));
        Assert.True(refused.GetProperty("errors").TryGetProperty("KindId", out _), refused.GetRawText());

        var cleared = await JsonAsync(await officer.SaveAsync($"/api/v1/narratives/{id}",
            new { title = "Initial report", content = "The witness saw a blue car.", kindId = (Guid?)null, changeKind = true }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("kind").ValueKind);
    }

    /// <summary>Post-MVP item 12: the writer of a narrative is still named once their account is switched off.</summary>
    [Fact]
    public async Task AWriterWhoHasLeft_IsStillNamedOnWhatTheyWrote()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        Guid incidentId;
        using (var officer = await host.SignedInAsync(officerAccount))
        {
            incidentId = await CreateIncidentAsync(officer);
            await AddNarrativeAsync(officer, incidentId);
        }
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(officerAccount.UserId.ToString()))!;
            user.IsActive = false;
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        }

        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var listed = Assert.Single((await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{incidentId}/narratives"))).EnumerateArray());

        Assert.Equal($"{RoleNames.Officer} Tester", listed.GetProperty("writtenBy").GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("kind").ValueKind);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheNarrativeRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        var narrative = paths.GetProperty("/api/v1/narratives/{id}");
        Assert.True(narrative.TryGetProperty("get", out _));
        Assert.True(narrative.TryGetProperty("put", out _));
        Assert.True(narrative.TryGetProperty("delete", out _));
        Assert.True(paths.TryGetProperty("/api/v1/narratives/{id}/restore", out _));
        Assert.True(paths.TryGetProperty("/api/v1/narratives/{id}/lock", out _));
    }

    private static async Task<Guid> AddNarrativeAsync(ApiClient client, Guid incidentId, string content = "The witness saw a car.")
    {
        var narrative = await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
            new { title = "Statement", content }), HttpStatusCode.Created);
        return narrative.GetProperty("id").GetGuid();
    }
}
