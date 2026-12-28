using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The court order register over HTTP (roadmap 1.20 and 3.3, PR 3) against the real host: an order logged, read, its
/// candidates found, its scope built, declared by one clerk and confirmed by another; a close as no records proposed and
/// confirmed; and the refusals (401, 403 by role, 400 without the antiforgery token or a valid body, 404 for another
/// agency's order with nothing of it said, 409 for a stale version, 422 with the domain's code). A record the caller cannot
/// open is counted among the candidates and never shown, and naming it answers exactly as an id that never existed (D25).
/// No audit row anywhere carries the subject's name or a record the order reaches.
/// </summary>
public sealed class CourtOrderApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static object NewOrder(string subject, string kindCode = CourtOrderKinds.TexasExpunction) => new
    {
        kindCode,
        subjectName = subject,
        court = "County Court at Law No. 9",
        causeNumber = $"CR-{Unique()}",
        receivedOn = AgencyToday().AddDays(-2),
        receivedFrom = "Court",
        receivedBy = "SecureEmail",
        matters = new[] { new { description = "Theft of property", arrestOrConductOn = "2026-11-20" } },
    };

    private static async Task<JsonElement> LogAsync(ApiClient client, string subject, string kindCode = CourtOrderKinds.TexasExpunction) =>
        await JsonAsync(await client.PostAsync("/api/v1/court-orders", NewOrder(subject, kindCode)), HttpStatusCode.Created);

    private static async Task<JsonElement> OrderAsync(ApiClient client, Guid id) =>
        await JsonAsync(await client.GetAsync($"/api/v1/court-orders/{id}"));

    [Fact]
    public async Task An_order_is_logged_its_candidates_found_its_scope_declared_by_one_clerk_and_confirmed_by_another()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var confirmerAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        using var confirmer = await host.SignedInAsync(confirmerAccount);

        var last = $"Quillfeather{Unique()}";
        var person = await CreatePersonAsync(clerk, last);
        var arrest = await CreateArrestAsync(clerk, person);
        var subject = $"Pat {last}";

        // Logged: 201 with the number, the date and its basis, and the order's own address.
        var response = await clerk.PostAsync("/api/v1/court-orders", NewOrder(subject));
        var logged = await JsonAsync(response, HttpStatusCode.Created);
        var id = logged.GetProperty("id").GetGuid();
        Assert.Matches(@"^CO-\d{4}-\d{6}$", logged.GetProperty("number").GetString());
        Assert.Equal("Agency target", logged.GetProperty("dueBasis").GetString());
        Assert.Equal($"/api/v1/court-orders/{id}", response.Headers.Location?.OriginalString);

        // The queue names it without the person; the order carries them; the kinds are the state's.
        var queueResponse = await clerk.GetAsync("/api/v1/court-orders");
        Assert.DoesNotContain(last, await queueResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains((await JsonAsync(queueResponse)).GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
        Assert.Contains((await JsonAsync(await clerk.GetAsync("/api/v1/court-orders/kinds"))).EnumerateArray(),
            k => k.GetProperty("code").GetString() == CourtOrderKinds.TexasExpunction);
        var order = await OrderAsync(clerk, id);
        Assert.Equal(subject, order.GetProperty("subjectName").GetString());
        Assert.Equal("Received", order.GetProperty("status").GetString());

        // The candidates: the person's arrest, matched by name and by the matter's day.
        var candidates = await JsonAsync(await clerk.GetAsync($"/api/v1/court-orders/{id}/candidates"));
        var candidate = Assert.Single(candidates.GetProperty("candidates").EnumerateArray(), c => c.GetProperty("recordId").GetGuid() == arrest);
        var reasons = candidate.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.Contains("Name", reasons);
        Assert.Contains("MatterDate", reasons);
        Assert.Equal("Undecided", candidate.GetProperty("decision").GetString());
        Assert.Equal("Remove", candidate.GetProperty("suggestedDisposition").GetString());
        Assert.Equal(0, candidates.GetProperty("hiddenCount").GetInt32());

        // A matter added and taken off answers 201 with its id, then the order.
        var matter = (await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/matters",
            new { description = "Criminal mischief", arrestOrConductOn = "2026-10-01" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(2, (await OrderAsync(clerk, id)).GetProperty("matters").GetArrayLength());
        var afterRemove = await JsonAsync(await clerk.DeleteAsync($"/api/v1/court-orders/{id}/matters/{matter}"));
        Assert.Equal(1, afterRemove.GetProperty("matters").GetArrayLength());

        // In scope: 201 with the line; the rest set aside; the scope declared.
        var lineId = (await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/scope",
            new { recordType = "Arrest", recordId = arrest, disposition = "Remove" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        candidates = await JsonAsync(await clerk.GetAsync($"/api/v1/court-orders/{id}/candidates"));
        var rest = candidates.GetProperty("candidates").EnumerateArray()
            .Where(c => c.GetProperty("decision").GetString() == "Undecided")
            .Select(c => new { recordType = c.GetProperty("recordType").GetString(), recordId = c.GetProperty("recordId").GetGuid() }).ToList();
        if (rest.Count > 0)
            await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside", new { records = rest, reason = "DifferentPerson" }));
        var scoped = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/scope/complete"));
        Assert.Equal("Scoped", scoped.GetProperty("status").GetString());
        Assert.Equal(lineId, Assert.Single(scoped.GetProperty("scopeLines").EnumerateArray()).GetProperty("id").GetGuid());

        // The clerk who declared it cannot confirm it; another clerk confirms the version they read.
        var scopeVersion = scoped.GetProperty("scopeVersion").GetString();
        var own = await clerk.PostAsync($"/api/v1/court-orders/{id}/confirm", new { scopeVersion });
        Assert.Equal("court-order.second-person", Problem.Code(await Problem.ReadAsync(own, HttpStatusCode.UnprocessableEntity)));
        var stale = await confirmer.PostAsync($"/api/v1/court-orders/{id}/confirm", new { scopeVersion = Guid.NewGuid() });
        Assert.Equal("court-order.scope.stale", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.UnprocessableEntity)));
        var confirmed = await JsonAsync(await confirmer.PostAsync($"/api/v1/court-orders/{id}/confirm", new { scopeVersion }));
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());

        // A hold and its release, a change to the scope after confirmation, and a stale version.
        var held = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/hold", new { reason = "AdviserReview" }));
        Assert.Equal("AdviserReview", held.GetProperty("holdReason").GetString());
        var released = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/release-hold"));
        Assert.Equal(JsonValueKind.Null, released.GetProperty("holdReason").ValueKind);
        var changed = await clerk.PutAsync($"/api/v1/court-orders/{id}/scope/{lineId}", new
        {
            disposition = "Retain", note = "Paragraph 4 lets the agency keep it.", retainClosed = true, expectedVersion = Guid.NewGuid(),
        });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(changed, HttpStatusCode.Conflict)));
        var reopened = await JsonAsync(await clerk.PutAsync($"/api/v1/court-orders/{id}/scope/{lineId}", new
        {
            disposition = "Retain", note = "Paragraph 4 lets the agency keep it.", retainClosed = true,
            expectedVersion = released.GetProperty("version").GetString(), instruction = "Adviser: keep it as paragraph 4 says.",
        }));
        Assert.Equal("Received", reopened.GetProperty("status").GetString());
        var retainedLine = Assert.Single(reopened.GetProperty("scopeLines").EnumerateArray());
        Assert.Equal("Paragraph 4 lets the agency keep it.", retainedLine.GetProperty("note").GetString());
        Assert.Equal("Adviser: keep it as paragraph 4 says.", retainedLine.GetProperty("instruction").GetString());

        // The register's rows never hold the person (the clerk's own rows for the name they created do), its notes, the
        // adviser's instructions, nor the arrest the order reaches.
        Assert.Equal(0, await host.AuditRowsContainingAsync("Paragraph 4"));
        Assert.Equal(0, await host.AuditRowsContainingAsync("Adviser: keep it"));
        var orderRows = (await host.AuditRowsForAsync(clerkAccount.UserId)).Concat(await host.AuditRowsForAsync(confirmerAccount.UserId))
            .Where(r => r.RecordType == "CourtOrder" || (r.RequestName != null && r.RequestName.Contains("CourtOrder"))).ToList();
        Assert.Contains(orderRows, r => r.RequestName != null && r.RequestName.Contains("GetCourtOrderCandidatesQuery"));
        Assert.All(orderRows, r =>
        {
            var row = r.Message + r.Payload;
            Assert.DoesNotContain(last, row, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(arrest.ToString(), row, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(arrest, r.AggregateId);
        });
    }

    /// <summary>Roadmap 1.20 PR 8a (D17): who is taken off an arrest, how it happened, who takes their place, and whose each detail is.</summary>
    [Fact]
    public async Task A_mistaken_identity_says_who_takes_the_place_and_whose_each_detail_is_before_the_scope_is_declared()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var (last, realLast) = ($"Quillfeather{Unique()}", $"Vexley{Unique()}");
        var (person, real) = (await CreatePersonAsync(clerk, last), await CreatePersonAsync(clerk, realLast));
        var arrest = await CreateArrestAsync(clerk, person);
        // A detail says which record it was learned from when it is entered on that record's own page, not on the name's.
        await host.SendAsAsync(clerkAccount, new SaveNameAliasCommand(real, null, null, last, "Pat", null, InvolvementOwnerTypes.Arrest, arrest));
        var id = (await LogAsync(clerk, $"Pat {last}", CourtOrderKinds.TexasExpunctionIdentity)).GetProperty("id").GetGuid();
        var scope = $"/api/v1/court-orders/{id}/scope";
        async Task<string> RefusedAsync(HttpResponseMessage response) => Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity))!;

        // The basis is asked and one of two, and the substitute is somebody else.
        object Line(string? basis, Guid? substitute) => new
        {
            recordType = "Arrest", recordId = arrest, disposition = "ReIdentify", personNameId = person, identityBasis = basis, substituteNameId = substitute,
            protectionOrderNamedWrongPerson = true,
        };
        Assert.Equal("court-order.identity", await RefusedAsync(await clerk.PostAsync(scope, Line(null, real))));
        await Problem.ReadAsync(await clerk.PostAsync(scope, Line("Unknown", real)), HttpStatusCode.BadRequest);
        Assert.Equal("court-order.substitute", await RefusedAsync(await clerk.PostAsync(scope, Line("GivenFalsely", person))));
        var line = (await JsonAsync(await clerk.PostAsync(scope, Line("GivenFalsely", real)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var added = Assert.Single((await OrderAsync(clerk, id)).GetProperty("scopeLines").EnumerateArray());
        Assert.Equal(("GivenFalsely", real, true, 1), (added.GetProperty("identityBasis").GetString(), added.GetProperty("substituteNameId").GetGuid(),
            added.GetProperty("protectionOrderNamedWrongPerson").GetBoolean(), added.GetProperty("undecidedRows").GetInt32()));

        // The detail on the other's name record repeats the person: it is suggested to go, and nothing is decided until somebody says so.
        var details = await JsonAsync(await clerk.GetAsync($"{scope}/{line}/rows"));
        var row = Assert.Single(details.GetProperty("rows").EnumerateArray());
        Assert.Equal(("Alias", real, "Delete", JsonValueKind.Null), (row.GetProperty("kind").GetString(), row.GetProperty("nameId").GetGuid(),
            row.GetProperty("suggestedDecision").GetString(), row.GetProperty("decision").ValueKind));
        var rest = (await JsonAsync(await clerk.GetAsync($"/api/v1/court-orders/{id}/candidates"))).GetProperty("candidates").EnumerateArray()
            .Where(c => c.GetProperty("decision").GetString() == "Undecided")
            .Select(c => new { recordType = c.GetProperty("recordType").GetString(), recordId = c.GetProperty("recordId").GetGuid() }).ToList();
        if (rest.Count > 0)
            await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside", new { records = rest, reason = "DifferentPerson" }));
        Assert.Equal("court-order.rows", await RefusedAsync(await clerk.PostAsync($"{scope}/complete")));

        // A body that is not valid, one that names another detail, a stale version, and the decision.
        var read = details.GetProperty("version").GetString();
        object Decide(object? rowId, string? digest, string? decision, object? version = null) => new { rows = new[] { new { rowId, digest, decision } }, expectedVersion = version ?? read };
        var (rowId, digest) = (row.GetProperty("rowId").GetGuid(), row.GetProperty("digest").GetString());
        await Problem.ReadAsync(await clerk.PostAsync($"{scope}/{line}/rows", new { }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await clerk.PostAsync($"{scope}/{line}/rows", Decide(null, null, null)), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await clerk.PostAsync($"{scope}/{line}/rows", new { rows = new[] { new { rowId, digest, decision = "Keep" } } }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await clerk.PostAsync($"{scope}/{line}/rows", Decide(rowId, digest, "Hide")), HttpStatusCode.BadRequest);
        Assert.Equal("court-order.rows", await RefusedAsync(await clerk.PostAsync($"{scope}/{line}/rows", Decide(Guid.NewGuid(), digest, "Keep"))));
        Assert.Equal("court-order.rows", await RefusedAsync(await clerk.PostAsync($"{scope}/{line}/rows", Decide(rowId, new string('a', 64), "Keep"))));
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"{scope}/{line}/rows", Decide(rowId, digest, "Delete", Guid.NewGuid())), HttpStatusCode.Conflict)));
        var decided = await JsonAsync(await clerk.PostAsync($"{scope}/{line}/rows", Decide(rowId, digest, "Delete")));
        Assert.Equal(0, Assert.Single(decided.GetProperty("scopeLines").EnumerateArray()).GetProperty("undecidedRows").GetInt32());
        Assert.Equal("Scoped", (await JsonAsync(await clerk.PostAsync($"{scope}/complete"))).GetProperty("status").GetString());

        // A line that is not there, and another agency's order, are not found; a role without the register is refused.
        await Problem.ReadAsync(await clerk.GetAsync($"{scope}/{Guid.NewGuid()}/rows"), HttpStatusCode.NotFound);
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        await Problem.ReadAsync(await elsewhere.GetAsync($"{scope}/{line}/rows"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await elsewhere.PostAsync($"{scope}/{line}/rows", Decide(rowId, digest, "Keep")), HttpStatusCode.NotFound);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await Problem.ReadAsync(await officer.GetAsync($"{scope}/{line}/rows"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{scope}/{line}/rows", Decide(rowId, digest, "Keep")), HttpStatusCode.Forbidden);

        // Nothing the register wrote says who was mistaken for whom, or which detail was whose.
        var written = (await host.AuditRowsForAsync(clerkAccount.UserId))
            .Where(r => r.RecordType == "CourtOrder" || (r.RequestName != null && r.RequestName.Contains("CourtOrder"))).ToList();
        Assert.NotEmpty(written);
        Assert.All(written, r => Assert.All([last, realLast, arrest.ToString(), person.ToString(), real.ToString(), rowId.ToString(), "GivenFalsely"],
            word => Assert.DoesNotContain(word, r.Message + r.Payload, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task No_records_is_proposed_once_every_candidate_is_set_aside_and_confirmed_by_a_second_clerk()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var confirmer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var last = $"Quillfeather{Unique()}";
        var arrest = await CreateArrestAsync(clerk, await CreatePersonAsync(clerk, last));
        var id = (await LogAsync(clerk, $"Pat {last}")).GetProperty("id").GetGuid();

        var undecided = await clerk.PostAsync($"/api/v1/court-orders/{id}/close", new { outcome = "NoRecords", note = "Searched." });
        Assert.Equal("court-order.candidates-undecided", Problem.Code(await Problem.ReadAsync(undecided, HttpStatusCode.UnprocessableEntity)));

        // A set-aside needs its reason's note, answers only a candidate, and can be taken back.
        var noNote = await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside",
            new { records = new[] { new { recordType = "Arrest", recordId = arrest } }, reason = "NotCoveredByOrder" });
        Assert.Equal("court-order.note", Problem.Code(await Problem.ReadAsync(noNote, HttpStatusCode.UnprocessableEntity)));
        // Handled by hand is for a warrant or a protection order, which no scope line can carry.
        var byHand = await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside",
            new { records = new[] { new { recordType = "Arrest", recordId = arrest } }, reason = "HandledByHand", note = "Sent to the court." });
        Assert.Equal("court-order.set-aside", Problem.Code(await Problem.ReadAsync(byHand, HttpStatusCode.UnprocessableEntity)));
        var badReason = await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside",
            new { records = new[] { new { recordType = "Name", recordId = arrest } }, reason = "Unrelated" });
        Assert.Equal(["Reason", "Records[0].RecordType"],
            (await Problem.ReadAsync(badReason, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name).Order());
        var setAside = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside",
            new { records = new[] { new { recordType = "Arrest", recordId = arrest } }, reason = "DifferentPerson" }));
        var setAsideId = Assert.Single(setAside.GetProperty("setAsides").EnumerateArray()).GetProperty("id").GetGuid();
        var takenBack = await JsonAsync(await clerk.DeleteAsync($"/api/v1/court-orders/{id}/set-aside/{setAsideId}"));
        Assert.Empty(takenBack.GetProperty("setAsides").EnumerateArray());
        await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/set-aside",
            new { records = new[] { new { recordType = "Arrest", recordId = arrest } }, reason = "DifferentPerson" }));

        var proposed = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/close", new { outcome = "NoRecords", note = "The only match is another man." }));
        Assert.Equal("NoRecords", proposed.GetProperty("proposedOutcome").GetString());
        var version = proposed.GetProperty("version").GetString();
        var own = await clerk.PostAsync($"/api/v1/court-orders/{id}/close/confirm", new { outcome = "NoRecords", version });
        Assert.Equal("court-order.second-person", Problem.Code(await Problem.ReadAsync(own, HttpStatusCode.UnprocessableEntity)));
        var noVersion = await confirmer.PostAsync($"/api/v1/court-orders/{id}/close/confirm", new { outcome = "NoRecords" });
        Assert.Contains("Version", (await Problem.ReadAsync(noVersion, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        var closed = await JsonAsync(await confirmer.PostAsync($"/api/v1/court-orders/{id}/close/confirm", new { outcome = "NoRecords", version }));
        Assert.Equal("NoRecords", closed.GetProperty("status").GetString());

        // A petition notice that never became an order is withdrawn at once; a proposal can be taken back.
        var notice = (await JsonAsync(await clerk.PostAsync("/api/v1/court-orders", new { kindCode = CourtOrderKinds.TexasExpunction, subjectName = $"Pat {last}", court = "County Court" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal("Noticed", (await OrderAsync(clerk, notice)).GetProperty("status").GetString());
        var received = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{notice}/receipt",
            new { receivedOn = AgencyToday(), receivedFrom = "Court", receivedBy = "Fax" }));
        Assert.Equal("Received", received.GetProperty("status").GetString());
        var noDate = await clerk.PostAsync($"/api/v1/court-orders/{notice}/receipt", new { receivedFrom = "Court", receivedBy = "Fax" });
        Assert.Contains("ReceivedOn", (await Problem.ReadAsync(noDate, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        var withdrawing = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{notice}/close", new { outcome = "Withdrawn", note = "Logged twice." }));
        Assert.Equal("Withdrawn", withdrawing.GetProperty("proposedOutcome").GetString());
        var cancelled = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{notice}/close/cancel"));
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("proposedOutcome").ValueKind);
        var dated = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{notice}/due-date", new { dueOn = AgencyToday().AddDays(3), note = "The adviser asked for it sooner." }));
        Assert.True(dated.GetProperty("dueSetByHand").GetBoolean());
    }

    /// <summary>Roadmap 1.20 PR 7b-1a: an order to seal is a custodian of records' to confirm, who is shown first what closes with its reports.</summary>
    [Fact]
    public async Task An_order_to_seal_waits_for_a_custodian_who_reads_what_closes_with_it_and_confirms()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var last = $"Quillfeather{Unique()}";
        var incident = await CreateIncidentAsync(clerk);
        var arrest = await CreateArrestAsync(clerk, await CreatePersonAsync(clerk, last), incident);
        var id = (await LogAsync(clerk, $"Pat {last}", CourtOrderKinds.TexasJuvenileSealing)).GetProperty("id").GetGuid();
        foreach (var (recordType, recordId) in new[] { ("Arrest", arrest), ("Incident", incident) })
            await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/scope", new { recordType, recordId, disposition = "Seal" }), HttpStatusCode.Created);
        var scoped = await JsonAsync(await clerk.PostAsync($"/api/v1/court-orders/{id}/scope/complete"));
        var scopeVersion = scoped.GetProperty("scopeVersion").GetString();

        // Nobody holds the role: the order says that it waits, on the queue too.
        Assert.False(scoped.GetProperty("confirmedByCustodian").GetBoolean());
        Assert.True(scoped.GetProperty("needsCustodian").GetBoolean());
        var queued = (await JsonAsync(await clerk.GetAsync("/api/v1/court-orders"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.True(queued.GetProperty("needsCustodian").GetBoolean());

        // Somebody does: a second clerk cannot confirm, and what closes with the report is not a clerk's to read.
        // The custodian's role opens a sealed record and reads no kind of record by itself, so they are in the Records role too.
        var custodianAccount = await host.CreateUserAsync(RoleNames.CustodianOfRecords, agency);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(custodianAccount.UserId.ToString()))!, RoleNames.Records)).Succeeded);
        }
        using var custodian = await host.SignedInAsync(custodianAccount);
        Assert.True((await OrderAsync(clerk, id)).GetProperty("confirmedByCustodian").GetBoolean());
        var notTheirs = await second.PostAsync($"/api/v1/court-orders/{id}/confirm", new { scopeVersion });
        Assert.Equal("court-order.custodian", Problem.Code(await Problem.ReadAsync(notTheirs, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/v1/court-orders/{id}/closes-with")).StatusCode);
        await Problem.ReadAsync(await custodian.GetAsync($"/api/v1/court-orders/{Guid.NewGuid()}/closes-with"), HttpStatusCode.NotFound);

        // What the names on a record that is to be sealed keep is the custodian's to read and to decide (PR 7b-1b, B7).
        var lineId = scoped.GetProperty("scopeLines").EnumerateArray().First().GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/v1/court-orders/{id}/scope/{lineId}/name-fields")).StatusCode);
        await Problem.ReadAsync(await custodian.GetAsync($"/api/v1/court-orders/{Guid.NewGuid()}/scope/{lineId}/name-fields"), HttpStatusCode.NotFound);
        var nameFields = await JsonAsync(await custodian.GetAsync($"/api/v1/court-orders/{id}/scope/{lineId}/name-fields"));
        Assert.Empty(nameFields.GetProperty("fields").EnumerateArray()); // the person holds no number of a booking
        Assert.Equal(0, nameFields.GetProperty("hidden").GetInt32());
        var decision = new { expectedVersion = nameFields.GetProperty("version").GetString(), fields = new[] { new { nameId = Guid.NewGuid(), field = "FbiNumber", digest = new string('0', 64), clear = true } } };
        var notShown = await custodian.PostAsync($"/api/v1/court-orders/{id}/scope/{lineId}/name-fields", decision);
        Assert.Equal("court-order.name-fields", Problem.Code(await Problem.ReadAsync(notShown, HttpStatusCode.UnprocessableEntity)));
        // A decision that does not say whether the field is cleared is none: it is not taken for one to keep it.
        var silent = new { decision.expectedVersion, fields = new[] { new { nameId = Guid.NewGuid(), field = "FbiNumber", digest = new string('0', 64) } } };
        Assert.Contains("cleared or kept", (await Problem.ReadAsync(await custodian.PostAsync($"/api/v1/court-orders/{id}/scope/{lineId}/name-fields", silent), HttpStatusCode.BadRequest)).ToString());
        var notACustodian = await clerk.PostAsync($"/api/v1/court-orders/{id}/scope/{lineId}/name-fields", decision);
        Assert.Equal("court-order.custodian", Problem.Code(await Problem.ReadAsync(notACustodian, HttpStatusCode.UnprocessableEntity)));

        var closes = await JsonAsync(await custodian.GetAsync($"/api/v1/court-orders/{id}/closes-with"));
        var report = Assert.Single(closes.GetProperty("reports").EnumerateArray());
        Assert.Equal(incident, report.GetProperty("incidentId").GetGuid());
        Assert.Empty(report.GetProperty("otherPeople").EnumerateArray());
        Assert.Empty(report.GetProperty("loseTheirReport").EnumerateArray());
        var confirmed = await JsonAsync(await custodian.PostAsync($"/api/v1/court-orders/{id}/confirm", new { scopeVersion }));
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        Assert.False(confirmed.GetProperty("needsCustodian").GetBoolean());
    }

    [Fact]
    public async Task A_record_the_caller_cannot_open_is_counted_never_shown_and_named_it_answers_as_an_unknown_id()
    {
        // A Supervisor whose agency gave them the register but not the read of arrests (set before the agency's roles are
        // first read and cached).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.ArrestRead)]);
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var last = $"Quillfeather{Unique()}";
        var arrest = await CreateArrestAsync(clerk, await CreatePersonAsync(clerk, last));
        var arrestNumber = (await JsonAsync(await clerk.GetAsync($"/api/v1/arrests/{arrest}"))).GetProperty("recordNumber").GetInt64();
        using var blind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = (await LogAsync(blind, $"Pat {last}")).GetProperty("id").GetGuid();

        var candidatesResponse = await blind.GetAsync($"/api/v1/court-orders/{id}/candidates");
        var text = await candidatesResponse.Content.ReadAsStringAsync();
        var candidates = await JsonAsync(candidatesResponse);
        Assert.Empty(candidates.GetProperty("candidates").EnumerateArray());
        Assert.Equal(1, candidates.GetProperty("hiddenCount").GetInt32());
        Assert.Equal(1, candidates.GetProperty("hiddenUndecidedCount").GetInt32());
        Assert.DoesNotContain(arrest.ToString(), text, StringComparison.OrdinalIgnoreCase);
        // Name and arrest numbers count from the same start: the arrest's number is looked for where an arrest would be.
        Assert.DoesNotContain(arrestNumber.ToString(), candidates.GetProperty("candidates").GetRawText(), StringComparison.Ordinal);

        // Naming it answers exactly as an id that never existed, on every route that takes a record.
        static async Task<string> Refused(HttpResponseMessage response) => Problem.WithoutTrace(await response.Content.ReadAsStringAsync());
        foreach (var (hidden, unknown) in new[]
        {
            (await blind.PostAsync($"/api/v1/court-orders/{id}/scope", new { recordType = "Arrest", recordId = arrest, disposition = "Remove" }),
             await blind.PostAsync($"/api/v1/court-orders/{id}/scope", new { recordType = "Arrest", recordId = Guid.NewGuid(), disposition = "Remove" })),
            (await blind.PostAsync($"/api/v1/court-orders/{id}/set-aside", new { records = new[] { new { recordType = "Arrest", recordId = arrest } }, reason = "DifferentPerson" }),
             await blind.PostAsync($"/api/v1/court-orders/{id}/set-aside", new { records = new[] { new { recordType = "Arrest", recordId = Guid.NewGuid() } }, reason = "DifferentPerson" })),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, hidden.StatusCode);
            Assert.Equal(unknown.StatusCode, hidden.StatusCode);
            Assert.Equal(await Refused(unknown), await Refused(hidden));
        }

        // Nor can they declare a scope or close the order while it is undecided.
        var undecided = await blind.PostAsync($"/api/v1/court-orders/{id}/close", new { outcome = "NoRecords", note = "Searched." });
        Assert.Equal("court-order.candidates-undecided", Problem.Code(await Problem.ReadAsync(undecided, HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task The_register_is_closed_to_other_roles_and_agencies_and_refuses_what_is_not_valid()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        var last = $"Quillfeather{Unique()}";
        var logged = await LogAsync(clerk, $"Pat {last}");
        var id = logged.GetProperty("id").GetGuid();

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/court-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/court-orders/{id}")).StatusCode);

        // An officer holds no register permission, and the administrator holds none of these restricted duties.
        foreach (var client in new[] { officer, admin })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/court-orders"), HttpStatusCode.Forbidden)));
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/court-orders/{id}"), HttpStatusCode.Forbidden)));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/court-orders/{id}/candidates")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/court-orders", NewOrder("Pat Nobody"))).StatusCode);
        }

        // Another agency's clerk: the order does not exist for them, and nothing of it is said.
        foreach (var path in new[] { $"/api/v1/court-orders/{id}", $"/api/v1/court-orders/{id}/candidates", $"/api/v1/court-orders/{Guid.NewGuid()}" })
        {
            var response = await outsider.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(last, body, StringComparison.Ordinal);
            Assert.DoesNotContain(logged.GetProperty("number").GetString()!, body, StringComparison.Ordinal);
        }
        var notTheirs = await outsider.PostAsync($"/api/v1/court-orders/{id}/hold", new { reason = "AdviserReview" });
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(notTheirs, HttpStatusCode.NotFound)));
        Assert.DoesNotContain(id, (await JsonAsync(await outsider.GetAsync("/api/v1/court-orders"))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        // Antiforgery and validation, before anything is recorded.
        var withoutToken = await clerk.SendAsync(HttpMethod.Post, "/api/v1/court-orders", NewOrder("Pat Tokenless"), withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));
        var invalid = await Problem.ReadAsync(await clerk.PostAsync("/api/v1/court-orders", new
        {
            kindCode = CourtOrderKinds.TexasExpunction, subjectName = "", court = new string('c', 201), receivedOn = AgencyToday(),
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        Assert.Equal(["Court", "ReceivedBy", "ReceivedFrom", "SubjectName"], invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order());
        var noScopeVersion = await clerk.PostAsync($"/api/v1/court-orders/{id}/confirm", new { });
        Assert.Contains("ScopeVersion", (await Problem.ReadAsync(noScopeVersion, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        var tooLong = await clerk.PostAsync($"/api/v1/court-orders/{id}/matters", new { description = new string('m', 301) });
        Assert.Contains("Matter.Description", (await Problem.ReadAsync(tooLong, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));

        // The domain's refusals: a kind the state does not offer, a scope with no record, a matter not on the order.
        var oklahoma = await clerk.PostAsync("/api/v1/court-orders", NewOrder("Pat Elsewhere", kindCode: "TX-NOT-A-KIND"));
        Assert.Equal("court-order.kind", Problem.Code(await Problem.ReadAsync(oklahoma, HttpStatusCode.UnprocessableEntity)));
        var empty = await clerk.PostAsync($"/api/v1/court-orders/{id}/scope/complete");
        Assert.Equal("court-order.scope", Problem.Code(await Problem.ReadAsync(empty, HttpStatusCode.UnprocessableEntity)));
        var noMatter = await clerk.DeleteAsync($"/api/v1/court-orders/{id}/matters/{Guid.NewGuid()}");
        Assert.Equal("court-order.matter", Problem.Code(await Problem.ReadAsync(noMatter, HttpStatusCode.UnprocessableEntity)));
        var stale = await clerk.PostAsync($"/api/v1/court-orders/{id}/hold", new { reason = "AdviserReview", expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
    }

    [Fact]
    public async Task An_agency_outside_texas_is_offered_only_the_kinds_that_cite_no_statute()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, "OK");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        var kinds = (await JsonAsync(await clerk.GetAsync("/api/v1/court-orders/kinds"))).EnumerateArray().ToList();
        Assert.NotEmpty(kinds);
        Assert.All(kinds, k =>
        {
            Assert.DoesNotContain("TX", k.GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, k.GetProperty("authority").ValueKind);
            Assert.True(k.GetProperty("needsAuthority").GetBoolean());
        });
        var texas = await clerk.PostAsync("/api/v1/court-orders", NewOrder("Pat Elsewhere"));
        Assert.Equal("court-order.kind", Problem.Code(await Problem.ReadAsync(texas, HttpStatusCode.UnprocessableEntity)));

        var generic = await JsonAsync(await clerk.PostAsync("/api/v1/court-orders", new
        {
            kindCode = CourtOrderKinds.GenericRemove, subjectName = $"Pat Elsewhere{Unique()}", court = "District Court",
            authority = "22 O.S. sec. 18", receivedOn = AgencyToday(), receivedFrom = "Court", receivedBy = "CertifiedMail",
            matters = new[] { new { description = "Larceny" } },
        }), HttpStatusCode.Created);
        var candidates = await JsonAsync(await clerk.GetAsync($"/api/v1/court-orders/{generic.GetProperty("id").GetGuid()}/candidates"));
        Assert.Equal(JsonValueKind.Null, candidates.GetProperty("juvenileNote").ValueKind);
        Assert.Equal(JsonValueKind.Null, candidates.GetProperty("reachesPersonNote").ValueKind);
        Assert.Equal(JsonValueKind.Array, candidates.GetProperty("otherRecords").ValueKind);
        Assert.DoesNotContain("Family Code", candidates.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("55A", candidates.GetRawText(), StringComparison.Ordinal);
    }
}
