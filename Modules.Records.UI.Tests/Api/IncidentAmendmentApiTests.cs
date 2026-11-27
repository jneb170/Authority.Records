using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Amendments after approval through the HTTP API (roadmap 1.1 PR 3a): an approved report is taken for editing with a
/// reason, which opens an amendment that records who, when and why. Not enforced yet (PR 3c): a plain lock and a save on
/// an approved report still work as before. Each test uses an agency of its own that reviews every incident report and
/// lets a supervisor approve their own, so a report is approved in one step.
/// </summary>
public sealed class IncidentAmendmentApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task An_amendment_takes_the_approved_reports_lock_with_a_reason_and_records_the_change()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;

        var before = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/review"));
        Assert.True(before.GetProperty("actions").GetProperty("modifyNeedsAmendment").GetBoolean());
        Assert.True(before.GetProperty("actions").GetProperty("canAmend").GetBoolean());

        var blank = await Problem.ReadAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));
        var tooLong = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/amendments",
            new { reason = new string('x', ReportReviewRules.MaxAmendmentReasonLength + 1) }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(tooLong));

        var started = await JsonAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Correct the time it occurred." }),
            HttpStatusCode.Created);
        var amendment = Assert.Single(started.GetProperty("amendments").EnumerateArray());
        Assert.Equal("Correct the time it occurred.", amendment.GetProperty("reason").GetString());
        Assert.Equal(me.UserId, amendment.GetProperty("userId").GetGuid());
        Assert.True(amendment.GetProperty("isOpen").GetBoolean());
        Assert.False(started.GetProperty("actions").GetProperty("modifyNeedsAmendment").GetBoolean());
        Assert.False(started.GetProperty("changedAfterApproval").GetBoolean());
        var incident = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}"));
        Assert.True(incident.GetProperty("isLocked").GetBoolean());
        Assert.Equal(me.UserId, incident.GetProperty("lockedByUserId").GetGuid());

        // In the amendment the report changes; the holder may take the lock again (a reload) without a new reason.
        Assert.Equal(HttpStatusCode.NoContent, (await sergeant.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await SaveDescriptionAsync(sergeant, id, incident, "Corrected: it happened an hour earlier.");
        var changed = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/review"));
        Assert.True(changed.GetProperty("changedAfterApproval").GetBoolean());
        Assert.Equal("Approved", changed.GetProperty("reviewStatus").GetString());

        // Releasing ends it.
        Assert.Equal(HttpStatusCode.NoContent, (await sergeant.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var ended = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/review"));
        var endedAmendment = Assert.Single(ended.GetProperty("amendments").EnumerateArray());
        Assert.False(endedAmendment.GetProperty("isOpen").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, endedAmendment.GetProperty("endedAtUtc").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, endedAmendment.GetProperty("firstChangedAtUtc").ValueKind);
        Assert.True(ended.GetProperty("actions").GetProperty("modifyNeedsAmendment").GetBoolean());
    }

    [Fact]
    public async Task Until_it_is_enforced_an_approved_report_is_locked_and_saved_as_before()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;

        Assert.Equal(HttpStatusCode.NoContent, (await sergeant.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await SaveDescriptionAsync(sergeant, id, await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}")), "Saved without an amendment.");
        Assert.Equal(HttpStatusCode.NoContent, (await sergeant.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        var review = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/review"));
        Assert.Equal("Approved", review.GetProperty("reviewStatus").GetString());
        Assert.Empty(review.GetProperty("amendments").EnumerateArray());
        // Only a change saved in an amendment counts as one.
        Assert.False(review.GetProperty("changedAfterApproval").GetBoolean());
    }

    [Fact]
    public async Task Starting_an_amendment_takes_the_lock_without_marking_the_report_modified()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var before = (await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("modifiedBy").GetGuid();

        await JsonAsync(await other.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Check the address." }),
            HttpStatusCode.Created);

        // Taking the report for editing is not an edit: the last modifier is still whoever last changed it.
        Assert.Equal(before, (await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("modifiedBy").GetGuid());
    }

    [Fact]
    public async Task Only_an_approved_report_is_amended()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);

        var refused = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Why not." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.amendment.not-approved", Problem.Code(refused));
        // A draft is locked as before.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
    }

    [Fact]
    public async Task An_amendment_while_someone_else_holds_the_report_is_the_lock_conflict_naming_them()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Correct the address." }),
            HttpStatusCode.Created);

        var conflict = await Problem.ReadAsync(
            await other.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Add the vehicle." }), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(conflict));
        Assert.Equal(me.UserId, conflict.GetProperty("lockedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task Another_agency_cannot_amend_the_report()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.PostAsync($"/api/v1/incidents/{id}/amendments", new { reason = "Not mine." })).StatusCode);
        Assert.Empty((await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("amendments").EnumerateArray());
    }

    [Fact]
    public async Task Starting_an_amendment_without_the_antiforgery_token_is_refused()
    {
        var (sergeant, id, me, agency) = await ApprovedReportAsync();
        using var _ = sergeant;

        var refused = await Problem.ReadAsync(
            await sergeant.SendAsync(HttpMethod.Post, $"/api/v1/incidents/{id}/amendments", new { reason = "Correct it." }, withToken: false),
            HttpStatusCode.BadRequest);
        Assert.Equal("antiforgery", Problem.Code(refused));
    }

    // ---- Helpers ----

    /// <summary>A supervisor's complete report, approved by them in one step (the agency allows self-approval).</summary>
    private async Task<(ApiClient Sergeant, Guid Id, TestAccount Account, Guid Agency)> ApprovedReportAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var sergeant = await host.SignedInAsync(account);
        var id = await CreateCompleteIncidentAsync(sergeant);
        var approved = await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/review/submit", new { approveNow = true }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());
        return (sergeant, id, account, agency);
    }

    private static async Task SaveDescriptionAsync(ApiClient client, Guid id, JsonElement incident, string description)
    {
        var details = incident.GetProperty("details");
        await JsonAsync(await client.PutAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = details.GetProperty("incidentNum").GetString(),
            description,
            cfsNum = details.GetProperty("cfsNum").GetString(),
            localNum = details.GetProperty("localNum").GetString(),
            locationId = incident.GetProperty("locationId").GetGuid(),
            occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6)),
        }));
    }
}
