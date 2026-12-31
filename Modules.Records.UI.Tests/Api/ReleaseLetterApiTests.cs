using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using UglyToad.PdfPig;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Letters to a requester over HTTP (Documents/specs/3.4-letters-and-fees.md) against the real host: a draft started,
/// saved, made final as a real PDF, downloaded byte for byte and marked sent, with the request's step recorded; the
/// refusals (403 by role and for a switched-off module, 404 outside the agency or under another request, 409
/// concurrency, 422 with the domain's code); the agency's wording under admin.config; and an audit trail that names the
/// request and never holds what the clerk typed.
/// </summary>
public sealed class ReleaseLetterApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_letter_is_written_made_final_as_a_pdf_downloaded_and_marked_sent()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var requester = $"Quentin Requesterly {Unique()}";
        var requestId = await LogAsync(clerk, requester);
        var number = (await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"))).GetProperty("number").GetString();

        // The request offers the letters of the agency's state, each with its provision.
        var request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Contains(request.GetProperty("letterKinds").EnumerateArray(),
            k => k.GetProperty("kind").GetString() == "Clarification" && k.GetProperty("citation").GetString() == "Gov't Code 552.222");
        Assert.Empty(request.GetProperty("letters").EnumerateArray());

        // Started: 201 with the letter's own address, addressed from the request.
        var started = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "Clarification" });
        var letterId = (await JsonAsync(started, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var path = $"/api/v1/release-requests/{requestId}/letters/{letterId}";
        Assert.Equal(path, started.Headers.Location?.OriginalString);
        var draft = await JsonAsync(await clerk.GetAsync(path));
        Assert.Equal(("Draft", requester, $"{number}-L1"),
            (draft.GetProperty("status").GetString(), draft.GetProperty("recipientName").GetString(), draft.GetProperty("number").GetString()));
        Assert.Equal(["question"], draft.GetProperty("missing").EnumerateArray().Select(m => m.GetProperty("code").GetString()));
        Assert.False(draft.GetProperty("wordingReviewed").GetBoolean());
        Assert.Contains(draft.GetProperty("signers").EnumerateArray(), s => s.GetProperty("userId").GetGuid() == clerkAccount.UserId);

        // Not final while it needs a fact or the tick, and never from an old read.
        var incomplete = await clerk.PostAsync($"{path}/final", new { textChecked = true, expectedVersion = draft.GetProperty("version").GetString(), textFingerprint = draft.GetProperty("textFingerprint").GetString() });
        Assert.Equal("release.letter.incomplete", Problem.Code(await Problem.ReadAsync(incomplete, HttpStatusCode.UnprocessableEntity)));
        var question = $"Which of the two reports {Unique()} do you mean?";
        var saved = await JsonAsync(await clerk.PutAsync(path, new
        {
            recipientName = requester, address = "PO Box 12\nAlder, TX 75000", body = question, signerUserId = clerkAccount.UserId,
            expectedVersion = draft.GetProperty("version").GetString(),
        }));
        Assert.Empty(saved.GetProperty("missing").EnumerateArray());
        Assert.Equal(["PO Box 12", "Alder, TX 75000"], saved.GetProperty("preview").GetProperty("addressLines").EnumerateArray().Select(l => l.GetString()));
        Assert.Contains(saved.GetProperty("preview").GetProperty("paragraphs").EnumerateArray(),
            p => p.GetProperty("source").GetString() == "Typed" && p.GetProperty("text").GetString() == question);
        var stale = await clerk.PostAsync($"{path}/final", new { textChecked = true, expectedVersion = draft.GetProperty("version").GetString(), textFingerprint = draft.GetProperty("textFingerprint").GetString() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
        var unchecked_ = await clerk.PostAsync($"{path}/final", new { textChecked = false, expectedVersion = saved.GetProperty("version").GetString(), textFingerprint = saved.GetProperty("textFingerprint").GetString() });
        Assert.Equal("release.letter.unchecked", Problem.Code(await Problem.ReadAsync(unchecked_, HttpStatusCode.UnprocessableEntity)));
        var early = await clerk.GetAsync($"{path}/file");
        Assert.Equal(HttpStatusCode.NotFound, early.StatusCode);

        // Final: the PDF is drawn once and kept, logged as a print of the request to its requester, never by name.
        var final = await JsonAsync(await clerk.PostAsync($"{path}/final", new { textChecked = true, expectedVersion = saved.GetProperty("version").GetString(), textFingerprint = saved.GetProperty("textFingerprint").GetString() }));
        Assert.StartsWith("P-", final.GetProperty("outputNumber").GetString());
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, RecordOutputs.ReleaseLetter));
        var finalRow = Assert.Single(await host.AuditRowsForAsync(clerkAccount.UserId),
            r => r.RequestName == "FinalizeReleaseLetterCommand" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal((AuditKind.Print.ToString(), "ReleaseRequest", requestId), (finalRow.Category, finalRow.RecordType, finalRow.AggregateId));

        var file = await clerk.GetAsync($"{path}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{number}-L1.pdf", file.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(file.Headers.CacheControl?.NoStore);
        var bytes = await file.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(final.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)), ignoreCase: true);
        using (var pdf = PdfDocument.Open(bytes))
        {
            var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
            Assert.Contains(requester, text, StringComparison.Ordinal);
            Assert.Contains("PO Box 12", text, StringComparison.Ordinal);
            Assert.Contains(question, text, StringComparison.Ordinal);
            Assert.Contains("Government Code section 552.222(b)", text, StringComparison.Ordinal);
            Assert.Contains("considered to have been withdrawn", text, StringComparison.Ordinal);
            Assert.Contains("Records Tester", text, StringComparison.Ordinal);
            Assert.Contains("For the Officer for Public Information", text, StringComparison.Ordinal);
            Assert.Contains(final.GetProperty("outputNumber").GetString()!, text, StringComparison.Ordinal);
            // The file's own properties name the letter, never the requester.
            var metadata = string.Join("\n", pdf.Information.Title, pdf.Information.Subject, pdf.Information.Author, pdf.Information.Keywords);
            Assert.DoesNotContain(requester, metadata, StringComparison.OrdinalIgnoreCase);
        }
        var download = Assert.Single(await host.AuditRowsForAsync(clerkAccount.UserId),
            r => r.RequestName == "GetReleaseLetterFileQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal((AuditKind.Export.ToString(), "ReleaseRequest", requestId), (download.Category, download.RecordType, download.AggregateId));

        // Final is not sent: the request has no step, and says the letter is not sent.
        request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Empty(request.GetProperty("entries").EnumerateArray());
        Assert.True(Assert.Single(request.GetProperty("letters").EnumerateArray()).GetProperty("notSent").GetBoolean());
        var queue = await JsonAsync(await clerk.GetAsync("/api/v1/release-requests"));
        Assert.Equal(1, queue.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == requestId).GetProperty("lettersNotSent").GetInt32());
        var changed = await clerk.PutAsync(path, new { recipientName = "Somebody Else", expectedVersion = final.GetProperty("version").GetString() });
        Assert.Equal("release.letter.not-draft", Problem.Code(await Problem.ReadAsync(changed, HttpStatusCode.UnprocessableEntity)));

        // Sent by certified mail: the number is asked for, and the request records the clarification as the step by hand does.
        var noNumber = await clerk.PostAsync($"{path}/sent", new { sentOn = AgencyToday(), method = "CertifiedMail", expectedVersion = final.GetProperty("version").GetString() });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(noNumber, HttpStatusCode.BadRequest)));
        var certified = $"7019 {Unique()}";
        var sent = await JsonAsync(await clerk.PostAsync($"{path}/sent", new
        {
            sentOn = AgencyToday(), method = "CertifiedMail", certifiedMailNumber = certified, expectedVersion = final.GetProperty("version").GetString(),
        }));
        Assert.Equal(("Sent", "CertifiedMail", certified),
            (sent.GetProperty("status").GetString(), sent.GetProperty("sentMethod").GetString(), sent.GetProperty("certifiedMailNumber").GetString()));
        Assert.Equal("Records Tester", sent.GetProperty("sentByName").GetString());
        request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Equal("AwaitingClarification", request.GetProperty("status").GetString());
        var entry = Assert.Single(request.GetProperty("entries").EnumerateArray());
        Assert.Equal("ClarificationSent", entry.GetProperty("kind").GetString());
        Assert.Contains($"Letter {number}-L1", entry.GetProperty("note").GetString());
        Assert.NotEqual(JsonValueKind.Null, request.GetProperty("dates").GetProperty("clarificationWithdrawalOn").ValueKind);
        var discard = await clerk.PostAsync($"{path}/discard", new { reason = "Changed my mind", expectedVersion = sent.GetProperty("version").GetString() });
        Assert.Equal("release.letter.not-open", Problem.Code(await Problem.ReadAsync(discard, HttpStatusCode.UnprocessableEntity)));

        // No audit row says anything the clerk typed, or anything of the requester, but among its old and new values; and where
        // the requester is reached is not even there.
        foreach (var typed in new[] { requester, question, certified })
            Assert.Equal(0, await host.AuditRowsSayingAsync(typed));
        Assert.True(await host.AuditRowsContainingAsync("\"Field\":\"CertifiedMailNumber\",\"Old\":null,\"New\":\"7019 ") > 0);
        Assert.Equal(0, await host.AuditRowsContainingAsync("PO Box 12"));
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        var requestId = await LogAsync(clerk);
        var other = await LogAsync(clerk);
        var letters = $"/api/v1/release-requests/{requestId}/letters";
        var letterId = (await JsonAsync(await clerk.PostAsync(letters, new { kind = "NoRecords" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var path = $"{letters}/{letterId}";

        // No release permission: 403, on every route.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync(letters, new { kind = "NoRecords" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{path}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{path}/discard", new { reason = "x" })).StatusCode);

        // Another agency, another request, or no such letter: 404, as if it did not exist.
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.PostAsync(letters, new { kind = "NoRecords" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.PostAsync($"{path}/final", new { textChecked = true, expectedVersion = Guid.NewGuid(), textFingerprint = "read" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.GetAsync($"/api/v1/release-requests/{other}/letters/{letterId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.GetAsync($"{letters}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.PostAsync($"/api/v1/release-requests/{Guid.NewGuid()}/letters", new { kind = "NoRecords" })).StatusCode);

        // A kind that is none, a signer who is nobody here, a body without what it must have.
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync(letters, new { kind = "FeeEstimate" }), HttpStatusCode.BadRequest)));
        var draft = await JsonAsync(await clerk.GetAsync(path));
        var noName = await clerk.PutAsync(path, new { recipientName = " ", expectedVersion = draft.GetProperty("version").GetString() });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(noName, HttpStatusCode.BadRequest)));
        var stranger = await clerk.PutAsync(path, new
        {
            recipientName = "A Requester", signerUserId = Guid.NewGuid(), expectedVersion = draft.GetProperty("version").GetString(),
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stranger.StatusCode);
        var saved = await JsonAsync(await clerk.PutAsync(path, new { recipientName = "A Requester", expectedVersion = draft.GetProperty("version").GetString() }));
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("signerUserId").ValueKind);
        var unsigned = await clerk.PostAsync($"{path}/final", new { textChecked = true, expectedVersion = saved.GetProperty("version").GetString(), textFingerprint = saved.GetProperty("textFingerprint").GetString() });
        Assert.Equal("release.letter.incomplete", Problem.Code(await Problem.ReadAsync(unsigned, HttpStatusCode.UnprocessableEntity)));
        var notFinal = await clerk.PostAsync($"{path}/sent", new { sentOn = AgencyToday(), method = "Email", expectedVersion = saved.GetProperty("version").GetString() });
        Assert.Equal("release.letter.not-final", Problem.Code(await Problem.ReadAsync(notFinal, HttpStatusCode.UnprocessableEntity)));

        // A draft is thrown away with a reason, and then takes nothing more.
        var thrown = await JsonAsync(await clerk.PostAsync($"{path}/discard", new { reason = "Started by mistake", expectedVersion = saved.GetProperty("version").GetString() }));
        Assert.Equal(("Discarded", "Started by mistake"), (thrown.GetProperty("status").GetString(), thrown.GetProperty("discardReason").GetString()));
        var again = await clerk.PostAsync($"{path}/discard", new { reason = "Again", expectedVersion = thrown.GetProperty("version").GetString() });
        Assert.Equal("release.letter.not-open", Problem.Code(await Problem.ReadAsync(again, HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task The_wording_is_an_administrators_and_stays_reachable_while_the_module_is_off()
    {
        var agency = Guid.NewGuid();
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var requestId = await LogAsync(clerk);
        var letterId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "NoRecords" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var path = $"/api/v1/release-requests/{requestId}/letters/{letterId}";

        // A clerk writes letters, and does not set the agency's wording.
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync("/api/v1/release/letter-wording")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PutAsync("/api/v1/release/letter-wording/NoRecords", new { opening = "Hello.", fingerprint = "read" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsync("/api/v1/release/letter-wording/NoRecords/review", new { reviewed = true })).StatusCode);

        var wordings = await JsonAsync(await admin.GetAsync("/api/v1/release/letter-wording"));
        var supplied = wordings.EnumerateArray().Single(w => w.GetProperty("kind").GetString() == "NoRecords");
        Assert.Equal((JsonValueKind.Null, false), (supplied.GetProperty("opening").ValueKind, supplied.GetProperty("reviewed").GetBoolean()));
        Assert.Contains(supplied.GetProperty("requiredStatements").EnumerateArray(), s => s.GetString()!.Contains("552.221(f)", StringComparison.Ordinal));

        var opening = $"Thank you for writing to us {Unique()}.";
        var set = await JsonAsync(await admin.PutAsync("/api/v1/release/letter-wording/NoRecords", new { opening, fingerprint = supplied.GetProperty("fingerprint").GetString() }));
        Assert.Equal(opening, set.EnumerateArray().Single(w => w.GetProperty("kind").GetString() == "NoRecords").GetProperty("opening").GetString());
        // A review names the wording that was read: none is a 400, and one changed since is a 409.
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync("/api/v1/release/letter-wording/NoRecords/review", new { reviewed = true }), HttpStatusCode.BadRequest)));
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await admin.PostAsync("/api/v1/release/letter-wording/NoRecords/review",
            new { reviewed = true, fingerprint = supplied.GetProperty("fingerprint").GetString() }), HttpStatusCode.Conflict)));
        var read = set.EnumerateArray().Single(w => w.GetProperty("kind").GetString() == "NoRecords").GetProperty("fingerprint").GetString();
        var marked = await JsonAsync(await admin.PostAsync("/api/v1/release/letter-wording/NoRecords/review", new { reviewed = true, fingerprint = read }));
        var reviewed = marked.EnumerateArray().Single(w => w.GetProperty("kind").GetString() == "NoRecords");
        Assert.Equal((true, "Admin Tester"), (reviewed.GetProperty("reviewed").GetBoolean(), reviewed.GetProperty("reviewedBy").GetString()));
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync("/api/v1/release/letter-wording/NoRecords/review", new { }), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync("/api/v1/release/letter-wording/FeeEstimate", new { opening, fingerprint = "read" }), HttpStatusCode.BadRequest)));

        // The draft prints the agency's opening, and says the wording is reviewed.
        var draft = await JsonAsync(await clerk.GetAsync(path));
        Assert.True(draft.GetProperty("wordingReviewed").GetBoolean());
        Assert.Equal(opening, draft.GetProperty("preview").GetProperty("paragraphs")[0].GetProperty("text").GetString());
        var rows = await host.AuditRowsForAsync(adminAccount.UserId);
        // Each change is a row of the agency's configuration, saying which letter and what, never the text.
        Assert.Single(rows, r => r.RecordType == "Configuration" && r.Message == "Letters to requesters, nothing found: wording changed; the attorney's review no longer stands.");
        Assert.Single(rows, r => r.RecordType == "Configuration" && r.Message == "Letters to requesters, nothing found: wording marked as reviewed by the agency's attorney.");
        Assert.Equal(AuditOutcomes.Rejected, Assert.Single(rows, r => r.RequestName == "SetReleaseLetterWordingCommand").Outcome);
        Assert.Equal(0, await host.AuditRowsContainingAsync(opening));

        // Module off: the letters are refused as the rest of the module is; the wording is configuration and stays.
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Release}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        foreach (var get in new[] { path, $"{path}/file" })
            Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(await clerk.GetAsync(get), HttpStatusCode.Forbidden)));
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "NoRecords" }), HttpStatusCode.Forbidden)));
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"{path}/discard", new { reason = "x" }), HttpStatusCode.Forbidden)));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/release/letter-wording")).StatusCode);
    }

    [Fact]
    public async Task An_agency_outside_Texas_is_offered_no_Texas_letter()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, "OK");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var requestId = await LogAsync(clerk);

        var request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Equal(["Clarification", "MoreTime", "InUseOrStorage", "NoRecords"],
            request.GetProperty("letterKinds").EnumerateArray().Select(k => k.GetProperty("kind").GetString()));
        Assert.All(request.GetProperty("letterKinds").EnumerateArray(), k => Assert.Equal(JsonValueKind.Null, k.GetProperty("citation").ValueKind));
        var texan = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "RulingNotice" });
        Assert.Equal("release.letter.kind", Problem.Code(await Problem.ReadAsync(texan, HttpStatusCode.UnprocessableEntity)));

        var letterId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "NoRecords" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var text = await (await clerk.GetAsync($"/api/v1/release-requests/{requestId}/letters/{letterId}")).Content.ReadAsStringAsync();
        foreach (var words in new[] { "Texas", "Government Code", "Gov't Code", "Attorney General", "Public Information" })
            Assert.DoesNotContain(words, text, StringComparison.OrdinalIgnoreCase);
        var wording = await (await admin.GetAsync("/api/v1/release/letter-wording")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("RulingNotice", wording, StringComparison.Ordinal);
        Assert.DoesNotContain("Government Code", wording, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_routes_are_in_the_openapi_document()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var paths = (await JsonAsync(await clerk.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var (path, methods) in new (string, string[])[]
        {
            ("/api/v1/release-requests/{id}/letters", ["post"]),
            ("/api/v1/release-requests/{id}/letters/{letterId}", ["get", "put"]),
            ("/api/v1/release-requests/{id}/letters/{letterId}/final", ["post"]),
            ("/api/v1/release-requests/{id}/letters/{letterId}/sent", ["post"]),
            ("/api/v1/release-requests/{id}/letters/{letterId}/discard", ["post"]),
            ("/api/v1/release-requests/{id}/letters/{letterId}/file", ["get"]),
            ("/api/v1/release/letter-wording", ["get"]),
            ("/api/v1/release/letter-wording/{kind}", ["put"]),
            ("/api/v1/release/letter-wording/{kind}/review", ["post"]),
        })
        {
            Assert.True(paths.TryGetProperty(path, out var item), path);
            foreach (var method in methods)
                Assert.True(item.TryGetProperty(method, out _), $"{method} {path}");
        }
        var file = paths.GetProperty("/api/v1/release-requests/{id}/letters/{letterId}/file").GetProperty("get").GetProperty("responses").GetProperty("200");
        Assert.True(file.GetProperty("content").TryGetProperty("application/pdf", out _));
    }

    // ---------------------------------------------------------------------------------------------

    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task An_account_with_an_email_for_a_name_neither_is_offered_as_a_signer_nor_signs()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var old = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var requestId = await LogAsync(clerk);
        var letterId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "Clarification" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var path = $"/api/v1/release-requests/{requestId}/letters/{letterId}";

        // Chosen while it had a name, then found to have an email for one: the draft asks for a signer again and prints none.
        var draft = await JsonAsync(await clerk.GetAsync(path));
        await JsonAsync(await clerk.PutAsync(path, new
        {
            recipientName = "A Requester", address = "PO Box 12", body = "Which report?", signerUserId = old.UserId,
            expectedVersion = draft.GetProperty("version").GetString(),
        }));
        await host.NameUserAsync(old.UserId, old.Email, string.Empty);
        var read = await JsonAsync(await clerk.GetAsync(path));
        var signers = read.GetProperty("signers").EnumerateArray().Select(s => s.GetProperty("userId").GetGuid()).ToList();
        Assert.Contains(clerkAccount.UserId, signers);
        Assert.DoesNotContain(old.UserId, signers);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("preview").GetProperty("signerName").ValueKind);
        Assert.Equal(["signer"], read.GetProperty("missing").EnumerateArray().Select(m => m.GetProperty("code").GetString()));
        Assert.DoesNotContain(old.Email, read.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // And their own new letter starts with no signer.
        using var own = await host.SignedInAsync(old);
        var mine = (await JsonAsync(await own.PostAsync($"/api/v1/release-requests/{requestId}/letters", new { kind = "Clarification" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null,
            (await JsonAsync(await own.GetAsync($"/api/v1/release-requests/{requestId}/letters/{mine}"))).GetProperty("signerUserId").ValueKind);
    }

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static async Task<Guid> LogAsync(ApiClient client, string? requester = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/release-requests", new
        {
            requesterName = requester ?? $"Requester {Unique()}", requesterKind = "Public", receivedVia = "Email", description = "The report",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
}
