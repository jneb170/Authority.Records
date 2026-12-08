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
/// Records release over HTTP (roadmap 1.19 PR 4) against the real host: a request logged, read, corrected and worked; a
/// victim's pseudonym and its duties; a basic information copy prepared by one clerk and issued by another, its stored PDF
/// downloaded byte for byte with the pseudonym and none of the true name or the requester's details; and the refusals
/// (401, 403 by role and for a switched-off module, 400 without the antiforgery token or a valid body, 404 outside the
/// caller's agency, 409 concurrency, 422 with the domain's code, the juvenile refusal among them). The audit rows checked
/// are the log's, the queue's, the workbench's, the issue's and the file's (succeeded, not found and refused, each naming
/// the copy), and no row anywhere carries the requester's details.
/// </summary>
public sealed class ReleaseApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_request_is_logged_a_copy_prepared_by_one_clerk_issued_by_another_and_downloaded_as_issued()
    {
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var issuerAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        using var issuer = await host.SignedInAsync(issuerAccount);
        using var supervisor = await host.SignedInAsync(supervisorAccount);

        var incident = await CreateCompleteIncidentAsync(clerk);
        var victimLast = $"Truename{Unique()}";
        var involvement = await PersonOnIncidentAsync(clerk, incident, victimRole, victimLast, "1980-06-01");

        // Logged: 201 with the number and the dates the law sets, and the request's own address.
        var requester = $"Quentin Requesterly {Unique()}";
        var contact = $"quentin.{Unique()}@example.test";
        var asked = $"Every report about the Marigold burglary {Unique()}";
        var logResponse = await clerk.PostAsync("/api/v1/release-requests", new
        {
            requesterName = requester, requesterContact = contact, requesterKind = "Media", receivedVia = "Email",
            description = asked, receivedAt = DateTimeOffset.UtcNow.AddMinutes(-5), incidentIds = new[] { incident },
        });
        var logged = await JsonAsync(logResponse, HttpStatusCode.Created);
        var requestId = logged.GetProperty("id").GetGuid();
        Assert.StartsWith("R-", logged.GetProperty("number").GetString());
        Assert.NotEqual(JsonValueKind.Null, logged.GetProperty("dueOn").ValueKind);
        Assert.Equal($"/api/v1/release-requests/{requestId}", logResponse.Headers.Location?.OriginalString);

        // The queue names it without the requester; the request itself carries them, its statute and its incident.
        var queueResponse = await clerk.GetAsync("/api/v1/release-requests");
        var queueText = await queueResponse.Content.ReadAsStringAsync();
        var queue = await JsonAsync(queueResponse);
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == requestId);
        Assert.DoesNotContain(requester, queueText, StringComparison.Ordinal);
        var request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Equal(requester, request.GetProperty("requesterName").GetString());
        Assert.Equal("Open", request.GetProperty("status").GetString());
        Assert.Contains("552.301", request.GetProperty("dates").GetProperty("statutoryCitation").GetString());
        Assert.Equal([incident], request.GetProperty("incidentIds").EnumerateArray().Select(i => i.GetGuid()));

        // A correction replaces every field and answers the request read back with its new version.
        var corrected = await JsonAsync(await clerk.PutAsync($"/api/v1/release-requests/{requestId}", new
        {
            requesterName = requester, requesterContact = contact, requesterKind = "Attorney", receivedVia = "Email",
            description = asked, receivedAt = request.GetProperty("receivedAtUtc").GetDateTime(), incidentIds = new[] { incident },
            expectedVersion = request.GetProperty("version").GetString(),
        }));
        Assert.Equal("Attorney", corrected.GetProperty("requesterKind").GetString());
        Assert.NotEqual(request.GetProperty("version").GetString(), corrected.GetProperty("version").GetString());

        // The victim chose a pseudonym: recorded on the person, listed on the incident with the duties its basis brings.
        var pseudonymId = (await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = AgencyToday() }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var pseudonym = Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{incident}/pseudonyms"))).EnumerateArray());
        Assert.Equal((pseudonymId, involvement, "A.B."),
            (pseudonym.GetProperty("id").GetGuid(), pseudonym.GetProperty("involvementId").GetGuid(), pseudonym.GetProperty("pseudonym").GetString()));
        Assert.Contains("ProsecutorNotified", pseudonym.GetProperty("outstandingDuties").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/pseudonyms/{pseudonymId}/duties", new
        {
            duty = "ProsecutorNotified", onDate = AgencyToday(), expectedVersion = pseudonym.GetProperty("version").GetString(),
        })).StatusCode);
        var noDate = await clerk.PostAsync($"/api/v1/pseudonyms/{pseudonymId}/duties", new { duty = "FormCopySent" });
        Assert.Contains("OnDate", (await Problem.ReadAsync(noDate, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        pseudonym = Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{incident}/pseudonyms"))).EnumerateArray());
        Assert.DoesNotContain("ProsecutorNotified", pseudonym.GetProperty("outstandingDuties").EnumerateArray().Select(d => d.GetString()));

        var noForm = await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym", new { pseudonym = "X.Y.", basis = "SexOffense" });
        Assert.Contains("FormReceivedOn", (await Problem.ReadAsync(noForm, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));

        // A basic information copy: 201 with its id and address; the workbench shows the pseudonym, never the true name.
        var copyResponse = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "BasicInformation" });
        var copyId = (await JsonAsync(copyResponse, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/release-copies/{copyId}", copyResponse.Headers.Location?.OriginalString);
        var workbenchResponse = await clerk.GetAsync($"/api/v1/release-copies/{copyId}");
        Assert.DoesNotContain(victimLast, await workbenchResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var workbench = await JsonAsync(workbenchResponse);
        Assert.Equal(("Draft", "BasicInformation", incident),
            (workbench.GetProperty("status").GetString(), workbench.GetProperty("kind").GetString(), workbench.GetProperty("incidentId").GetGuid()));
        var name = Element(workbench, $"person.{involvement}.name");
        Assert.Equal(("Pseudonym", "A.B."), (name.GetProperty("protection").GetString(), name.GetProperty("value").GetString()));
        Assert.Equal("Withheld", Element(workbench, $"person.{involvement}.details").GetProperty("protection").GetString());
        Assert.DoesNotContain(workbench.GetProperty("reasons").EnumerateArray(), r => r.GetProperty("code").GetString() == "TX-PROTECTED");
        Assert.True(workbench.GetProperty("undecided").GetInt32() > 0);

        // Issue before every element is decided is refused, and so is a protected element included.
        var undecided = await issuer.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = workbench.GetProperty("version").GetString() });
        Assert.Equal("release.undecided", Problem.Code(await Problem.ReadAsync(undecided, HttpStatusCode.UnprocessableEntity)));
        var included = await clerk.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new
        {
            decisions = new[] { new { key = $"person.{involvement}.details", decision = "Included", reviewed = false } },
            expectedVersion = workbench.GetProperty("version").GetString(),
        });
        Assert.Equal("release.protected", Problem.Code(await Problem.ReadAsync(included, HttpStatusCode.UnprocessableEntity)));

        // The clerk decides the rest, withholding the description under an exception that needs an Attorney General
        // decision; the answer is the workbench read back, with nothing left undecided.
        var decided = await DecideEverythingAsync(clerk, copyId, workbench, new Dictionary<string, object>
        {
            ["incident.description"] = new { key = "incident.description", decision = "Withheld", reasonCode = "TX-552.108(a)(1)", reviewed = false },
        });
        Assert.Equal(0, decided.GetProperty("undecided").GetInt32());
        var version = decided.GetProperty("version").GetString();

        // Release separation: the preparer may not issue it, nor a Supervisor (release.issue is the records unit's), and an
        // issue against an older version is a 409.
        var separation = await clerk.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = version });
        Assert.Equal("release.separation", Problem.Code(await Problem.ReadAsync(separation, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = version }), HttpStatusCode.Forbidden)));
        var stale = await issuer.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));

        var issued = await JsonAsync(await issuer.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = version }));
        Assert.StartsWith("P-", issued.GetProperty("outputNumber").GetString());
        Assert.True(issued.GetProperty("withheld").GetInt32() > 0);
        var issueRow = Assert.Single(await host.AuditRowsForAsync(issuerAccount.UserId),
            r => r.RequestName == "IssueReleaseCopyCommand" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal((AuditKind.Print.ToString(), "ReleaseCopy", copyId), (issueRow.Category, issueRow.RecordType, issueRow.AggregateId));
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, "IncidentRelease"));

        // The stored file, byte for byte as issued, to anyone who may read it: an attachment, never cached.
        var file = await issuer.GetAsync($"/api/v1/release-copies/{copyId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{logged.GetProperty("number").GetString()}-1.pdf", file.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(file.Headers.CacheControl?.NoStore);
        var bytes = await file.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(issued.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)), ignoreCase: true);
        Assert.Equal(bytes, await (await clerk.GetAsync($"/api/v1/release-copies/{copyId}/file")).Content.ReadAsByteArrayAsync());

        // What left: the pseudonym, and none of the true name or the requester's details (D3, D13, D18).
        using (var pdf = PdfDocument.Open(bytes))
        {
            var text = string.Join("\n", pdf.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
            var metadata = string.Join("\n", pdf.Information.Title, pdf.Information.Subject, pdf.Information.Author, pdf.Information.Keywords);
            Assert.Contains("A.B.", text, StringComparison.Ordinal);
            foreach (var secret in new[] { victimLast, requester, contact, asked })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(secret, metadata, StringComparison.OrdinalIgnoreCase);
            }
        }
        var download = Assert.Single(await host.AuditRowsForAsync(clerkAccount.UserId), r => r.RequestName == "GetReleaseCopyFileQuery");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Export.ToString()), (download.Outcome, download.Category));
        Assert.Equal([("Incident", incident), ("ReleaseCopy", copyId)], (await NamedAsync(download)).Order());

        // An issued copy is not discarded; the request shows it issued, and closes released in part (it withheld something).
        var discard = await clerk.PostAsync($"/api/v1/release-copies/{copyId}/discard", new { reason = "Wrong report" });
        Assert.Equal("release.copy.not-draft", Problem.Code(await Problem.ReadAsync(discard, HttpStatusCode.UnprocessableEntity)));
        request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        var copy = Assert.Single(request.GetProperty("copies").EnumerateArray());
        Assert.Equal((copyId, "Issued"), (copy.GetProperty("id").GetGuid(), copy.GetProperty("status").GetString()));
        Assert.Contains(request.GetProperty("entries").EnumerateArray(), e => e.GetProperty("kind").GetString() == "CopyIssued");
        var inFull = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/close", new { disposition = "ReleasedInFull", summary = "Sent" });
        Assert.Equal("release.disposition.withheld", Problem.Code(await Problem.ReadAsync(inFull, HttpStatusCode.UnprocessableEntity)));

        // D8: withholding under 552.108 needs an Attorney General decision, so the request says so and closes only once
        // one is requested.
        Assert.Contains("Attorney General", request.GetProperty("rulingNeeded").GetString());
        var noRuling = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/close", new { disposition = "ReleasedInPart", summary = "Sent" });
        Assert.Equal("release.ruling.needed", Problem.Code(await Problem.ReadAsync(noRuling, HttpStatusCode.UnprocessableEntity)));
        var ruling = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/steps", new
        {
            kind = "RulingRequested", onDate = AgencyToday(), expectedVersion = request.GetProperty("version").GetString(),
        }));
        Assert.Equal(("RulingRequested", JsonValueKind.Null), (ruling.GetProperty("status").GetString(), ruling.GetProperty("rulingNeeded").ValueKind));
        var closed = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/close", new
        {
            disposition = "ReleasedInPart", summary = $"Basic information sent {Unique()}", expectedVersion = ruling.GetProperty("version").GetString(),
        }));
        Assert.Equal(("Closed", "ReleasedInPart"), (closed.GetProperty("status").GetString(), closed.GetProperty("disposition").GetString()));
        var whileClosed = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "Report" });
        Assert.Equal("release.closed", Problem.Code(await Problem.ReadAsync(whileClosed, HttpStatusCode.UnprocessableEntity)));
        var reopened = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/reopen", new { reason = "The requester asked again" }));
        Assert.Equal("RulingRequested", reopened.GetProperty("status").GetString());

        // A second copy starts from the issued one's decisions (D11).
        var again = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "BasicInformation", fromCopyId = copyId }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var second = await JsonAsync(await clerk.GetAsync($"/api/v1/release-copies/{again}"));
        Assert.Equal(2, second.GetProperty("sequence").GetInt32());
        Assert.Equal("Included", Element(second, $"person.{involvement}.name").GetProperty("decision").GetString());
        var description = Element(second, "incident.description");
        Assert.Equal(("Withheld", "TX-552.108(a)(1)"), (description.GetProperty("decision").GetString(), description.GetProperty("reasonCode").GetString()));

        // The audit trail: the log a Change row of the request, the queue a List, the workbench a View naming the incident; and nowhere the
        // requester's name, contact or what they asked for.
        var rows = await host.AuditRowsForAsync(clerkAccount.UserId);
        var logRow = Assert.Single(rows, r => r.RecordType == "ReleaseRequest" && r.Message.Contains(" logged,", StringComparison.Ordinal));
        Assert.Equal((AuditKind.Change.ToString(), requestId), (logRow.Category, logRow.AggregateId));
        Assert.Equal(AuditKind.List.ToString(), Assert.Single(rows, r => r.RequestName == "GetReleaseRequestsQuery").Category);
        var view = rows.First(r => r.RequestName == "GetReleaseCopyQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(await NamedAsync(view), s => s == ("Incident", incident));
        foreach (var secret in new[] { requester, contact, asked })
            Assert.Equal(0, await host.AuditRowsContainingAsync(secret));
    }

    [Fact]
    public async Task Steps_assignment_and_the_calendar_answer_the_request_read_back()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var colleague = await host.CreateUserAsync(RoleNames.Records, agency);
        var outsider = await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid());
        using var clerk = await host.SignedInAsync(clerkAccount);
        var requestId = await LogAsync(clerk);

        // A clarification sent by certified mail, stating that the request lapses without an answer (Texas: 552.222).
        var waiting = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/steps", new
        {
            kind = "ClarificationSent", onDate = AgencyToday(), method = "CertifiedMail", consequenceStated = true,
        }));
        Assert.Equal("AwaitingClarification", waiting.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, waiting.GetProperty("dates").GetProperty("clarificationWithdrawalOn").ValueKind);
        var unknownStep = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/steps", new { kind = "Shredded", onDate = AgencyToday() });
        Assert.Contains("Kind", (await Problem.ReadAsync(unknownStep, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));

        // Assigned to a colleague, then cleared; a user of another agency is a 422, and userId must be sent.
        var assigned = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { userId = colleague.UserId }));
        Assert.Equal(colleague.UserId, assigned.GetProperty("assignedToUserId").GetGuid());
        var mine = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests?assignedTo={colleague.UserId}&status=AwaitingClarification"));
        Assert.Equal([requestId], mine.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        var cleared = await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { userId = (Guid?)null }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("assignedToUserId").ValueKind);
        await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { userId = outsider.UserId }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { expectedVersion = cleared.GetProperty("version").GetString() }),
            HttpStatusCode.BadRequest)));

        // The queue: statuses repeat, a due window filters, and pages are bounded.
        var other = await LogAsync(clerk);
        var both = await JsonAsync(await clerk.GetAsync("/api/v1/release-requests?status=Open&status=AwaitingClarification"));
        Assert.Equal(new[] { other, requestId }.Order(), both.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Order());
        Assert.Equal([other], (await JsonAsync(await clerk.GetAsync("/api/v1/release-requests?status=Open")))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Empty((await JsonAsync(await clerk.GetAsync("/api/v1/release-requests?due=Overdue"))).GetProperty("items").EnumerateArray());
        var paged = await JsonAsync(await clerk.GetAsync("/api/v1/release-requests?pageSize=1&page=2"));
        Assert.Equal((1, 2, 2), (paged.GetProperty("items").GetArrayLength(), paged.GetProperty("totalCount").GetInt32(), paged.GetProperty("pageNumber").GetInt32()));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await clerk.GetAsync("/api/v1/release-requests?pageSize=100000"), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await clerk.GetAsync("/api/v1/release-requests?due=Soonish"), HttpStatusCode.BadRequest)));

        // Texas's calendar (the agency's state by default): Thanksgiving and the day after are not business days.
        var calendar = await JsonAsync(await clerk.GetAsync("/api/v1/release/calendar?from=2026-11-23&to=2026-11-30"));
        Assert.Equal(["2026-11-26", "2026-11-27"], calendar.EnumerateArray().Select(d => d.GetProperty("date").GetString()));
        Assert.All(calendar.EnumerateArray(), d => Assert.Contains("662.003", d.GetProperty("reason").GetString()));
        Assert.Contains("To", (await Problem.ReadAsync(await clerk.GetAsync("/api/v1/release/calendar?from=2026-11-23"), HttpStatusCode.BadRequest))
            .GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await clerk.GetAsync("/api/v1/release/calendar?from=2026-01-01&to=2027-12-31"), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task An_agency_outside_Texas_sees_no_Texas_statute_holiday_or_reason_code()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, "OK");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var requestId = await LogAsync(clerk, incident);

        var requestText = await (await clerk.GetAsync($"/api/v1/release-requests/{requestId}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("552.", requestText, StringComparison.Ordinal);
        // The request names its incident with its numbers, for the request page (1.19 PR 5).
        var named = Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"))).GetProperty("incidents").EnumerateArray());
        Assert.Equal(incident, named.GetProperty("id").GetGuid());
        Assert.True(named.GetProperty("recordNumber").GetInt64() > 0);
        Assert.Empty((await JsonAsync(await clerk.GetAsync("/api/v1/release/calendar?from=2026-11-23&to=2026-11-30"))).EnumerateArray());

        var copyId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "Report" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var workbench = await JsonAsync(await clerk.GetAsync($"/api/v1/release-copies/{copyId}"));
        var codes = workbench.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("code").GetString()!).ToList();
        Assert.NotEmpty(codes);
        Assert.DoesNotContain(codes, c => c.StartsWith("TX-", StringComparison.Ordinal));
        Assert.DoesNotContain(workbench.GetProperty("reasons").EnumerateArray(), r => r.GetProperty("printedCitation").GetString()!.Contains("Gov't Code"));
        // What the screens read for the preview and the pseudonym form: no ruling step, the neutral protected line and code,
        // and the state's own law as the only basis (1.19 PR 5).
        Assert.False(workbench.GetProperty("hasRulingStep").GetBoolean());
        Assert.Equal(("PROTECTED", "Information confidential by law was withheld."),
            (workbench.GetProperty("protectedReasonCode").GetString(), workbench.GetProperty("protectedLine").GetString()));
        Assert.Equal(["StateLaw"], workbench.GetProperty("pseudonymBases").EnumerateArray().Select(b => b.GetProperty("code").GetString()));

        // A pseudonym rests on the agency's own state law, with its citation.
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        var involvement = await PersonOnIncidentAsync(clerk, incident, victimRole, $"Okvictim{Unique()}", "1985-01-01");
        var texasBasis = await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "C.D.", basis = "FamilyViolence", formReceivedOn = AgencyToday() });
        Assert.Equal("pseudonym.basis", Problem.Code(await Problem.ReadAsync(texasBasis, HttpStatusCode.UnprocessableEntity)));
        await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "C.D.", basis = "StateLaw", basisCitation = "Okla. Stat. tit. 22 § 40.2", formReceivedOn = AgencyToday() }), HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_report_concerning_a_juvenile_offender_cannot_be_prepared()
    {
        var agency = Guid.NewGuid();
        var suspectRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var juvenile = await PersonOnIncidentAsync(clerk, incident, suspectRole, $"Younger{Unique()}",
            DateTime.UtcNow.Date.AddYears(-15).ToString("yyyy-MM-dd"));
        var requestId = await LogAsync(clerk, incident);

        foreach (var kind in new[] { "BasicInformation", "Report" })
        {
            var refused = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind });
            Assert.Equal("release.juvenile", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)));
        }

        // A suspect takes no pseudonym.
        var suspect = await clerk.PostAsync($"/api/v1/involvements/{juvenile}/pseudonym",
            new { pseudonym = "E.F.", basis = "SexOffense", formReceivedOn = AgencyToday() });
        await Problem.ReadAsync(suspect, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = Guid.NewGuid();
        var otherAgency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        using var officer = await host.SignedInAsync(officerAccount);
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, otherAgency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var involvement = await PersonOnIncidentAsync(clerk, incident, victimRole, $"Refusee{Unique()}", "1975-03-03");
        var requester = $"Rhoda Refused {Unique()}";
        var requestId = await LogAsync(clerk, incident, requester);
        var request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        var copyId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "Report" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/release-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/release-copies/{copyId}/file")).StatusCode);

        // By role: an officer holds no release permission; Command reads only; a Supervisor logs and works requests but
        // neither prepares nor issues; the agency administrator holds neither restricted-access duty.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/release-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"/api/v1/release-requests/{requestId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await command.GetAsync($"/api/v1/release-requests/{requestId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await command.PostAsync("/api/v1/release-requests", NewRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await supervisor.PostAsync("/api/v1/release-requests", NewRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await supervisor.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "Report" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await admin.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "Report" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new { decisions = Array.Empty<object>() })).StatusCode);
        // Recording a pseudonym is not a release duty: an officer may not, an investigator's or a supervisor's role may.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "G.H.", basis = "SexOffense", formReceivedOn = AgencyToday() })).StatusCode);

        // Antiforgery and validation, before anything is recorded.
        var withoutToken = await clerk.SendAsync(HttpMethod.Post, "/api/v1/release-requests", NewRequest(), withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));
        var invalid = await Problem.ReadAsync(await clerk.PostAsync("/api/v1/release-requests", new
        {
            requesterName = "", requesterKind = "Journalist", receivedVia = "Email", description = new string('x', 4001),
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        Assert.Equal(["Description", "RequesterKind", "RequesterName"], invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order());
        var overflowing = await clerk.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new
        {
            decisions = new[]
            {
                new
                {
                    key = "incident.description", decision = "Included", reviewed = true,
                    spans = new[] { new { start = int.MaxValue, length = int.MaxValue, reasonCode = "Privacy" } },
                },
            },
        });
        Assert.Equal("release.spans", Problem.Code(await Problem.ReadAsync(overflowing, HttpStatusCode.UnprocessableEntity)));
        var noDecisions = await clerk.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new { });
        Assert.Contains("Decisions", (await Problem.ReadAsync(noDecisions, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        var noVersion = await clerk.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { });
        Assert.Contains("ExpectedVersion", (await Problem.ReadAsync(noVersion, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        var noReceipt = await clerk.PutAsync($"/api/v1/release-requests/{requestId}", new { requesterName = "X", requesterKind = "Public", receivedVia = "Email", description = "X" });
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(noReceipt, HttpStatusCode.BadRequest)));

        // Another agency's request, copy, incident and pseudonym do not exist for the caller, and nothing of them is said.
        foreach (var path in new[]
        {
            $"/api/v1/release-requests/{requestId}", $"/api/v1/release-copies/{copyId}", $"/api/v1/release-copies/{copyId}/file",
            $"/api/v1/incidents/{incident}/pseudonyms", $"/api/v1/release-requests/{Guid.NewGuid()}", $"/api/v1/release-copies/{Guid.NewGuid()}",
        })
        {
            var notFound = await outsider.GetAsync(path);
            var text = await notFound.Content.ReadAsStringAsync();
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(notFound, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(requester, text, StringComparison.Ordinal);
            Assert.DoesNotContain(request.GetProperty("number").GetString()!, text, StringComparison.Ordinal);
        }
        await Problem.ReadAsync(await outsider.PostAsync($"/api/v1/release-requests/{requestId}/close", new { disposition = "Withdrawn", summary = "x" }),
            HttpStatusCode.NotFound);
        await Problem.ReadAsync(await outsider.PostAsync($"/api/v1/release-copies/{copyId}/discard", new { reason = "x" }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await outsider.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "G.H.", basis = "SexOffense", formReceivedOn = AgencyToday() }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/pseudonyms/{Guid.NewGuid()}/withdraw", new { reason = "x" }), HttpStatusCode.NotFound);
        // A copy not issued has no file: a 404, audited as not found and naming the copy asked for, as a refused download is.
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.GetAsync($"/api/v1/release-copies/{copyId}/file")).StatusCode);
        var notIssued = Assert.Single(await host.AuditRowsForAsync(clerkAccount.UserId), r => r.RequestName == "GetReleaseCopyFileQuery");
        Assert.Equal((AuditOutcomes.NotFound, "ReleaseCopy", copyId), (notIssued.Outcome, notIssued.RecordType, notIssued.AggregateId));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"/api/v1/release-copies/{copyId}/file")).StatusCode);
        var refusedDownload = Assert.Single(await host.AuditRowsForAsync(officerAccount.UserId), r => r.RequestName == "GetReleaseCopyFileQuery");
        Assert.Equal((AuditOutcomes.Denied, "ReleaseCopy", copyId), (refusedDownload.Outcome, refusedDownload.RecordType, refusedDownload.AggregateId));

        // An incident the body names that the caller cannot see is a 422: the route's record is there (or, for a log, none).
        var foreignIncident = await CreateIncidentAsync(outsider);
        var foreignLog = await Problem.ReadAsync(await clerk.PostAsync("/api/v1/release-requests", NewRequest(foreignIncident)), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain("the route names", foreignLog.GetProperty("detail").GetString(), StringComparison.Ordinal);
        await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = foreignIncident, kind = "Report" }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "Report", fromCopyId = Guid.NewGuid() }), HttpStatusCode.UnprocessableEntity);

        // A change over a newer version is a 409.
        var stalePut = await clerk.PutAsync($"/api/v1/release-requests/{requestId}", new
        {
            requesterName = requester, requesterKind = "Public", receivedVia = "Email", description = "The report",
            receivedAt = request.GetProperty("receivedAtUtc").GetDateTime(), incidentIds = new[] { incident }, expectedVersion = Guid.NewGuid(),
        });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stalePut, HttpStatusCode.Conflict)));
        var staleDecisions = await clerk.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new
        {
            decisions = new[] { new { key = "incident.number", decision = "Included", reviewed = false } }, expectedVersion = Guid.NewGuid(),
        });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(staleDecisions, HttpStatusCode.Conflict)));
        var stale = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/reopen", new { reason = "x", expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
        var staleCopy = await clerk.PostAsync($"/api/v1/release-copies/{copyId}/discard", new { reason = "x", expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(staleCopy, HttpStatusCode.Conflict)));

        // A draft copy is discarded with its reason, and answers the copy read back.
        var discarded = await JsonAsync(await clerk.PostAsync($"/api/v1/release-copies/{copyId}/discard", new { reason = "Started in error" }));
        Assert.Equal("Discarded", discarded.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_request_does_not_tell_a_clerk_that_it_names_an_incident_hidden_from_them()
    {
        var agency = Guid.NewGuid();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var hidden = await CreateCompleteIncidentAsync(supervisor);
        var requestId = await LogAsync(clerk, hidden);
        // Sensitive, and the clerk (who holds no restricted.sensitive) took no part in it.
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        var request = await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Empty(request.GetProperty("incidentIds").EnumerateArray());

        var named = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = hidden, kind = "Report" }), HttpStatusCode.UnprocessableEntity);
        var unknown = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = Guid.NewGuid(), kind = "Report" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(unknown.GetProperty("detail").GetString(), named.GetProperty("detail").GetString());
        Assert.Equal(Problem.Code(unknown), Problem.Code(named));
    }

    [Fact]
    public async Task A_switched_off_module_refuses_its_routes_but_pseudonyms_stay()
    {
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var involvement = await PersonOnIncidentAsync(clerk, incident, victimRole, $"Offmodule{Unique()}", "1970-01-01");
        var requestId = await LogAsync(clerk, incident);
        var copyId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "Report" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Release}", new { enabled = false, expectedVersion = 0 })).StatusCode);

        var refused = await Problem.ReadAsync(await clerk.GetAsync("/api/v1/release-requests"), HttpStatusCode.Forbidden);
        Assert.Equal(("module-switched-off", "release"), (Problem.Code(refused), refused.GetProperty("module").GetString()));
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync("/api/v1/release-requests", NewRequest()), HttpStatusCode.Forbidden)));
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(
            await clerk.GetAsync("/api/v1/release/calendar?from=2026-11-23&to=2026-11-30"), HttpStatusCode.Forbidden)));
        foreach (var path in new[] { $"/api/v1/release-requests/{requestId}", $"/api/v1/release-copies/{copyId}", $"/api/v1/release-copies/{copyId}/file" })
            Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(await clerk.GetAsync(path), HttpStatusCode.Forbidden)));
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/release-copies/{copyId}/discard", new { reason = "x" }), HttpStatusCode.Forbidden)));

        // A pseudonym protects the victim whether or not the agency uses records release (D23).
        var pseudonymId = (await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "J.K.", basis = "Trafficking", formReceivedOn = AgencyToday() }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var listed = Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{incident}/pseudonyms"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/pseudonyms/{pseudonymId}/withdraw",
            new { reason = "Recorded on the wrong person", expectedVersion = listed.GetProperty("version").GetString() })).StatusCode);
        Assert.Empty((await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{incident}/pseudonyms"))).EnumerateArray());
    }

    [Fact]
    public async Task A_reader_who_cannot_read_incidents_sees_no_incident_or_copy_of_a_request()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Command,
            RolePermissions.For(RoleNames.Command).Where(p => p != Permissions.IncidentRead).ToList());
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var requestId = await LogAsync(clerk, incident);
        var copyId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "BasicInformation" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // Never shown as none: the incidents and copies are withheld (null), not an empty list.
        var request = await JsonAsync(await reader.GetAsync($"/api/v1/release-requests/{requestId}"));
        Assert.Equal(JsonValueKind.Null, request.GetProperty("incidentIds").ValueKind);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("copies").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/v1/release-copies/{copyId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/v1/incidents/{incident}/pseudonyms")).StatusCode);
    }

    [Fact]
    public async Task A_role_without_release_read_holds_no_release_write_and_logs_nothing()
    {
        // D34 (roadmap 1.3 PR 6): release.write is held only with release.read.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.ReleaseRead).ToList());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        var requestId = await LogAsync(clerk);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.GetAsync($"/api/v1/release-requests/{requestId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writer.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { userId = (Guid?)null })).StatusCode);
    }

    [Fact]
    public async Task A_statutory_date_is_read_earlier_when_the_calendar_loses_a_nonbusiness_day()
    {
        // D6: a date stored when the request was logged is read as the earlier of itself and today's calendar's.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReleaseNonBusinessDays, "2026-11-16");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var requestId = (await JsonAsync(await clerk.PostAsync("/api/v1/release-requests", new
        {
            requesterName = $"Requester {Unique()}", requesterKind = "Public", receivedVia = "InPerson", description = "The report",
            receivedAt = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.FromHours(-6)),
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var before = (await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"))).GetProperty("dates");

        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReleaseNonBusinessDays, "2030-01-02");
        var after = (await JsonAsync(await clerk.GetAsync($"/api/v1/release-requests/{requestId}"))).GetProperty("dates");

        foreach (var date in new[] { "statutoryDueOn", "productionDueOn", "dueOn" })
            Assert.True(DateOnly.Parse(after.GetProperty(date).GetString()!) < DateOnly.Parse(before.GetProperty(date).GetString()!), date);
    }

    [Fact]
    public async Task A_demo_visitor_logging_requests_meets_the_demo_create_quota()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = await host.SignedInAsync(visitor);

        for (var i = 0; i < ApiTestHost.DemoCreatesPerWindow; i++)
            await LogAsync(client);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/release-requests", NewRequest()), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(problem));
    }

    [Fact]
    public async Task A_user_with_no_name_is_never_named_by_e_mail()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        await host.ClearUserNamesAsync(clerkAccount.UserId);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var incident = await CreateCompleteIncidentAsync(clerk);
        var requestId = await LogAsync(clerk, incident);
        var assigned = await clerk.PostAsync($"/api/v1/release-requests/{requestId}/assign", new { userId = clerkAccount.UserId });
        // A report copy: the reporting officer and each narrative's author are this clerk, who has no name set.
        var copyId = (await JsonAsync(await clerk.PostAsync($"/api/v1/release-requests/{requestId}/copies",
            new { incidentId = incident, kind = "Report" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var assignedText = await assigned.Content.ReadAsStringAsync();
        var queueText = await (await clerk.GetAsync("/api/v1/release-requests")).Content.ReadAsStringAsync();
        var workbenchText = await (await clerk.GetAsync($"/api/v1/release-copies/{copyId}")).Content.ReadAsStringAsync();
        foreach (var text in new[] { assignedText, queueText, workbenchText })
            Assert.DoesNotContain(clerkAccount.Email, text, StringComparison.OrdinalIgnoreCase);
        var workbench = JsonDocument.Parse(workbenchText).RootElement;
        Assert.Equal("Unknown", Element(workbench, "incident.officer").GetProperty("value").GetString());
        var request = JsonDocument.Parse(assignedText).RootElement;
        Assert.Equal(JsonValueKind.Null, request.GetProperty("assignedToName").ValueKind);
        Assert.All(request.GetProperty("entries").EnumerateArray(), e => Assert.Equal(JsonValueKind.Null, e.GetProperty("byName").ValueKind));
    }

    [Fact]
    public async Task A_demo_visitors_copies_and_pseudonyms_count_toward_the_demo_create_quota()
    {
        // A demo agency whose Supervisors may prepare copies, so a visitor can start one.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor), Permissions.ReleasePrepare]);
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incident = await CreateCompleteIncidentAsync(clerk);
        var involvement = await PersonOnIncidentAsync(clerk, incident, victimRole, $"Quota{Unique()}", "1980-01-01");
        var requestId = await LogAsync(clerk, incident);
        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency, enrolMfa: false, demoVisitor: true));

        // One copy and one pseudonym use up the visitor's quota of two.
        Assert.Equal(2, ApiTestHost.DemoCreatesPerWindow);
        await JsonAsync(await visitor.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "Report" }),
            HttpStatusCode.Created);
        var pseudonymId = (await JsonAsync(await visitor.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "Q.R.", basis = "FamilyViolence", formReceivedOn = AgencyToday() }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        foreach (var refused in new[]
        {
            await visitor.PostAsync($"/api/v1/release-requests/{requestId}/copies", new { incidentId = incident, kind = "Report" }),
            await visitor.PostAsync($"/api/v1/release-requests/{requestId}/steps", new { kind = "Note", note = "x" }),
            await visitor.PostAsync($"/api/v1/pseudonyms/{pseudonymId}/duties", new { duty = "ProsecutorNotified", onDate = AgencyToday() }),
        })
            Assert.Equal("demo-limit", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.TooManyRequests)));
    }

    [Fact]
    public async Task The_routes_are_in_the_openapi_document()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var paths = (await JsonAsync(await clerk.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var (path, methods) in new (string, string[])[]
        {
            ("/api/v1/release-requests", ["get", "post"]),
            ("/api/v1/release-requests/{id}", ["get", "put"]),
            ("/api/v1/release-requests/{id}/steps", ["post"]),
            ("/api/v1/release-requests/{id}/close", ["post"]),
            ("/api/v1/release-requests/{id}/reopen", ["post"]),
            ("/api/v1/release-requests/{id}/assign", ["post"]),
            ("/api/v1/release-requests/{id}/copies", ["post"]),
            ("/api/v1/release-copies/{id}", ["get"]),
            ("/api/v1/release-copies/{id}/decisions", ["put"]),
            ("/api/v1/release-copies/{id}/issue", ["post"]),
            ("/api/v1/release-copies/{id}/discard", ["post"]),
            ("/api/v1/release-copies/{id}/file", ["get"]),
            ("/api/v1/release/calendar", ["get"]),
            ("/api/v1/incidents/{id}/pseudonyms", ["get"]),
            ("/api/v1/involvements/{involvementId}/pseudonym", ["post"]),
            ("/api/v1/pseudonyms/{id}/withdraw", ["post"]),
            ("/api/v1/pseudonyms/{id}/duties", ["post"]),
        })
        {
            Assert.True(paths.TryGetProperty(path, out var item), path);
            foreach (var method in methods)
                Assert.True(item.TryGetProperty(method, out _), $"{method} {path}");
        }
        var file = paths.GetProperty("/api/v1/release-copies/{id}/file").GetProperty("get").GetProperty("responses").GetProperty("200");
        Assert.True(file.GetProperty("content").TryGetProperty("application/pdf", out _));
    }

    // ---------------------------------------------------------------------------------------------

    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static object NewRequest(Guid? incident = null) => new
    {
        requesterName = $"Someone {Unique()}", requesterKind = "Public", receivedVia = "InPerson", description = "A report",
        incidentIds = incident is { } id ? new[] { id } : null,
    };

    private static async Task<Guid> LogAsync(ApiClient client, Guid? incident = null, string? requester = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/release-requests", new
        {
            requesterName = requester ?? $"Requester {Unique()}", requesterKind = "Public", receivedVia = "Email",
            description = "The report", incidentIds = incident is { } id ? new[] { id } : null,
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    /// <summary>A person with a date of birth, put on the incident in the role; the entry's id.</summary>
    private static async Task<Guid> PersonOnIncidentAsync(ApiClient client, Guid incident, Guid roleId, string lastName, string dateOfBirth)
    {
        var name = await JsonAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Pat", dateOfBirth }), HttpStatusCode.Created);
        var nameId = name.GetProperty("name").GetProperty("id").GetGuid();
        return (await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/persons", new { nameId, roleId }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();
    }

    private static JsonElement Element(JsonElement copy, string key) =>
        copy.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("elements").EnumerateArray())
            .Single(e => e.GetProperty("key").GetString() == key);

    /// <summary>
    /// Decides every element still waiting, as a clerk would: a protected element withheld, a location or age confirmed and
    /// included, free text read and included, anything else included. Answers the workbench read back.
    /// </summary>
    private static async Task<JsonElement> DecideEverythingAsync(
        ApiClient client, Guid copyId, JsonElement workbench, IReadOnlyDictionary<string, object>? overrides = null)
    {
        var decisions = new List<object>();
        var confirmations = new List<object>();
        foreach (var element in workbench.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("elements").EnumerateArray()))
        {
            if (element.GetProperty("decision").ValueKind != JsonValueKind.Null && !element.GetProperty("changedSinceDecided").GetBoolean())
                continue;
            var key = element.GetProperty("key").GetString()!;
            if (overrides?.GetValueOrDefault(key) is { } chosen)
            {
                decisions.Add(chosen);
                continue;
            }
            var protection = element.GetProperty("protection").GetString();
            Assert.NotEqual("Unreadable", protection);
            if (protection == "Withheld")
            {
                decisions.Add(new { key, decision = "Withheld", reviewed = false });
                continue;
            }
            if (protection is "NeedsLocationConfirmation" or "NeedsAgeConfirmation" && !element.GetProperty("confirmed").GetBoolean())
                confirmations.Add(new
                {
                    kind = protection == "NeedsLocationConfirmation" ? "Location" : "Age",
                    key = element.GetProperty("confirmationKey").GetString(),
                });
            decisions.Add(new { key, decision = "Included", reviewed = element.GetProperty("isFreeText").GetBoolean() });
        }
        return await JsonAsync(await client.PutAsync($"/api/v1/release-copies/{copyId}/decisions", new
        {
            decisions, confirmations, expectedVersion = workbench.GetProperty("version").GetString(),
        }));
    }

    private async Task<List<(string Type, Guid Id)>> NamedAsync(Modules.Records.Application.ReadModels.AuditLogReadModel row)
    {
        var listed = await host.AuditSubjectsAsync(row.Id);
        if (listed.Count > 0)
            return listed.Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        return row.AggregateId == Guid.Empty ? [] : [(row.RecordType, row.AggregateId)];
    }
}
