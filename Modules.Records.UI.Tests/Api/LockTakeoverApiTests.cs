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
            await holder.SaveAsync($"/api/v1/incidents/{id}", new { description = "My late edit" }),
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
        var otherSees = await Problem.ReadAsync(await other.SaveAsync($"/api/v1/incidents/{id}", new { description = "x" }), HttpStatusCode.Conflict);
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
    [InlineData("citations")]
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
            "citations" => await CreateCitationAsync(holder),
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

        foreach (var area in new[] { "incidents", "names", "locations", "narratives", "arrests", "citations" })
        {
            Assert.True(paths.TryGetProperty($"/api/v1/{area}/{{id}}/lock/take-over", out _), area);
            Assert.True(paths.GetProperty($"/api/v1/{area}/{{id}}/lock").TryGetProperty("get", out _), area);
        }
        var schemas = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("TakeOverRequest").GetProperty("properties").TryGetProperty("expectedHolderUserId", out _));
        Assert.True(schemas.GetProperty("RecordLockResponse").GetProperty("properties").TryGetProperty("canTakeOver", out _));
    }

    public static TheoryData<string> LockableAreas => new() { "incidents", "arrests", "citations", "names", "locations", "narratives" };

    /// <summary>
    /// 1.25 PR 7: <c>GET /{id}/lock</c> answers what the lock refusal answers (the holder, whether the caller may take
    /// the lock over, and, for the user it was taken from, who took it while they still hold it) and changes nothing:
    /// the lock stays where it was and the record's version does not move.
    /// </summary>
    [Theory]
    [MemberData(nameof(LockableAreas))]
    public async Task TheLockRead_SaysWhoHoldsIt_AndWhoMayTakeItOver_AndChangesNothing(string area)
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var id = await CreateInAsync(area, holder);
        var path = $"/api/v1/{area}/{id}";

        var free = await JsonAsync(await supervisor.GetAsync($"{path}/lock"));
        Assert.False(free.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, free.GetProperty("lockedBy").ValueKind);
        Assert.False(free.GetProperty("canTakeOver").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{path}/lock")).StatusCode);
        var version = (await JsonAsync(await holder.GetAsync(path))).GetProperty("version").GetGuid();
        var lockTrail = await host.LockAuditCountAsync(id);

        var seen = await JsonAsync(await supervisor.GetAsync($"{path}/lock"));
        Assert.True(seen.GetProperty("isLocked").GetBoolean());
        Assert.Equal(holderAccount.UserId, seen.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(seen.GetProperty("canTakeOver").GetBoolean());
        Assert.False((await JsonAsync(await other.GetAsync($"{path}/lock"))).GetProperty("canTakeOver").GetBoolean());
        var own = await JsonAsync(await holder.GetAsync($"{path}/lock"));
        Assert.Equal(holderAccount.UserId, own.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(own.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(JsonValueKind.Null, own.GetProperty("takenOver").ValueKind);

        var record = await JsonAsync(await holder.GetAsync(path));
        Assert.Equal(holderAccount.UserId, record.GetProperty("lockedByUserId").GetGuid());
        Assert.Equal(version, record.GetProperty("version").GetGuid());
        Assert.Equal(lockTrail, await host.LockAuditCountAsync(id));

        // Taken over: the former holder reads who took it, while the taker still holds it.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{path}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = holderAccount.UserId })).StatusCode);
        var taken = await JsonAsync(await holder.GetAsync($"{path}/lock"));
        Assert.Equal(supervisorAccount.UserId, taken.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Equal(supervisorAccount.UserId, taken.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.Equal("Records review", taken.GetProperty("takenOver").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await other.GetAsync($"{path}/lock"))).GetProperty("takenOver").ValueKind);

        // Once the taker lets it go, an old takeover explains nothing, even when they lock it again later.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"{path}/lock")).StatusCode);
        var released = await JsonAsync(await holder.GetAsync($"{path}/lock"));
        Assert.False(released.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, released.GetProperty("takenOver").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await holder.GetAsync($"{path}/lock"))).GetProperty("takenOver").ValueKind);
        Assert.False((await Problem.ReadAsync(await holder.PostAsync($"{path}/lock"), HttpStatusCode.Conflict)).TryGetProperty("takenOver", out _));

        Assert.Equal(HttpStatusCode.NotFound, (await holder.GetAsync($"/api/v1/{area}/{Guid.NewGuid()}/lock")).StatusCode);
    }

    /// <summary>
    /// 1.25 PR 7: the user whose lock was taken over, trying to lock the record again while the user who took it holds
    /// it, is told who took it and why, as their save would be; anyone else is refused with the holder only.
    /// </summary>
    [Fact]
    public async Task TheFormerHoldersAcquire_IsToldWhoTookTheLock()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var id = await CreatePersonAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"/api/v1/names/{id}/lock/take-over", new { reason = "Officer is off shift" })).StatusCode);

        var refused = await Problem.ReadAsync(await holder.PostAsync($"/api/v1/names/{id}/lock"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(refused));
        Assert.Equal(supervisorAccount.UserId, refused.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.Contains("Officer is off shift", refused.GetProperty("detail").GetString());

        var othersRefusal = await Problem.ReadAsync(await other.PostAsync($"/api/v1/names/{id}/lock"), HttpStatusCode.Conflict);
        Assert.Equal(supervisorAccount.UserId, othersRefusal.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(othersRefusal.TryGetProperty("takenOver", out _));
    }

    /// <summary>
    /// 1.25 PR 7: a takeover sent for the holder the client was shown is refused as a conflict when someone else holds
    /// the lock by then, and moves nothing; sent for the holder now, it goes through.
    /// </summary>
    [Theory]
    [InlineData("names")]
    [InlineData("citations")]
    public async Task ATakeoverForAHolderWhoNoLongerHoldsTheLock_IsAConflict_AndMovesNothing(string area)
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        var secondAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        using var first = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var second = await host.SignedInAsync(secondAccount);
        var id = await CreateInAsync(area, holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/{area}/{id}/lock")).StatusCode);

        // The first supervisor is shown the officer; the second takes the lock over before the first sends theirs.
        Assert.Equal(HttpStatusCode.NoContent, (await second.PostAsync($"/api/v1/{area}/{id}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = holderAccount.UserId })).StatusCode);
        var conflict = await Problem.ReadAsync(await first.PostAsync($"/api/v1/{area}/{id}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = holderAccount.UserId }), HttpStatusCode.Conflict);

        Assert.Equal("record.lock.takeover.conflict", Problem.Code(conflict));
        Assert.Equal(secondAccount.UserId, (await JsonAsync(await first.GetAsync($"/api/v1/{area}/{id}"))).GetProperty("lockedByUserId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsync($"/api/v1/{area}/{id}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = secondAccount.UserId })).StatusCode);

        // An empty id is not a user.
        var empty = await Problem.ReadAsync(await second.PostAsync($"/api/v1/{area}/{id}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = Guid.Empty }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(empty));
    }

    /// <summary>Another agency's record is not found, as its read is: the lock read reveals nothing more.</summary>
    [Fact]
    public async Task AnotherAgencysRecordsLock_IsNotFound()
    {
        using var agencyA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var agencyB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var id = await CreateIncidentAsync(agencyA);
        Assert.Equal(HttpStatusCode.NoContent, (await agencyA.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await agencyB.GetAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
    }

    /// <summary>
    /// A takeover needs <c>records.read</c>, the permission that shows who holds a lock, beside the record's write
    /// permission (agreed with the Permissions track after #314's review). So for a role an agency left without it, the
    /// lock refusal and the lock read neither name the holder nor offer a takeover, and the takeover itself is refused:
    /// the advice and the command agree, for every lockable record.
    /// </summary>
    [Theory]
    [InlineData("incidents")]
    [InlineData("arrests")]
    [InlineData("names")]
    [InlineData("locations")]
    [InlineData("narratives")]
    [InlineData("property")]
    public async Task ARoleWithoutRecordsRead_IsNeitherShownTheHolderNorOfferedATakeover_AndIsRefusedOne(string area)
    {
        // The agency's roles are set before anyone in it signs in, as the agency's role cache is read once.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RecordsRead).ToArray());
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var holder = await host.SignedInAsync(holderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateInAsync(area, holder);
        var path = $"/api/v1/{area}/{id}";
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{path}/lock")).StatusCode);

        // A narrative is read under records.read itself, so for this role its refusal names no holder at all and its lock
        // read is the read's 403; the other records are read under their own permission and name no one.
        static void NamesNoOneAndOffersNothing(JsonElement answer)
        {
            Assert.False(answer.TryGetProperty("canTakeOver", out var offer) && offer.GetBoolean(), answer.GetRawText());
            Assert.False(answer.TryGetProperty("lockedBy", out var by) && by.GetProperty("displayName").ValueKind != JsonValueKind.Null,
                answer.GetRawText());
        }
        var acquire = await supervisor.PostAsync($"{path}/lock");
        if (area == "narratives")
        {
            // Without records.read the role holds no records.write either (D34, roadmap 1.3 PR 6): refused before any lock is
            // read, naming no one.
            Assert.Equal(HttpStatusCode.Forbidden, acquire.StatusCode);
            Assert.DoesNotContain(holderAccount.UserId.ToString(), await acquire.Content.ReadAsStringAsync());
        }
        else
        {
            NamesNoOneAndOffersNothing(await Problem.ReadAsync(acquire, HttpStatusCode.Conflict));
        }
        var lockRead = await supervisor.GetAsync($"{path}/lock");
        if (area == "narratives")
            Assert.Equal(HttpStatusCode.Forbidden, lockRead.StatusCode);
        else
            NamesNoOneAndOffersNothing(await JsonAsync(lockRead));

        var refusedTakeover = await Problem.ReadAsync(
            await supervisor.PostAsync($"{path}/lock/take-over", new { reason = "Officer is off shift" }), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(refusedTakeover));
        Assert.Equal(holderAccount.UserId, (await JsonAsync(await holder.GetAsync($"{path}/lock"))).GetProperty("lockedBy").GetProperty("userId").GetGuid());

        // The control: the agency's administrator, a takeover role that keeps records.read, is offered it and takes it.
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        Assert.True((await Problem.ReadAsync(await admin.PostAsync($"{path}/lock"), HttpStatusCode.Conflict)).GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsync($"{path}/lock/take-over", new { reason = "Officer is off shift" })).StatusCode);
    }

    private static async Task<Guid> CreateInAsync(string area, ApiClient client) => area switch
    {
        "incidents" => await CreateIncidentAsync(client),
        "names" => await CreatePersonAsync(client),
        "locations" => await CreateLocationAsync(client),
        "arrests" => await CreateArrestAsync(client),
        "citations" => await CreateCitationAsync(client),
        "property" => await CreatePropertyItemAsync(client),
        _ => (await JsonAsync(await client.PostAsync($"/api/v1/incidents/{await CreateIncidentAsync(client)}/narratives",
            new { title = "Statement", content = "Text" }), HttpStatusCode.Created)).GetProperty("id").GetGuid(),
    };
}
