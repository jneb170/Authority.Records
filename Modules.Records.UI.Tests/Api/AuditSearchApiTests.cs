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
        var number = (await ApiRecords.JsonAsync(await officerClient.GetAsync($"/api/v1/incidents/{second}")))
            .GetProperty("recordNumber").GetInt64();
        // A list of both: the second is listed beside the row, whichever is first on it.
        var listed = await ApiRecords.JsonAsync(await officerClient.GetAsync("/api/v1/incidents?pageSize=50"));
        Assert.Contains(listed.GetProperty("page").GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == first);
        Assert.Equal(HttpStatusCode.OK, (await officerClient.PostAsync($"/api/v1/incidents/{second}/report")).StatusCode);

        var page = await SearchAsync(commandClient, new { recordNumber = number, userId = officer.UserId });
        var items = Items(page);
        var list = Assert.Single(items, i => Text(i, "category") == AuditKind.List.ToString());
        var print = Assert.Single(items, i => Text(i, "category") == AuditKind.Print.ToString());
        Assert.Null(Text(print, "accessOutcome"));

        // Each says where it came from and in which session: the officer's one sign-in.
        var session = Text(list, "sessionId");
        Assert.Matches("^[0-9a-f]{32}$", session!);
        Assert.All(items, i => Assert.Equal(AuditSources.Api, Text(i, "source")));
        Assert.All(items, i => Assert.Equal(session, Text(i, "sessionId")));
        Assert.Equal(AuditOutcomes.Succeeded, Text(print, "outcome"));

        // The number as an arrest's finds none of it.
        var asArrest = Items(await SearchAsync(commandClient, new { recordNumber = number, subjectRecordType = "Arrest", userId = officer.UserId }));
        Assert.DoesNotContain(asArrest, i => Text(i, "sessionId") == session);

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
        Assert.All(inSession, i => Assert.Equal(officer.UserId, i.GetProperty("userId").GetGuid()));

        var denied = Items(await SearchAsync(commandClient, new { outcome = AuditOutcomes.Denied, userId = officer.UserId }));
        Assert.Empty(denied);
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
}
