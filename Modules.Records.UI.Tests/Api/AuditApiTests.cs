using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Audit.Integrity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The audit trail's integrity and settings through <c>/api/v1/audit</c> (roadmap 1.4 PR 6a), over the real host: the status
/// with its alerts as each reader is allowed to see them (the owner's rulings of 6 and 8 December 2026), the on-demand
/// verification and its throttle, acknowledging an alert with a reason, and the audit settings, with the refusals the same
/// requests give every caller. Each test works in an agency of its own (and a jurisdiction of its own where the shared logs
/// matter), so the alerts one opens and the verification throttle are not another's.
/// </summary>
public sealed class AuditApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string GoodReason = "Checked with the vendor: the database was restarted during the write.";

    private static string AccessLog(Guid jurisdictionId, Guid agencyId) => $"access:{jurisdictionId}:{agencyId}";

    /// <summary>Opens an alert as the host's monitor would, and returns its id.</summary>
    private async Task<Guid> OpenAlertAsync(string? chainId, string kind = AuditAlertKinds.WriteFailed, string detail = "A write failed: disk full.")
    {
        var (alert, opened) = await host.Services.GetRequiredService<AuditAlertBook>()
            .OpenOrRefreshAsync(kind, chainId, null, detail, CancellationToken.None);
        Assert.True(opened);
        return alert.Id;
    }

    private static async Task<JsonElement> StatusAsync(ApiClient client)
    {
        var response = await client.GetAsync("/api/v1/audit/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
    }

    private static JsonElement? AlertIn(JsonElement status, Guid id) =>
        status.GetProperty("alerts").EnumerateArray().Cast<JsonElement?>().SingleOrDefault(a => a!.Value.GetProperty("id").GetGuid() == id);

    private static string Acknowledgements(Guid alertId) => $"/api/v1/audit/alerts/{alertId}/acknowledgements";

    [Fact]
    public async Task AnAuditManager_SeesTheAlertInFull_AcknowledgesIt_AndItLeavesTheStatus()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency));
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        using var client = await host.SignedInAsync(admin);

        var status = await StatusAsync(client);
        Assert.False(status.GetProperty("healthy").GetBoolean());
        var alert = AlertIn(status, alertId)!.Value;
        Assert.Equal(AuditAlertKinds.WriteFailed, alert.GetProperty("kind").GetString());
        Assert.Equal("the agency's access log", alert.GetProperty("log").GetString());
        Assert.Equal("A write failed: disk full.", alert.GetProperty("detail").GetString());
        Assert.True(alert.GetProperty("acknowledgeable").GetBoolean());
        Assert.False(alert.GetProperty("recordAltered").GetBoolean());

        var acknowledged = await client.PostAsync(Acknowledgements(alertId), new { reason = GoodReason });
        Assert.Equal(HttpStatusCode.NoContent, acknowledged.StatusCode);
        Assert.Null(AlertIn(await StatusAsync(client), alertId));

        // Twice is refused, under the alert, and changes nothing.
        var again = await Problem.ReadAsync(await client.PostAsync(Acknowledgements(alertId), new { reason = GoodReason }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(again));
        Assert.Contains("already acknowledged", again.GetProperty("errors").GetProperty("AlertId")[0].GetString());
    }

    /// <summary>Test arrangement: seals every row written so far into its chain, as the sealer's service would.</summary>
    private async Task SealAsync()
    {
        var sealer = host.Services.GetRequiredService<AuditChainSealer>();
        for (var batch = 0; batch < 100 && await sealer.SealBatchAsync(CancellationToken.None) > 0; batch++)
        {
        }
    }

    /// <summary>Test arrangement: the scheduled run over every chain, which gives each the trusted progress an on-demand run starts from.</summary>
    private async Task VerifyEveryChainAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditChainVerifier>().VerifyAsync(forceFull: true, CancellationToken.None);
    }

    /// <summary>Test arrangement: alters by hand the newest status read <paramref name="userId"/> made, in the records database.</summary>
    private async Task AlterNewestStatusReadAsync(Guid userId)
    {
        var connectionString = host.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:SqliteAppConnection"];
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE AuditTrailEntries SET UserDisplayName = 'Someone else'
            WHERE Id = (SELECT Id FROM AuditTrailEntries
                        WHERE upper(UserId) = upper($user) AND RequestName = 'GetAuditStatusQuery'
                        ORDER BY OccurredOnUtc DESC LIMIT 1)
            """;
        command.Parameters.AddWithValue("$user", userId.ToString());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Test check only: every audit row <paramref name="userId"/> made, in any agency, read from the records database.</summary>
    private async Task<List<(string? Request, string? Action, string? Category, string? Source, string? Outcome, string Text)>> RowsOfAsync(Guid userId)
    {
        var connectionString = host.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:SqliteAppConnection"];
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT RequestName, ActionType, Category, Source, Outcome, coalesce(Message, '') || ' ' || coalesce(Payload, '')
            FROM AuditTrailEntries WHERE upper(UserId) = upper($user)
            """;
        command.Parameters.AddWithValue("$user", userId.ToString());
        var rows = new List<(string?, string?, string?, string?, string?, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string? At(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            rows.Add((At(0), At(1), At(2), At(3), At(4), reader.GetString(5)));
        }
        return rows;
    }

    [Fact]
    public async Task ABreakFoundByAVerification_IsShownToEachReaderAsAllowed_AndAcknowledgedThroughItsAlert()
    {
        var agency = Guid.NewGuid();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var adminClient = await host.SignedInAsync(admin);
        using var commandClient = await host.SignedInAsync(command);

        // Entries in the agency's access log, sealed and verified; then more, sealed, one of which is altered by hand.
        await StatusAsync(commandClient);
        await SealAsync();
        await VerifyEveryChainAsync();
        await StatusAsync(commandClient);
        await StatusAsync(commandClient);
        await SealAsync();
        await AlterNewestStatusReadAsync(command.UserId);

        var verified = await (await commandClient.PostAsync("/api/v1/audit/verifications")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(verified.GetProperty("verified").GetBoolean(), verified.GetRawText());
        // The verification's own answer holds back what was found from Command, as the status does.
        var answered = verified.GetProperty("status");
        Assert.Equal(JsonValueKind.Null, Assert.Single(Assert.Single(answered.GetProperty("logs").EnumerateArray())
            .GetProperty("openBreaks").EnumerateArray()).GetProperty("detail").ValueKind);
        Assert.All(answered.GetProperty("alerts").EnumerateArray(), a => Assert.Equal(JsonValueKind.Null, a.GetProperty("detail").ValueKind));

        // Command (audit.read alone): the break and its alert are there; what was found is not.
        var forCommand = await StatusAsync(commandClient);
        Assert.False(forCommand.GetProperty("healthy").GetBoolean());
        var log = Assert.Single(forCommand.GetProperty("logs").EnumerateArray());
        Assert.Equal($"access:{ApiTestHost.JurisdictionId}:{agency}", log.GetProperty("chainId").GetString());
        var found = Assert.Single(log.GetProperty("openBreaks").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("detail").ValueKind);
        var breakId = found.GetProperty("id").GetGuid();
        var alert = forCommand.GetProperty("alerts").EnumerateArray()
            .Single(a => a.GetProperty("breakId").ValueKind == JsonValueKind.String && a.GetProperty("breakId").GetGuid() == breakId);
        Assert.Equal(AuditAlertKinds.Break, alert.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, alert.GetProperty("detail").ValueKind);
        var alertId = alert.GetProperty("id").GetGuid();

        // The audit manager sees what was found, in the status and in a verification's answer (the agency's minute has not
        // passed, so none runs: the answer is the status as it stands).
        var adminVerified = await (await adminClient.PostAsync("/api/v1/audit/verifications")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(adminVerified.GetProperty("verified").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(Assert.Single(adminVerified.GetProperty("status").GetProperty("logs").EnumerateArray())
            .GetProperty("openBreaks").EnumerateArray()).GetProperty("detail").ValueKind);
        var forAdmin = await StatusAsync(adminClient);
        Assert.NotEqual(JsonValueKind.Null,
            Assert.Single(Assert.Single(forAdmin.GetProperty("logs").EnumerateArray()).GetProperty("openBreaks").EnumerateArray())
                .GetProperty("detail").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, AlertIn(forAdmin, alertId)!.Value.GetProperty("detail").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.PostAsync(Acknowledgements(alertId), new { reason = GoodReason })).StatusCode);

        // Acknowledged: the break is reported as such, the alert gone; who and why only for the audit manager.
        var after = await StatusAsync(adminClient);
        Assert.Null(AlertIn(after, alertId));
        var adminLog = Assert.Single(after.GetProperty("logs").EnumerateArray());
        Assert.Empty(adminLog.GetProperty("openBreaks").EnumerateArray());
        var acknowledged = Assert.Single(adminLog.GetProperty("acknowledgedBreaks").EnumerateArray());
        Assert.Equal(breakId, acknowledged.GetProperty("id").GetGuid());
        Assert.Equal(GoodReason, acknowledged.GetProperty("acknowledgedReason").GetString());
        Assert.Equal(admin.UserId, acknowledged.GetProperty("acknowledgedByUserId").GetGuid());
        Assert.True(adminLog.GetProperty("healthy").GetBoolean());

        var commandRaw = await (await commandClient.GetAsync("/api/v1/audit/status")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(GoodReason, commandRaw);
        Assert.DoesNotContain(admin.UserId.ToString(), commandRaw);
        var seenByCommand = Assert.Single(Assert.Single(JsonDocument.Parse(commandRaw).RootElement.GetProperty("logs").EnumerateArray())
            .GetProperty("acknowledgedBreaks").EnumerateArray());
        Assert.NotEqual(JsonValueKind.Null, seenByCommand.GetProperty("acknowledgedUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByCommand.GetProperty("acknowledgedReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByCommand.GetProperty("acknowledgedByUserId").ValueKind);
    }

    [Fact]
    public async Task AReaderWithoutAuditManage_IsToldTheAlertIsThere_NotWhatWasFound_AndCannotAcknowledgeIt()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency), detail: "Secret detail of the failure.");
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var client = await host.SignedInAsync(command);

        var raw = await (await client.GetAsync("/api/v1/audit/status")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Secret detail", raw);
        var alert = AlertIn(JsonDocument.Parse(raw).RootElement, alertId)!.Value;
        Assert.Equal(JsonValueKind.Null, alert.GetProperty("detail").ValueKind);

        var refused = await Problem.ReadAsync(await client.PostAsync(Acknowledgements(alertId), new { reason = GoodReason }), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(refused));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/audit/settings"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync("/api/v1/audit/settings", new { purgeSuspended = true }), HttpStatusCode.Forbidden)));

        // Still open: the refusal changed nothing.
        Assert.NotNull(AlertIn(await StatusAsync(client), alertId));
    }

    [Fact]
    public async Task ARoleWithoutAuditRead_Is403_OnEveryRoute_AndSignedOut401()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency));
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: agency);
        using var client = await host.SignedInAsync(officer);

        foreach (var response in new[]
                 {
                     await client.GetAsync("/api/v1/audit/status"),
                     await client.PostAsync("/api/v1/audit/verifications"),
                     await client.PostAsync(Acknowledgements(alertId), new { reason = GoodReason }),
                     await client.GetAsync("/api/v1/audit/settings"),
                     await client.PutAsync("/api/v1/audit/settings", new { recordReferenceReads = true }),
                 })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));

        using var anonymous = host.NewClient();
        await anonymous.RefreshAntiforgeryTokenAsync();
        foreach (var response in new[]
                 {
                     await anonymous.GetAsync("/api/v1/audit/status"),
                     await anonymous.PostAsync("/api/v1/audit/verifications"),
                     await anonymous.PostAsync(Acknowledgements(alertId), new { reason = GoodReason }),
                     await anonymous.GetAsync("/api/v1/audit/settings"),
                     await anonymous.PutAsync("/api/v1/audit/settings", new { recordReferenceReads = true }),
                 })
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
    }

    [Fact]
    public async Task AnotherAgencysAlert_ASharedLogsAlert_AndNoAlert_Are404s_ThatSayNothingOfThem()
    {
        // A jurisdiction of its own, so the shared change log's alert is this test's alone.
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        var other = Guid.NewGuid();
        var othersAlert = await OpenAlertAsync(AccessLog(jurisdiction, other), detail: "The other agency's failure.");
        var sharedAlert = await OpenAlertAsync($"records:{jurisdiction}", detail: "The shared log's failure.");
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency, jurisdictionId: jurisdiction);
        using var client = await host.SignedInAsync(admin);

        // The status: neither alert is listed; the shared log is named only as unhealthy.
        var raw = await (await client.GetAsync("/api/v1/audit/status")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(othersAlert.ToString(), raw);
        Assert.DoesNotContain(sharedAlert.ToString(), raw);
        Assert.DoesNotContain(other.ToString(), raw);
        Assert.DoesNotContain("failure", raw);
        var status = JsonDocument.Parse(raw).RootElement;
        Assert.Empty(status.GetProperty("alerts").EnumerateArray());
        var changeLog = status.GetProperty("sharedLogs").EnumerateArray()
            .Single(l => l.GetProperty("name").GetString() == "The jurisdiction's change log");
        Assert.False(changeLog.GetProperty("healthy").GetBoolean());
        Assert.False(status.GetProperty("healthy").GetBoolean());

        foreach (var id in new[] { othersAlert, sharedAlert, Guid.NewGuid() })
        {
            var response = await client.PostAsync(Acknowledgements(id), new { reason = GoodReason });
            var body = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(body));
            var text = Problem.WithoutTrace(body.GetRawText());
            Assert.DoesNotContain(other.ToString(), text);
            Assert.DoesNotContain("failure", text);
        }

        // The other agency's audit manager still finds theirs open.
        var otherAdmin = await host.CreateUserAsync(RoleNames.Admin, agencyId: other, jurisdictionId: jurisdiction);
        using var otherClient = await host.SignedInAsync(otherAdmin);
        Assert.NotNull(AlertIn(await StatusAsync(otherClient), othersAlert));
    }

    [Fact]
    public async Task AReasonOutOfBounds_IsA400UnderReason_AndAnIdentifierTypedIntoIt_IsNeverStored()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency));
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        using var client = await host.SignedInAsync(admin);

        foreach (var body in new object[] { new { reason = "Too short" }, new { reason = new string('x', 501) }, new { } })
        {
            var refused = await Problem.ReadAsync(await client.PostAsync(Acknowledgements(alertId), body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
            Assert.True(refused.GetProperty("errors").TryGetProperty("Reason", out _), refused.GetRawText());
        }

        var notJson = await Problem.ReadAsync(await client.PostAsync(Acknowledgements(alertId),
            new StringContent("{\"reason\": 12", System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest);
        Assert.Equal("bad-request", Problem.Code(notJson));

        const string ssn = "078-05-1120";
        var withSsn = await client.PostAsync(Acknowledgements(alertId), new { reason = $"Called the subject, SSN {ssn}, about the gap." });
        Assert.Equal(HttpStatusCode.NoContent, withSsn.StatusCode);
        Assert.Equal(0, await host.AuditRowsContainingAsync(ssn));
        Assert.Equal(0, await host.AuditRowsContainingAsync("078051120"));
        // The reason is kept, in the acknowledgement's own entry (not only the request's row), with the number as its token.
        var entry = Assert.Single(await RowsOfAsync(admin.UserId), r => r.Action == IntegrityActions.AlertAcknowledged);
        Assert.Equal(AuditCategories.Integrity, entry.Category);
        Assert.Contains("Called the subject, SSN [SSN", entry.Text);
    }

    [Fact]
    public async Task UnsafeMethods_NeedTheAntiforgeryToken()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency));
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        using var client = await host.SignedInAsync(admin);

        foreach (var response in new[]
                 {
                     await client.SendAsync(HttpMethod.Post, "/api/v1/audit/verifications", null, withToken: false),
                     await client.SendAsync(HttpMethod.Post, Acknowledgements(alertId), new { reason = GoodReason }, withToken: false),
                     await client.SendAsync(HttpMethod.Put, "/api/v1/audit/settings", new { purgeSuspended = true }, withToken: false),
                 })
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));

        // Nothing happened: the alert is open and the setting unchanged.
        Assert.NotNull(AlertIn(await StatusAsync(client), alertId));
        var settings = await (await client.GetAsync("/api/v1/audit/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(settings.GetProperty("effective").GetProperty("purgeSuspended").GetBoolean());
    }

    [Fact]
    public async Task AVerification_RunsOnce_ThenWaitsAMinute_AndAnswersTheStatus()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var client = await host.SignedInAsync(command);

        var first = await client.PostAsync("/api/v1/audit/verifications");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var ran = await first.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(ran.GetProperty("verified").GetBoolean());
        Assert.True(ran.GetProperty("status").TryGetProperty("sharedLogs", out _));

        var second = await (await client.PostAsync("/api/v1/audit/verifications")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(second.GetProperty("verified").GetBoolean());
        Assert.True(second.GetProperty("nextAllowedUtc").GetDateTime() > DateTime.UtcNow.AddSeconds(30));

        // The throttle is the agency's: another agency verifies at once.
        var elsewhere = await host.CreateUserAsync(RoleNames.Command, agencyId: Guid.NewGuid());
        using var elsewhereClient = await host.SignedInAsync(elsewhere);
        var theirs = await (await elsewhereClient.PostAsync("/api/v1/audit/verifications")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(theirs.GetProperty("verified").GetBoolean());
    }

    [Fact]
    public async Task TheSettings_AreRead_Changed_AndRefused_InTheCallersAgencyOnly()
    {
        var agency = Guid.NewGuid();
        var other = Guid.NewGuid();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        var otherAdmin = await host.CreateUserAsync(RoleNames.Admin, agencyId: other);
        using var client = await host.SignedInAsync(admin);
        using var otherClient = await host.SignedInAsync(otherAdmin);

        var view = await (await client.GetAsync("/api/v1/audit/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(ConfigurationKeys.DefaultAuditAccessRetentionDays, view.GetProperty("effective").GetProperty("accessRetentionDays").GetInt32());
        var keys = view.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList();
        Assert.Equal([ConfigurationKeys.AuditAccessRetentionDays, ConfigurationKeys.AuditPurgeSuspended, ConfigurationKeys.AuditRecordReferenceReads,
            ConfigurationKeys.AuditIdentifierLookupsPerHour], keys);
        Assert.Equal(ConfigurationKeys.DefaultAuditIdentifierLookupsPerHour,
            view.GetProperty("effective").GetProperty("identifierLookupsPerHour").GetInt32());
        var retention = view.GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("key").GetString() == ConfigurationKeys.AuditAccessRetentionDays);
        Assert.Equal("WholeNumber", retention.GetProperty("kind").GetString());
        Assert.Equal(ConfigurationKeys.MinAuditAccessRetentionDays, retention.GetProperty("minimum").GetInt32());

        var changed = await client.PutAsync("/api/v1/audit/settings", new { accessRetentionDays = 800, purgeSuspended = true });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var effective = await changed.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(800, effective.GetProperty("accessRetentionDays").GetInt32());
        Assert.True(effective.GetProperty("purgeSuspended").GetBoolean());
        Assert.False(effective.GetProperty("recordReferenceReads").GetBoolean());

        // A field left out is kept.
        var kept = await (await client.PutAsync("/api/v1/audit/settings", new { recordReferenceReads = true }))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(800, kept.GetProperty("accessRetentionDays").GetInt32());
        Assert.True(kept.GetProperty("purgeSuspended").GetBoolean());
        Assert.True(kept.GetProperty("recordReferenceReads").GetBoolean());

        var stored = (await (await client.GetAsync("/api/v1/audit/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json))
            .GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("key").GetString() == ConfigurationKeys.AuditAccessRetentionDays);
        Assert.Equal("800", stored.GetProperty("storedValue").GetString());

        // The other agency's are its own.
        var theirs = await (await otherClient.GetAsync("/api/v1/audit/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(ConfigurationKeys.DefaultAuditAccessRetentionDays, theirs.GetProperty("effective").GetProperty("accessRetentionDays").GetInt32());
        Assert.False(theirs.GetProperty("effective").GetProperty("purgeSuspended").GetBoolean());

        var nothing = await Problem.ReadAsync(await client.PutAsync("/api/v1/audit/settings", new { }), HttpStatusCode.BadRequest);
        Assert.True(nothing.GetProperty("errors").TryGetProperty("Settings", out _), nothing.GetRawText());

        var tooShort = await Problem.ReadAsync(await client.PutAsync("/api/v1/audit/settings",
            new { accessRetentionDays = ConfigurationKeys.MinAuditAccessRetentionDays - 1 }), HttpStatusCode.BadRequest);
        Assert.True(tooShort.GetProperty("errors").TryGetProperty("AccessRetentionDays", out _), tooShort.GetRawText());

        var notABoolean = await Problem.ReadAsync(await client.PutAsync("/api/v1/audit/settings", new { purgeSuspended = "yes" }), HttpStatusCode.BadRequest);
        Assert.Equal("bad-request", Problem.Code(notABoolean));

        // The audit settings are not reachable through the agency settings routes.
        var viaConfiguration = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.AuditPurgeSuspended}", new { value = "false" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(viaConfiguration));
    }

    [Fact]
    public async Task EachCall_IsAnAuditReadRow_FromTheApi_AndARefusalIsRecordedToo()
    {
        var agency = Guid.NewGuid();
        var alertId = await OpenAlertAsync(AccessLog(ApiTestHost.JurisdictionId, agency));
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var adminClient = await host.SignedInAsync(admin);
        using var commandClient = await host.SignedInAsync(command);

        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/v1/audit/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync("/api/v1/audit/verifications")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.PostAsync(Acknowledgements(alertId), new { reason = GoodReason })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/v1/audit/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsync("/api/v1/audit/settings", new { recordReferenceReads = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await commandClient.GetAsync("/api/v1/audit/settings")).StatusCode);

        var rows = await RowsOfAsync(admin.UserId);
        foreach (var request in new[] { "GetAuditStatusQuery", "VerifyAuditIntegrityCommand", "AcknowledgeAuditAlertCommand", "GetAuditSettingsQuery", "SetAuditSettingsCommand" })
        {
            var row = Assert.Single(rows, r => r.Request == request);
            Assert.Equal((AuditCategories.AuditRead, AuditSources.Api, AuditOutcomes.Succeeded), (row.Category, row.Source, row.Outcome));
        }

        var refused = Assert.Single(await RowsOfAsync(command.UserId), r => r.Request == "GetAuditSettingsQuery");
        Assert.Equal((AuditCategories.AuditRead, AuditSources.Api, AuditOutcomes.Denied), (refused.Category, refused.Source, refused.Outcome));
    }

    [Fact]
    public async Task TheRoutes_AreInTheDocument_ForAnySignedInUser()
    {
        // As the other routes are: the permission is enforced on the call, not on the document (spec, "Reading the audit log").
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: Guid.NewGuid());
        using var client = await host.SignedInAsync(officer);
        var paths = (await (await client.GetAsync("/api/v1/openapi.json")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json))
            .GetProperty("paths");

        Assert.True(paths.GetProperty("/api/v1/audit/status").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/v1/audit/verifications").TryGetProperty("post", out _));
        var acknowledge = paths.GetProperty("/api/v1/audit/alerts/{id}/acknowledgements").GetProperty("post");
        Assert.True(acknowledge.GetProperty("responses").TryGetProperty("204", out _));
        var settings = paths.GetProperty("/api/v1/audit/settings");
        Assert.True(settings.TryGetProperty("get", out _));
        Assert.True(settings.TryGetProperty("put", out _));
    }
}
