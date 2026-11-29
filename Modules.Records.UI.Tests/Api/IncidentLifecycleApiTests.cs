using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An incident's lifecycle through the HTTP API (roadmap 1.25, slice A): open, close, reopen, archive, void, delete
/// and restore, the readiness and possible-duplicate checks, and the read by record number. Each sends the request
/// the incident page sends, so the refusals are the page's.
/// </summary>
public sealed class IncidentLifecycleApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_OpensAndCloses_Supervisor_ReopensAndArchives()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        // A bare draft says what it lacks, and opening it is refused for the same reason.
        var bare = await CreateIncidentAsync(officer);
        var readiness = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{bare}/readiness"));
        Assert.False(readiness.GetProperty("isComplete").GetBoolean());
        Assert.NotEmpty(readiness.GetProperty("missing").EnumerateArray());
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{bare}/open"), HttpStatusCode.UnprocessableEntity);
        Assert.StartsWith("incident.", Problem.Code(refused));

        var id = await CreateCompleteIncidentAsync(officer);
        Assert.True((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/readiness"))).GetProperty("isComplete").GetBoolean());

        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"))).GetProperty("status").GetString());
        Assert.Equal("Closed", (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/close"))).GetProperty("status").GetString());

        // Reopening needs incident.reopen and a reason, as on the page.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = "More to add" }), HttpStatusCode.Forbidden)));
        var noReason = await officer.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = "" });
        Assert.Equal(HttpStatusCode.Forbidden, noReason.StatusCode); // the permission is checked before the reason
        var missingReason = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = " " }),
            HttpStatusCode.BadRequest);
        Assert.Equal("A reason is required to reopen an incident.", missingReason.GetProperty("errors").GetProperty("Reason")[0].GetString());

        var reopened = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = "Witness came forward" }));
        Assert.Equal("Open", reopened.GetProperty("status").GetString());

        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/close"));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/archive"), HttpStatusCode.Forbidden)));
        Assert.Equal("Archived", (await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/archive"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task OpenAndClose_WhileAnotherUserEditsTheReport_Are409NamingThem()
    {
        // The page offers Open and Close only to the user editing the report; nobody opens or closes it under them.
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateCompleteIncidentAsync(holder);

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var open = await Problem.ReadAsync(await other.PostAsync($"/api/v1/incidents/{id}/open"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(open));
        Assert.Equal(holderAccount.UserId, open.GetProperty("lockedBy").GetProperty("userId").GetGuid());

        await JsonAsync(await holder.PostAsync($"/api/v1/incidents/{id}/open"));
        var close = await Problem.ReadAsync(await other.PostAsync($"/api/v1/incidents/{id}/close"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(close));
        Assert.Equal("Open", (await JsonAsync(await other.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal("Closed", (await JsonAsync(await other.PostAsync($"/api/v1/incidents/{id}/close"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Close_HasNoForceOverride()
    {
        // The command's Force flag is never set from the API: a body asking for it is ignored, not obeyed.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var bare = await CreateIncidentAsync(officer);

        var refused = await officer.PostAsync($"/api/v1/incidents/{bare}/close", new { force = true });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("Draft", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{bare}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Supervisor_VoidsWithAReason_ADraftCannotBeVoided()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        var draft = await CreateIncidentAsync(officer);
        var draftRefusal = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{draft}/void", new { reason = "Duplicate" }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.void.draft", Problem.Code(draftRefusal));

        var id = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/incidents/{id}/void", new { reason = "Duplicate" })).StatusCode);

        var voided = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/void", new { reason = "Duplicate of another report" }));
        Assert.Equal("Voided", voided.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Supervisor_DeletesAndRestores_TheDeletedIncidentStaysReadableToWhoeverMayRestoreIt()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var marker = $"delete-{Guid.NewGuid():N}"[..20];
        var id = await CreateIncidentAsync(officer, marker);

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);

        // Roadmap 1.3, D30: read-only and readable for whoever may restore it (incident.delete), and listed among the
        // deleted for them; for anyone else it is not found, like an id that does not exist.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/incidents/{id}"), HttpStatusCode.NotFound)));
        var deleted = await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{id}"));
        Assert.True(deleted.GetProperty("isDeleted").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/incidents/deleted")).StatusCode);
        var page = await JsonAsync(await supervisor.GetAsync("/api/v1/incidents/deleted?pageSize=100"));
        Assert.Contains(page.GetProperty("page").GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
        var list = await JsonAsync(await supervisor.GetAsync("/api/v1/incidents?pageSize=100"));
        Assert.DoesNotContain(list.GetProperty("page").GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);

        // Nothing but restore changes it: the commands do not find a deleted incident.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.NotFound)));

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/incidents/{id}/restore")).StatusCode);
        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/restore"));
        Assert.False(restored.GetProperty("isDeleted").GetBoolean());
    }

    [Fact]
    public async Task PossibleDuplicates_FindTheSameCfsNumber_ButNotTheIncidentBeingEdited()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var cfs = $"CFS-{Guid.NewGuid():N}"[..20];
        var first = await CreateIncidentAsync(officer, "First report of the call", cfs);

        var matches = await JsonAsync(await officer.PostAsync("/api/v1/incidents/possible-duplicates", new { cfsNumber = cfs }));
        var match = Assert.Single(matches.EnumerateArray(), m => m.GetProperty("incidentId").GetGuid() == first);
        Assert.True(match.GetProperty("sameCfsNumber").GetBoolean());

        var excluded = await JsonAsync(await officer.PostAsync("/api/v1/incidents/possible-duplicates", new { cfsNumber = cfs, excludeIncidentId = first }));
        Assert.DoesNotContain(excluded.EnumerateArray(), m => m.GetProperty("incidentId").GetGuid() == first);
    }

    [Fact]
    public async Task ByRecordNumber_FindsTheIncident()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("recordNumber").GetInt64();

        var found = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/by-number/{recordNumber}"));

        Assert.Equal(id, found.GetProperty("id").GetGuid());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.GetAsync("/api/v1/incidents/by-number/999999999"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task AnotherAgencysIncident_IsNotFound_ForEveryLifecycleRoute()
    {
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var supervisorB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var marker = $"secret-{Guid.NewGuid():N}";
        var id = await CreateCompleteIncidentAsync(officerA, marker, cfsNum: marker[..20]);
        var recordNumber = (await JsonAsync(await officerA.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("recordNumber").GetInt64();

        var attempts = new[]
        {
            await supervisorB.GetAsync($"/api/v1/incidents/by-number/{recordNumber}"),
            await supervisorB.GetAsync($"/api/v1/incidents/{id}/readiness"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/open"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/close"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/archive"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/void", new { reason = "Not mine" }),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = "Not mine" }),
            await supervisorB.DeleteAsync($"/api/v1/incidents/{id}"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/restore"),
            await supervisorB.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Not mine" }),
        };

        foreach (var response in attempts)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(marker, problem.GetRawText());
        }

        var duplicates = await JsonAsync(await supervisorB.PostAsync("/api/v1/incidents/possible-duplicates", new { cfsNumber = marker[..20] }));
        Assert.Empty(duplicates.EnumerateArray());
        Assert.Equal("Draft", (await JsonAsync(await officerA.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheLifecycleRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/incidents/{id}/open", "/api/v1/incidents/{id}/close", "/api/v1/incidents/{id}/archive",
            "/api/v1/incidents/{id}/void", "/api/v1/incidents/{id}/reopen", "/api/v1/incidents/{id}/restore",
            "/api/v1/incidents/{id}/readiness", "/api/v1/incidents/{id}/lock/take-over", "/api/v1/incidents/deleted",
            "/api/v1/incidents/possible-duplicates", "/api/v1/incidents/by-number/{recordNumber}",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }

        Assert.True(paths.GetProperty("/api/v1/incidents/{id}").TryGetProperty("delete", out _));
        // The close takes no body: there is nothing a client could send to force it.
        Assert.False(paths.GetProperty("/api/v1/incidents/{id}/close").GetProperty("post").TryGetProperty("requestBody", out _));
    }
}
