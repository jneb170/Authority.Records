using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Taking over another user's lock through the HTTP API (issue #127, roadmap 1.25 slice A): who may, what the lock
/// refusal tells each user, and what the former holder hears when their next save is refused. The agency's default
/// <c>LockTakeoverRoles</c> lets supervisors and administrators take over.
/// </summary>
public sealed class LockTakeoverApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Supervisor_TakesOverAnOfficersLock_AndTheOfficersNextSaveSaysWhoAndWhy()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(supervisorAccount);

        var id = await CreateCompleteIncidentAsync(holder);
        await JsonAsync(await holder.PostAsync($"/api/v1/incidents/{id}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        // Another officer is told who holds it and that they may not take it over; the supervisor that they may.
        var officerSees = await Problem.ReadAsync(await other.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Conflict);
        Assert.Equal(holderAccount.UserId, officerSees.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(officerSees.GetProperty("canTakeOver").GetBoolean());
        var supervisorSees = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Conflict);
        Assert.True(supervisorSees.GetProperty("canTakeOver").GetBoolean());

        // The officer's takeover is refused by the agency's setting; the supervisor's needs a reason.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await other.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Need it" }), HttpStatusCode.Forbidden)));
        var noReason = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "" }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(noReason));

        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Officer is off shift" })).StatusCode);
        var read = await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{id}"));
        Assert.Equal(supervisorAccount.UserId, read.GetProperty("lockedByUserId").GetGuid());

        // The former holder's save and renew are refused, saying who took the lock, when and why.
        foreach (var refused in new[]
        {
            await holder.PutAsync($"/api/v1/incidents/{id}", new { description = "My late edit" }),
            await holder.PostAsync($"/api/v1/incidents/{id}/lock/renew"),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            var takenOver = problem.GetProperty("takenOver");
            Assert.Equal(supervisorAccount.UserId, takenOver.GetProperty("userId").GetGuid());
            Assert.Equal("Officer is off shift", takenOver.GetProperty("reason").GetString());
            Assert.True(takenOver.GetProperty("takenAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
            Assert.Contains("Officer is off shift", problem.GetProperty("detail").GetString());
        }

        // Nobody else hears about it: the takeover notice is for the user the lock was taken from.
        var otherSees = await Problem.ReadAsync(await other.PutAsync($"/api/v1/incidents/{id}", new { description = "x" }), HttpStatusCode.Conflict);
        Assert.False(otherSees.TryGetProperty("takenOver", out _));
        Assert.Equal("Complete report", (await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("description").GetString());
    }

    [Fact]
    public async Task TakingOverAFreeOrOwnLock_IsRefused()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateCompleteIncidentAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/open"));

        var free = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Why not" }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("record.lock.takeover.free", Problem.Code(free));

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var own = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Why not" }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("record.lock.takeover.own", Problem.Code(own));
    }

    [Fact]
    public async Task AgencyThatTurnsTakeoverOff_RefusesSupervisorsToo()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, "LockTakeoverRoles", "None");
        // About lock takeover, not report review (roadmap 1.1): the agency opens reports directly.
        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.ReportApprovalRequired,
            Modules.Records.Domain.Common.ReportApprovalTypes.None);
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(holder);
        await JsonAsync(await holder.PostAsync($"/api/v1/incidents/{id}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        var sees = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Conflict);
        Assert.False(sees.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await supervisor.PostAsync($"/api/v1/incidents/{id}/lock/take-over", new { reason = "Officer is off shift" })).StatusCode);
    }

    /// <summary>
    /// Names and locations are shared by every agency of the jurisdiction, but a supervisor takes over only their own
    /// agency's locks. The refusal's <c>canTakeOver</c> is the takeover's whole answer, so another agency's supervisor
    /// is not offered a takeover the server then refuses (1.25 PR 6).
    /// </summary>
    [Theory]
    [InlineData("names")]
    [InlineData("locations")]
    public async Task ASharedRecordLockedByAnotherAgency_OffersNoTakeover_AndRefusesOne(string area)
    {
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        using var sameAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyA));
        var id = area == "names" ? await CreatePersonAsync(holder) : await CreateLocationAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/{area}/{id}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await otherAgency.PostAsync($"/api/v1/{area}/{id}/lock"), HttpStatusCode.Conflict);
        Assert.False(refused.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await otherAgency.PostAsync($"/api/v1/{area}/{id}/lock/take-over", new { reason = "Records review" })).StatusCode);

        // The holder's own agency's supervisor is offered it, and may.
        var offered = await Problem.ReadAsync(await sameAgency.PostAsync($"/api/v1/{area}/{id}/lock"), HttpStatusCode.Conflict);
        Assert.True(offered.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent,
            (await sameAgency.PostAsync($"/api/v1/{area}/{id}/lock/take-over", new { reason = "Records review" })).StatusCode);
    }

    /// <summary>A record nobody could lock (a closed arrest) offers no takeover of a lock left on it, and refuses one.</summary>
    [Fact]
    public async Task AClosedRecordsLock_IsNotOfferedForTakeover()
    {
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateArrestAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await holder.PostAsync($"/api/v1/arrests/{id}/open"));
        await JsonAsync(await holder.PostAsync($"/api/v1/arrests/{id}/close"));

        var refused = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/archive"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(refused));
        Assert.False(refused.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal("record.closed.lock", Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/arrests/{id}/lock/take-over", new { reason = "Records review" }), HttpStatusCode.UnprocessableEntity)));
    }

    [Theory]
    [InlineData("names")]
    [InlineData("locations")]
    [InlineData("narratives")]
    [InlineData("arrests")]
    public async Task EveryLockableRecordInTheApi_CanBeTakenOver(string area)
    {
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var id = area switch
        {
            "names" => await CreatePersonAsync(holder),
            "locations" => await CreateLocationAsync(holder),
            "arrests" => await CreateArrestAsync(holder),
            _ => (await JsonAsync(await holder.PostAsync($"/api/v1/incidents/{await CreateIncidentAsync(holder)}/narratives",
                new { title = "Statement", content = "Text" }), HttpStatusCode.Created)).GetProperty("id").GetGuid(),
        };
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/{area}/{id}/lock")).StatusCode);

        var sees = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/{area}/{id}/lock"), HttpStatusCode.Conflict);
        Assert.True(sees.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"/api/v1/{area}/{id}/lock/take-over", new { reason = "Records review" })).StatusCode);

        var released = await Problem.ReadAsync(await holder.DeleteAsync($"/api/v1/{area}/{id}/lock"), HttpStatusCode.Conflict);
        Assert.Equal(supervisorAccount.UserId, released.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.Equal(supervisorAccount.UserId, (await JsonAsync(await supervisor.GetAsync($"/api/v1/{area}/{id}"))).GetProperty("lockedByUserId").GetGuid());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheTakeoverRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var area in new[] { "incidents", "names", "locations", "narratives", "arrests" })
            Assert.True(paths.TryGetProperty($"/api/v1/{area}/{{id}}/lock/take-over", out _), area);
    }
}
