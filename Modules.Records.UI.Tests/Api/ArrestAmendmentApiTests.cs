using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Amendments of an approved arrest report through the HTTP API (the owner's ruling on #501, as incidents' 1.1 PR 3): an
/// approved arrest is taken for editing only with a reason, which opens an amendment recording who, when and why. Each
/// test uses an agency of its own that reviews arrest reports.
/// </summary>
public sealed class ArrestAmendmentApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task An_approved_arrest_is_locked_only_through_an_amendment_with_a_reason()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement,Arrest");
        var me = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(me);
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateArrestAsync(officer);
        var route = $"/api/v1/arrests/{id}";

        // Not approved yet: nothing to amend, and the plain lock works as before.
        Assert.Equal("arrest.amendment.not-approved", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"{route}/amendments", new { reason = "Fix" }), HttpStatusCode.UnprocessableEntity)));
        var reviewId = (await JsonAsync(await officer.PostAsync($"{route}/review/submit", new { }))).GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await sergeant.PostAsync($"{route}/review/approve", new { reviewId }));

        var plain = await Problem.ReadAsync(await officer.PostAsync($"{route}/lock"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.amendment.required", Problem.Code(plain));
        var before = await JsonAsync(await officer.GetAsync($"{route}/review"));
        Assert.True(before.GetProperty("actions").GetProperty("modifyNeedsAmendment").GetBoolean());
        Assert.True(before.GetProperty("actions").GetProperty("canAmend").GetBoolean());
        Assert.Empty(before.GetProperty("amendments").EnumerateArray());

        var blank = await Problem.ReadAsync(await officer.PostAsync($"{route}/amendments", new { reason = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));
        var tooLong = await Problem.ReadAsync(await officer.PostAsync($"{route}/amendments",
            new { reason = new string('x', ReportReviewRules.MaxAmendmentReasonLength + 1) }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(tooLong));

        var started = await JsonAsync(
            await officer.PostAsync($"{route}/amendments", new { reason = "Add the custody narrative." }), HttpStatusCode.Created);
        var amendment = Assert.Single(started.GetProperty("amendments").EnumerateArray());
        Assert.Equal("Add the custody narrative.", amendment.GetProperty("reason").GetString());
        Assert.Equal(me.UserId, amendment.GetProperty("userId").GetGuid());
        Assert.True(amendment.GetProperty("isOpen").GetBoolean());
        Assert.False(started.GetProperty("actions").GetProperty("modifyNeedsAmendment").GetBoolean());
        Assert.False(started.GetProperty("changedAfterApproval").GetBoolean());
        var arrest = await JsonAsync(await officer.GetAsync(route));
        Assert.True(arrest.GetProperty("isLocked").GetBoolean());

        // In the amendment the arrest changes; the holder may take the lock again (a reload) without a new reason.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{route}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await officer.PostAsync($"{route}/narratives", new { title = "Custody", content = "Transported without incident." })).StatusCode);
        var changed = await JsonAsync(await officer.GetAsync($"{route}/review"));
        Assert.True(changed.GetProperty("changedAfterApproval").GetBoolean());
        Assert.Equal("Approved", changed.GetProperty("reviewStatus").GetString());

        // Releasing ends it: the next edit needs a reason again.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{route}/lock")).StatusCode);
        var ended = Assert.Single((await JsonAsync(await officer.GetAsync($"{route}/review"))).GetProperty("amendments").EnumerateArray());
        Assert.False(ended.GetProperty("isOpen").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, ended.GetProperty("firstChangedAtUtc").ValueKind);
        Assert.Equal("arrest.amendment.required", Problem.Code(
            await Problem.ReadAsync(await officer.PostAsync($"{route}/lock"), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task Another_agency_cannot_amend_an_arrest()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var id = await CreateArrestAsync(officer);

        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/arrests/{id}/amendments", new { reason = "Mine now." })).StatusCode);
    }
}
