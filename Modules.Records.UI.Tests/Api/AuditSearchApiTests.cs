using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The audit search through <c>POST /api/v1/audit/entries/search</c> (roadmap 1.4 PR 6b), over the real host: who viewed,
/// searched for, printed or exported a record, by its number; the filters by outcome, source, session, request and address;
/// what each entry says of its request (a print's "prepared" change with the outcome of its access entry); and who sees the
/// entries about the audit log itself (D20, the owner's rulings of 6 and 8 December 2026). Each test works in an agency of
/// its own, and finds its own rows by their user, session or request, since the tests in the class share one database.
/// </summary>
public sealed class AuditSearchApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Search = "/api/v1/audit/entries/search";

    private static async Task<JsonElement> SearchAsync(ApiClient client, object body)
    {
        var page = await ApiRecords.JsonAsync(await client.PostAsync(Search, body));
        Assert.True(page.GetProperty("totalCount").GetInt32() <= 200, "A test search should be narrow enough to read in one page.");
        return page;
    }

    private static List<JsonElement> Items(JsonElement page) => page.GetProperty("items").EnumerateArray().ToList();

    private static string? Text(JsonElement item, string property) =>
        item.GetProperty(property).ValueKind == JsonValueKind.Null ? null : item.GetProperty(property).GetString();

    /// <summary>Test arrangement: writes an audit entry as the host's own writers do (an integrity entry, or a request's rows).</summary>
    private async Task WriteAsync(AuditAccessEntry entry)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(entry, CancellationToken.None);
    }

    private static AuditAccessEntry Entry(string category, Guid? jurisdictionId, Guid? agencyId, Guid correlationId,
        string outcome = AuditOutcomes.Succeeded, string message = "Arranged by the test.") => new()
    {
        Category = category,
        ActionType = category == AuditCategories.Integrity ? IntegrityActions.VerificationPassed : category,
        EventType = "AuditSearchApiTests",
        Outcome = outcome,
        Severity = "Information",
        OccurredOnUtc = DateTime.UtcNow,
        JurisdictionId = jurisdictionId,
        AgencyId = agencyId,
        Source = AuditSources.Web,
        CorrelationId = correlationId,
        Message = message,
    };

    [Fact]
    public async Task AnAuditReader_FindsWhoListedAndPrintedARecord_ByItsNumber_WithEachRequestsSessionAndOutcome()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: agency);
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var officerClient = await host.SignedInAsync(officer);
        using var commandClient = await host.SignedInAsync(command);

        var first = await ApiRecords.CreateIncidentAsync(officerClient, "Audit search: first");
        var second = await ApiRecords.CreateIncidentAsync(officerClient, "Audit search: second");
        var firstNumber = await NumberAsync(officerClient, first);
        var secondNumber = await NumberAsync(officerClient, second);
        // A list of both, newest first: the row names the second as its subject, and lists the first only beside it.
        var listed = await ApiRecords.JsonAsync(await officerClient.GetAsync("/api/v1/incidents?pageSize=50"));
        Assert.Equal([second, first], listed.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.OK, (await officerClient.PostAsync($"/api/v1/incidents/{second}/report")).StatusCode);

        // Who listed the first: found through the records the list returned, though the row's own record is the second.
        var list = Assert.Single(Items(await SearchAsync(commandClient, new { recordNumber = firstNumber, userId = officer.UserId })),
            i => Text(i, "category") == AuditKind.List.ToString());
        Assert.Equal(secondNumber, list.GetProperty("recordNumber").GetInt64());
        Assert.Equal("Listed (GetIncidentsPage): 2 results.", Text(list, "message"));
        // As an incident's number, the same; as an arrest's, none of the officer's rows.
        Assert.Contains(Items(await SearchAsync(commandClient, new { recordNumber = firstNumber, subjectRecordType = "Incident", userId = officer.UserId })),
            i => Text(i, "id") == Text(list, "id"));
        Assert.Empty(Items(await SearchAsync(commandClient, new { recordNumber = firstNumber, subjectRecordType = "Arrest", userId = officer.UserId })));

        // Who printed the second: the print's access entry, with its request's session and outcome.
        var items = Items(await SearchAsync(commandClient, new { recordNumber = secondNumber, userId = officer.UserId }));
        Assert.Contains(items, i => Text(i, "id") == Text(list, "id"));
        var print = Assert.Single(items, i => Text(i, "category") == AuditKind.Print.ToString());
        Assert.Null(Text(print, "accessOutcome"));
        Assert.Equal(AuditOutcomes.Succeeded, Text(print, "outcome"));

        // Each says where it came from and in which session: the officer's one sign-in.
        var session = Text(list, "sessionId");
        Assert.Matches("^[0-9a-f]{32}$", session!);
        Assert.All(items, i => Assert.Equal(AuditSources.Api, Text(i, "source")));
        Assert.All(items, i => Assert.Equal(session, Text(i, "sessionId")));

        // One request: the print's access entry and its change, nothing else. The change (the output, written "prepared")
        // says through its access entry's outcome that the copy was handed over.
        var request = Items(await SearchAsync(commandClient, new { correlationId = Text(print, "correlationId") }));
        Assert.Equal(2, request.Count);
        Assert.Equal([AuditCategories.Change, AuditKind.Print.ToString()], request.Select(i => Text(i, "category")!).Order());
        var prepared = Assert.Single(request, i => Text(i, "category") == AuditCategories.Change);
        Assert.Contains("prepared for printing", Text(prepared, "message"));
        Assert.Equal(AuditOutcomes.Succeeded, Text(prepared, "accessOutcome"));

        // The session: everything the officer did in it, the sign-in included; not the command reader's.
        var inSession = Items(await SearchAsync(commandClient, new { sessionId = session, pageSize = 200 }));
        Assert.Contains(inSession, i => Text(i, "category") == AuditCategories.Authentication && Text(i, "actionType") == AuthenticationActions.SignIn);
        Assert.Contains(inSession, i => Text(i, "id") == Text(print, "id"));
        Assert.All(inSession, i => Assert.Equal(officer.UserId, i.GetProperty("userId").GetGuid()));

        // The outcome and the source, each matched: everything the officer did succeeded, and came through the API.
        var succeeded = Items(await SearchAsync(commandClient, new { outcome = AuditOutcomes.Succeeded, userId = officer.UserId, pageSize = 200 }));
        Assert.Contains(succeeded, i => Text(i, "id") == Text(print, "id"));
        Assert.All(succeeded, i => Assert.Equal(AuditOutcomes.Succeeded, Text(i, "outcome")));
        Assert.Empty(Items(await SearchAsync(commandClient, new { outcome = AuditOutcomes.Denied, userId = officer.UserId })));
        var fromApi = Items(await SearchAsync(commandClient, new { source = AuditSources.Api, userId = officer.UserId, pageSize = 200 }));
        // Every row of the session, and the sign-in's first step, made before the session was issued.
        Assert.All(fromApi, i => Assert.Equal(AuditSources.Api, Text(i, "source")));
        Assert.Subset(fromApi.Select(i => Text(i, "id")).ToHashSet(), inSession.Select(i => Text(i, "id")).ToHashSet());
        Assert.Contains(fromApi, i => Text(i, "actionType") == AuthenticationActions.SecondFactorRequired && Text(i, "sessionId") is null);
        Assert.Empty(Items(await SearchAsync(commandClient, new { source = AuditSources.Web, userId = officer.UserId })));
    }

    private static async Task<long> NumberAsync(ApiClient client, Guid incidentId) =>
        (await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();

    [Fact]
    public async Task ARestrictedRecordAListListed_FindsTheListOnlyForAReaderWhoMaySeeIt()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: agency);
        using var officerClient = await host.SignedInAsync(officer);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId: agency));
        // The Auditor reads the log and holds no restricted access; Command may see Sensitive records.
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agencyId: agency));
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agencyId: agency));

        var sensitive = await ApiRecords.CreateIncidentAsync(officerClient, "Audit search: sensitive");
        var open = await ApiRecords.CreateIncidentAsync(officerClient, "Audit search: open");
        var sensitiveNumber = await NumberAsync(officerClient, sensitive);
        var openNumber = await NumberAsync(officerClient, open);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/records/incidents/{sensitive}/restrictions",
            new { category = "Sensitive", reason = "Victim is a public figure." })).StatusCode);
        // The officer wrote it, so still sees it: a list of both names the open one and lists the sensitive one beside it.
        var listed = await ApiRecords.JsonAsync(await officerClient.GetAsync("/api/v1/incidents?pageSize=50"));
        Assert.Equal([open, sensitive], listed.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        static List<JsonElement> Lists(JsonElement page) => Items(page).Where(i => Text(i, "category") == AuditKind.List.ToString()).ToList();

        // Found by the sensitive record's number, the list would say that its search, with its criteria (read in full under
        // any other filter), returned that record: the Auditor does not find it; a reader who may see the record does.
        Assert.Empty(Lists(await SearchAsync(auditor, new { recordNumber = sensitiveNumber, userId = officer.UserId })));
        Assert.Empty(Lists(await SearchAsync(auditor, new { recordNumber = sensitiveNumber, subjectRecordType = "Incident", userId = officer.UserId })));
        var forCommand = Assert.Single(Lists(await SearchAsync(command, new { recordNumber = sensitiveNumber, userId = officer.UserId })));
        Assert.Equal("Listed (GetIncidentsPage): 2 results.", Text(forCommand, "message"));
        // The open record's own rows are the Auditor's to read, the list among them.
        var byOpen = Assert.Single(Lists(await SearchAsync(auditor, new { recordNumber = openNumber, userId = officer.UserId })));
        Assert.Equal(Text(forCommand, "id"), Text(byOpen, "id"));
        Assert.False(byOpen.GetProperty("recordRestricted").GetBoolean());
        // The sensitive record's own rows (its creation, its restriction) are still found, with their text withheld.
        var own = Items(await SearchAsync(auditor, new { recordNumber = sensitiveNumber, subjectRecordType = "Incident" }));
        Assert.NotEmpty(own);
        Assert.All(own, i => Assert.True(i.GetProperty("recordRestricted").GetBoolean()));
    }

    [Fact]
    public async Task TheAddressFilter_FindsTheRowsMadeFromThatAddress()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var client = await host.SignedInAsync(command);
        var address = $"2001:db8::{Random.Shared.Next(1, 0xffff):x}:{Random.Shared.Next(1, 0xffff):x}";
        var from = Guid.NewGuid();
        await WriteAsync(Entry(AuditKind.View.ToString(), ApiTestHost.JurisdictionId, agency, from) with { ClientAddress = address });
        await WriteAsync(Entry(AuditKind.View.ToString(), ApiTestHost.JurisdictionId, agency, Guid.NewGuid()) with { ClientAddress = "2001:db8::1" });

        var row = Assert.Single(Items(await SearchAsync(client, new { clientAddress = address })));
        Assert.Equal(from.ToString(), Text(row, "correlationId"));
        Assert.Equal(address, Text(row, "clientAddress"));
    }

    [Fact]
    public async Task AChangesAccessOutcome_SaysWhenItsRequestDidNotSucceed_FromTheReadersOwnRowsOnly()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var client = await host.SignedInAsync(command);

        // A print whose output was prepared and whose request then failed: the copy was not handed over.
        var failed = Guid.NewGuid();
        await WriteAsync(Entry(AuditCategories.Change, ApiTestHost.JurisdictionId, agency, failed, message: "Report prepared for printing."));
        await WriteAsync(Entry(AuditKind.Print.ToString(), ApiTestHost.JurisdictionId, agency, failed, AuditOutcomes.Failed));
        var rows = Items(await SearchAsync(client, new { correlationId = failed }));
        Assert.Equal(AuditOutcomes.Failed, Text(Assert.Single(rows, i => Text(i, "category") == AuditCategories.Change), "accessOutcome"));
        Assert.Equal(AuditOutcomes.Failed, Text(Assert.Single(rows, i => Text(i, "category") == AuditKind.Print.ToString()), "outcome"));

        // An access entry the reader may not list (another agency's) is not looked through: nothing is said.
        var elsewhere = Guid.NewGuid();
        await WriteAsync(Entry(AuditCategories.Change, ApiTestHost.JurisdictionId, agency, elsewhere));
        await WriteAsync(Entry(AuditKind.Print.ToString(), ApiTestHost.JurisdictionId, Guid.NewGuid(), elsewhere, AuditOutcomes.Denied));
        var change = Assert.Single(Items(await SearchAsync(client, new { correlationId = elsewhere })));
        Assert.Null(Text(change, "accessOutcome"));
    }

    [Fact]
    public async Task EntriesAboutTheAuditLog_AreListedForItsManagers_InTheirOwnJurisdictionAndAgency_AndNeverForAReaderAlone()
    {
        var agency = Guid.NewGuid();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        var elsewhereAdmin = await host.CreateUserAsync(RoleNames.Admin, agencyId: Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var adminClient = await host.SignedInAsync(admin);
        using var commandClient = await host.SignedInAsync(command);
        using var elsewhereClient = await host.SignedInAsync(elsewhereAdmin);

        // The jurisdiction's change log (records:{jurisdiction}), this agency's access log, another agency's, the system's.
        var jurisdictionLog = Guid.NewGuid();
        var ownLog = Guid.NewGuid();
        var otherAgencysLog = Guid.NewGuid();
        var systemLog = Guid.NewGuid();
        await WriteAsync(Entry(AuditCategories.Integrity, ApiTestHost.JurisdictionId, null, jurisdictionLog));
        await WriteAsync(Entry(AuditCategories.Integrity, ApiTestHost.JurisdictionId, agency, ownLog));
        await WriteAsync(Entry(AuditCategories.Integrity, ApiTestHost.JurisdictionId, Guid.NewGuid(), otherAgencysLog));
        await WriteAsync(Entry(AuditCategories.Integrity, null, null, systemLog));

        async Task<int> CountAsync(ApiClient client, Guid correlationId) =>
            (await SearchAsync(client, new { correlationId })).GetProperty("totalCount").GetInt32();

        // The jurisdiction's integrity entries stay with its audit managers (the owner's ruling of 8 December 2026), as do
        // their agency's own; another agency's and the system's are not theirs.
        Assert.Equal(1, await CountAsync(adminClient, jurisdictionLog));
        Assert.Equal(1, await CountAsync(adminClient, ownLog));
        Assert.Equal(0, await CountAsync(adminClient, otherAgencysLog));
        Assert.Equal(0, await CountAsync(adminClient, systemLog));
        Assert.Equal(0, await CountAsync(elsewhereClient, jurisdictionLog));

        // audit.read alone (Command): no integrity entry, whatever the filter, nor anyone's reads of the log.
        foreach (var correlationId in new[] { jurisdictionLog, ownLog })
            Assert.Equal(0, await CountAsync(commandClient, correlationId));
        foreach (var category in new[] { AuditCategories.Integrity, AuditCategories.AuditRead })
            Assert.Equal(0, (await SearchAsync(commandClient, new { category })).GetProperty("totalCount").GetInt32());

        // Each search is itself an audit read, through the API, listed for the managers only.
        var reads = Items(await SearchAsync(adminClient, new { category = AuditCategories.AuditRead, userId = command.UserId }));
        Assert.NotEmpty(reads);
        Assert.All(reads, r => Assert.Equal(AuditSources.Api, Text(r, "source")));
        Assert.Contains(reads, r => Text(r, "outcome") == AuditOutcomes.Succeeded);
        Assert.DoesNotContain(Items(await SearchAsync(commandClient, new { userId = command.UserId, category = "Access" })),
            r => Text(r, "category") == AuditCategories.AuditRead);
    }

    [Fact]
    public async Task AValueNoEntryCanHold_IsA400UnderItsField()
    {
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: Guid.NewGuid());
        using var client = await host.SignedInAsync(command);

        foreach (var (body, field) in new (object Body, string Field)[]
                 {
                     (new { pageSize = 201 }, "Request.PageSize"),
                     (new { page = 0 }, "Request.PageNumber"),
                     (new { outcome = "Maybe" }, "Request.Outcome"),
                     (new { source = "Fax" }, "Request.Source"),
                     (new { category = "Everything" }, "Request.Category"),
                     (new { sort = "Payload" }, "Request.SortField"),
                     (new { subjectRecordType = "Incident" }, "Request.SubjectRecordType"),
                     (new { recordNumber = 0 }, "Request.RecordNumber"),
                     (new { sessionId = new string('a', 65) }, "Request.SessionId"),
                     (new { from = DateTimeOffset.UtcNow, to = DateTimeOffset.UtcNow.AddDays(-1) }, "Request.ToUtc"),
                     // Roadmap 1.4 PR 6b2: the message only, within at most 31 days, both ends given.
                     (new { messageContains = "reason" }, "Request.SearchText"),
                     (new { messageContains = "reason", from = DateTimeOffset.UtcNow.AddDays(-1) }, "Request.SearchText"),
                     (new { messageContains = "reason", from = DateTimeOffset.UtcNow.AddDays(-32), to = DateTimeOffset.UtcNow }, "Request.SearchText"),
                     (new { messageContains = new string('a', 513), from = DateTimeOffset.UtcNow.AddDays(-1), to = DateTimeOffset.UtcNow }, "Request.SearchText"),
                     // The identifier lookup: a kind it takes, by name, given with the value; never a user name.
                     (new { identifierKind = "UserName", identifier = "someone" }, "Request.IdentifierKind"),
                     (new { identifierKind = "None", identifier = "someone" }, "Request.IdentifierKind"),
                     (new { identifierKind = "1", identifier = "123456789" }, "Request.IdentifierKind"),
                     (new { identifier = "123456789" }, "Request.IdentifierKind"),
                     (new { identifierKind = "SocialSecurityNumber" }, "Request.Identifier"),
                     (new { identifierKind = "SocialSecurityNumber", identifier = "--" }, "Request.Identifier"),
                     (new { identifierKind = "SocialSecurityNumber", identifier = new string('1', 101) }, "Request.Identifier"),
                     (new { identifierKind = "DateOfBirth", identifier = "01/02/1980" }, "Request.Identifier"),
                 })
        {
            var problem = await Problem.ReadAsync(await client.PostAsync(Search, body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"{field} in {problem}");
        }
    }

    [Fact]
    public async Task ARoleWithoutAuditRead_Is403_SignedOut401_AndTheTokenIsNeeded()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: agency);
        using var officerClient = await host.SignedInAsync(officer);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officerClient.PostAsync(Search, new { }), HttpStatusCode.Forbidden)));

        using var anonymous = host.NewClient();
        await anonymous.RefreshAntiforgeryTokenAsync();
        Assert.Equal("unauthenticated",
            Problem.Code(await Problem.ReadAsync(await anonymous.PostAsync(Search, new { }), HttpStatusCode.Unauthorized)));

        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var commandClient = await host.SignedInAsync(command);
        var response = await commandClient.SendAsync(HttpMethod.Post, Search, new { }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }

    // ---- Roadmap 1.4 PR 6b2: the identifier lookup and the message search ----

    private static string NewSsn() => Random.Shared.NextInt64(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<string> SsnTokenAsync(string ssn) =>
        Assert.Single(await host.Services.GetRequiredService<IAuditIdentifierTokenLookup>()
            .TokensForAsync(AuditIdentifier.SocialSecurityNumber, ssn, CancellationToken.None));

    /// <summary>The criteria of the audit reads <paramref name="userId"/> made that looked an identifier up, newest first.</summary>
    private async Task<List<(Modules.Records.Application.ReadModels.AuditLogReadModel Row, JsonElement Request)>> LookupsByAsync(Guid userId) =>
        (await host.AuditRowsForAsync(userId))
            .Where(r => r.Category == AuditCategories.AuditRead && r.RequestName == "GetJurisdictionAuditLogsQuery")
            .Select(r => (Row: r, Payload: JsonDocument.Parse(r.Payload).RootElement))
            // A refusal keeps the criteria beside its error codes.
            .Select(r => (r.Row, Request: (r.Payload.TryGetProperty("Criteria", out var criteria) ? criteria : r.Payload).GetProperty("Request")))
            .Where(r => r.Request.TryGetProperty("IdentifierKind", out _))
            .OrderByDescending(r => r.Row.OccurredOnUtc)
            .ToList();

    [Fact]
    public async Task AnIdentifierLookup_FindsTheEntriesHoldingItsToken_AndItsOwnEntryKeepsTheTokenUnderItsKind_NeverTheValue()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        using var client = await host.SignedInAsync(command);
        using var adminClient = await host.SignedInAsync(admin);
        var ssn = NewSsn();
        var token = await SsnTokenAsync(ssn);
        var other = await SsnTokenAsync(NewSsn());

        // A search whose criteria held it, a change whose typed reason held it, one holding another number, and another
        // agency's search holding it.
        var searched = Guid.NewGuid();
        var reasoned = Guid.NewGuid();
        await WriteAsync(Entry(AuditKind.Search.ToString(), ApiTestHost.JurisdictionId, agency, searched) with { Payload = $"{{\"Ssn\":\"{token}\"}}" });
        await WriteAsync(Entry(AuditCategories.Change, ApiTestHost.JurisdictionId, agency, reasoned, message: $"Reopened. Reason: caller gave [SSN:{token}]."));
        await WriteAsync(Entry(AuditKind.Search.ToString(), ApiTestHost.JurisdictionId, agency, Guid.NewGuid()) with { Payload = $"{{\"Ssn\":\"{other}\"}}" });
        await WriteAsync(Entry(AuditKind.Search.ToString(), ApiTestHost.JurisdictionId, Guid.NewGuid(), Guid.NewGuid()) with { Payload = $"{{\"Ssn\":\"{token}\"}}" });

        // Typed either way, the same number has the same token.
        foreach (var typed in new[] { $"{ssn[..3]}-{ssn[3..5]}-{ssn[5..]}", ssn })
        {
            var found = Items(await SearchAsync(client, new { identifierKind = "SocialSecurityNumber", identifier = typed }));
            Assert.Equal([reasoned.ToString(), searched.ToString()],
                found.Select(i => Text(i, "correlationId")!).OrderBy(c => c == searched.ToString()));
        }
        // Another kind is another token: the SSN is not found as a phone number.
        Assert.Empty(Items(await SearchAsync(client, new { identifierKind = "phone", identifier = ssn })));

        // Each lookup is an audit read holding the token under the kind chosen, never the number.
        var lookups = await LookupsByAsync(command.UserId);
        Assert.Equal(3, lookups.Count);
        var ssnLookup = lookups[^1];
        Assert.Equal("SocialSecurityNumber", ssnLookup.Request.GetProperty("IdentifierKind").GetString());
        Assert.Equal(token, ssnLookup.Request.GetProperty("Identifier").GetString());
        Assert.All(lookups, l => Assert.DoesNotContain(ssn, l.Row.Payload + l.Row.Message));
        Assert.All(lookups, l => Assert.DoesNotContain($"{ssn[..3]}-{ssn[3..5]}-{ssn[5..]}", l.Row.Payload + l.Row.Message));
        Assert.NotEqual(token, lookups[0].Request.GetProperty("Identifier").GetString());

        // So the lookups themselves are found by the number, by those who manage the log (D20).
        var forAdmin = Items(await SearchAsync(adminClient, new { identifierKind = "SocialSecurityNumber", identifier = ssn, userId = command.UserId }));
        Assert.Equal(2, forAdmin.Count(i => Text(i, "category") == AuditCategories.AuditRead));
        Assert.DoesNotContain(Items(await SearchAsync(client, new { identifierKind = "SocialSecurityNumber", identifier = ssn, userId = command.UserId })),
            i => Text(i, "category") == AuditCategories.AuditRead);
    }

    [Fact]
    public async Task TheLookupLimit_RefusesAnotherIdentifierPastIt_With429_CountsTheSameOneOnce_AndRecordsTheRefusal()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: agency);
        using var client = await host.SignedInAsync(command);
        using var adminClient = await host.SignedInAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsync("/api/v1/audit/settings", new { identifierLookupsPerHour = 2 })).StatusCode);

        var first = NewSsn();
        var second = NewSsn();
        var third = NewSsn();
        await SearchAsync(client, new { identifierKind = "SocialSecurityNumber", identifier = first });
        await SearchAsync(client, new { identifierKind = "SocialSecurityNumber", identifier = second });
        // The next page, another filter: the same identifier is not counted again.
        await SearchAsync(client, new { identifierKind = "SocialSecurityNumber", identifier = first, page = 2, category = "Access" });

        var refusedResponse = await client.PostAsync(Search, new { identifierKind = "SocialSecurityNumber", identifier = third });
        var retryAfter = Assert.NotNull(refusedResponse.Headers.RetryAfter?.Delta);
        var refused = await Problem.ReadAsync(refusedResponse, HttpStatusCode.TooManyRequests);
        Assert.Equal("audit-lookup-limit", Problem.Code(refused));
        Assert.Equal(2, refused.GetProperty("limit").GetInt32());
        Assert.InRange(refused.GetProperty("retryAfterSeconds").GetInt32(), 1, 3600);
        Assert.Equal(refused.GetProperty("retryAfterSeconds").GetInt32(), (int)retryAfter.TotalSeconds);
        Assert.DoesNotContain(third, refused.ToString());
        // Another user of the agency has a count of their own, and a search without an identifier is never counted.
        var auditor = await host.CreateUserAsync(RoleNames.Auditor, agencyId: agency);
        using var auditorClient = await host.SignedInAsync(auditor);
        await SearchAsync(auditorClient, new { identifierKind = "SocialSecurityNumber", identifier = third });
        await SearchAsync(client, new { category = "Access" });

        // The refusal is recorded, with the token it was asked for.
        var lookups = await LookupsByAsync(command.UserId);
        Assert.Equal(4, lookups.Count);
        Assert.Equal(AuditOutcomes.Rejected, lookups[0].Row.Outcome);
        Assert.Equal(await SsnTokenAsync(third), lookups[0].Request.GetProperty("Identifier").GetString());
        Assert.All(lookups.Skip(1), l => Assert.Equal(AuditOutcomes.Succeeded, l.Row.Outcome));

        // Switched off, none is looked up, not even one looked up already this hour.
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsync("/api/v1/audit/settings", new { identifierLookupsPerHour = 0 })).StatusCode);
        var off = await Problem.ReadAsync(
            await client.PostAsync(Search, new { identifierKind = "SocialSecurityNumber", identifier = first }), HttpStatusCode.TooManyRequests);
        Assert.Equal(0, off.GetProperty("limit").GetInt32());
        Assert.Equal(JsonValueKind.Null, off.GetProperty("retryAfterSeconds").ValueKind);
        // Out of range, the setting is refused.
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await adminClient.PutAsync("/api/v1/audit/settings", new { identifierLookupsPerHour = 101 }), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task AnIdentifierLookup_NeverFindsAnEntryWhoseTextIsWithheldFromTheReader()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: agency);
        using var officerClient = await host.SignedInAsync(officer);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId: agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agencyId: agency));
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agencyId: agency));
        var sensitive = await ApiRecords.CreateIncidentAsync(officerClient, "Audit lookup: sensitive");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/records/incidents/{sensitive}/restrictions",
            new { category = "Sensitive", reason = "Victim is a public figure." })).StatusCode);

        // A view of the restricted incident whose criteria held the number: found, the Auditor would learn what its withheld
        // text says.
        var ssn = NewSsn();
        var viewed = Guid.NewGuid();
        await WriteAsync(Entry(AuditKind.View.ToString(), ApiTestHost.JurisdictionId, agency, viewed) with
        {
            Subjects = [new AuditSubject("Incident", sensitive, null)],
            Payload = $"{{\"Ssn\":\"{await SsnTokenAsync(ssn)}\"}}",
        });

        var lookup = new { identifierKind = "SocialSecurityNumber", identifier = ssn };
        Assert.Empty(Items(await SearchAsync(auditor, lookup)));
        var found = Assert.Single(Items(await SearchAsync(command, lookup)));
        Assert.Equal(viewed.ToString(), Text(found, "correlationId"));
        Assert.False(found.GetProperty("recordRestricted").GetBoolean());
    }

    [Fact]
    public async Task TheMessageSearch_MatchesTheMessageOnly_InAnyLetterCase_WithinTheRange()
    {
        var agency = Guid.NewGuid();
        var command = await host.CreateUserAsync(RoleNames.Command, agencyId: agency);
        using var client = await host.SignedInAsync(command);
        var marker = $"Marker{Guid.NewGuid():N}";
        var inMessage = Guid.NewGuid();
        await WriteAsync(Entry(AuditCategories.Change, ApiTestHost.JurisdictionId, agency, inMessage, message: $"Reopened. Reason: {marker}."));
        await WriteAsync(Entry(AuditKind.Search.ToString(), ApiTestHost.JurisdictionId, agency, Guid.NewGuid()) with { Payload = $"{{\"Q\":\"{marker}\"}}" });

        var now = DateTimeOffset.UtcNow;
        var found = Assert.Single(Items(await SearchAsync(client,
            new { messageContains = marker.ToUpperInvariant(), from = now.AddDays(-30), to = now.AddMinutes(1) })));
        Assert.Equal(inMessage.ToString(), Text(found, "correlationId"));
        // Outside the range, not found.
        Assert.Empty(Items(await SearchAsync(client, new { messageContains = marker, from = now.AddDays(-30), to = now.AddDays(-29) })));
    }
}
