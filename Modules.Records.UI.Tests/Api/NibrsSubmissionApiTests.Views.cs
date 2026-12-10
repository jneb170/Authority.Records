using Authority.Records.Testing;
using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The state's answers where the records are read (roadmap 1.15 PR 6b, "Report status and the work queue"): a record's NIBRS
/// view gains the last submission that carried its report, and the work queue its three submission kinds
/// (<c>GET /nibrs/queue/submitted</c>), each with the state's numbers reduced as the submission's items reduce them: a result
/// on Level 6 withheld from a reader who may not open the arrest behind the report, one on Level 3 from a reader without
/// property.read, the whole of it from a reader without nibrs.report.
/// </summary>
public sealed partial class NibrsSubmissionApiTests
{
    private const string Queue = "/api/v1/nibrs/queue/submitted";

    [Fact]
    public async Task TheStatesAnswers_AreOnTheRecordsViews_AndInTheWorkQueue_ReducedForEachReader()
    {
        using var agency = await AgencyAsync();
        var withArrest = await RobberyAsync(agency, $"Robbery with an arrest {Guid.NewGuid():N}");
        var arrest = await CreateArrestAsync(agency.Writer, incidentId: withArrest);
        await JsonAsync(await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        await host.SendAsAsync(agency.WriterAccount, new UpdateArrestNibrsCommand(arrest, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));
        var property = await RobberyAsync(agency, $"Robbery rejected on its property {Guid.NewGuid():N}");
        var accepted = await RobberyAsync(agency, $"Robbery accepted, then rejected {Guid.NewGuid():N}");

        // Sent: each awaits the state's answer, in the file's order; nothing is rejected yet.
        var id = await SentAsync(agency);
        var awaiting = await QueueAsync(agency.Writer, "AwaitingResponse");
        Assert.Equal([withArrest, property, accepted], awaiting.Select(SourceOf));
        Assert.All(awaiting, r => Assert.Equal(("AwaitingResponse", 2026, 11, "Pending"),
            (r.GetProperty("kind").GetString(), r.GetProperty("reportingYear").GetInt32(), r.GetProperty("reportingMonth").GetInt32(),
                r.GetProperty("item").GetProperty("outcome").GetString())));
        Assert.Empty(await QueueAsync(agency.Writer, "Rejected"));
        var pending = await LastSubmissionAsync(agency.Writer, withArrest);
        Assert.Equal((id, "Pending", 1), (pending.GetProperty("submissionId").GetGuid(), pending.GetProperty("outcome").GetString(),
            pending.GetProperty("sequence").GetInt32()));
        Assert.Empty(pending.GetProperty("results").EnumerateArray());

        // The state's answer: a Level 6 error on the first (about its arrestee), a Level 3 one on the second (its property);
        // the third accepted, then rejected by an error passed on after acceptance (D15).
        var items = await ItemsAsync(agency.Writer, id);
        int LineOf(Guid source) => items.Single(i => SourceOf(i) == source).GetProperty("firstLine").GetInt32();
        string NumberOf(Guid source) => items.Single(i => SourceOf(i) == source).GetProperty("reportNumber").GetString()!;
        var answer = File(Error("652", NumberOf(withArrest), LineOf(withArrest), level: "6"),
            Error("304", NumberOf(property), LineOf(property), level: "3"), Ending());
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(agency.Clerk, id, answer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agency.Clerk.PostAsync($"{Submissions}/{id}/acceptance", new { nothingElseReported = true })).StatusCode);
        var after = File(Error("075", NumberOf(accepted), LineOf(accepted)), Ending());
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(agency.Clerk, id, after, "?fileName=eds-after.txt")).StatusCode);

        // A reader who sees everything: the two rejected and unchanged, the third rejected after acceptance, each with the
        // state's numbers; nothing awaits an answer.
        Assert.Empty(await QueueAsync(agency.Writer, "AwaitingResponse"));
        var rejected = await QueueAsync(agency.Writer, "Rejected");
        Assert.Equal([withArrest, property], rejected.OrderBy(r => LineOf(SourceOf(r))).Select(SourceOf));
        Assert.Equal([("652", "6"), ("304", "3")], rejected.OrderBy(r => LineOf(SourceOf(r))).Select(r => Result(r.GetProperty("item"))));
        Assert.All(rejected, r => Assert.Empty(r.GetProperty("item").GetProperty("resultsWithheld").EnumerateArray()));
        var afterAcceptance = Assert.Single(await QueueAsync(agency.Writer, "RejectedAfterAcceptance"));
        Assert.Equal((accepted, true, "075"), (SourceOf(afterAcceptance), afterAcceptance.GetProperty("item").GetProperty("rejectedAfterAcceptance").GetBoolean(),
            Result(afterAcceptance.GetProperty("item")).Number));
        var firstView = await LastSubmissionAsync(agency.Writer, withArrest);
        Assert.Equal(("Rejected", ("652", "6")), (firstView.GetProperty("outcome").GetString(), Result(firstView)));
        var acceptedView = await JsonAsync(await agency.Writer.GetAsync($"/api/v1/incidents/{accepted}/nibrs"));
        Assert.Equal("Accepted", acceptedView.GetProperty("reportStatus").GetProperty("status").GetString());
        Assert.True(acceptedView.GetProperty("reportStatus").GetProperty("lastSubmission").GetProperty("rejectedAfterAcceptance").GetBoolean());

        // Each page of the queue is audited as a list naming the records it showed (one record on the row itself, more in its
        // subjects).
        var listed = (await host.AuditRowsOfAsync(agency.WriterAccount.UserId)).Where(r => r.RequestName == nameof(GetNibrsSubmittedQueueQuery)).ToList();
        Assert.All(listed, r => Assert.Equal(nameof(AuditKind.List), r.Category));
        var named = new List<HashSet<Guid?>>();
        foreach (var row in listed)
        {
            named.Add(row.SubjectCount == 1
                ? [row.AggregateId]
                : (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet());
        }
        Assert.Contains(named, n => n.SetEquals([withArrest, property, accepted]));
        Assert.Contains(named, n => n.SetEquals([withArrest, property]));
        Assert.Contains(named, n => n.SetEquals([accepted]));

        // A reader who may not open the arrest: the arrestee's error is one neutral line, the property's is shown.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher,
            [Permissions.NibrsReport, Permissions.IncidentRead, Permissions.PropertyRead]);
        using (var noArrests = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id)))
        {
            var shown = (await QueueAsync(noArrests, "Rejected")).ToDictionary(SourceOf, r => r.GetProperty("item"));
            Assert.Empty(shown[withArrest].GetProperty("results").EnumerateArray());
            Assert.Equal([NibrsResultDetail.ArresteeWithheld], shown[withArrest].GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
            Assert.Equal(("304", "3"), Result(shown[property]));
            var view = await LastSubmissionAsync(noArrests, withArrest);
            Assert.Empty(view.GetProperty("results").EnumerateArray());
            Assert.Equal([NibrsResultDetail.ArresteeWithheld], view.GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
            IdentifierLeakAssert.NotInJson(view.GetRawText(), "652"); // not a bare DoesNotContain: the view holds random ids
        }

        // A reader without property.read: the property's error is one neutral line, the arrestee's is shown.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher,
            [Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead]);
        using (var noProperty = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id)))
        {
            var shown = (await QueueAsync(noProperty, "Rejected")).ToDictionary(SourceOf, r => r.GetProperty("item"));
            Assert.Equal(("652", "6"), Result(shown[withArrest]));
            Assert.Empty(shown[property].GetProperty("results").EnumerateArray());
            Assert.Equal([NibrsResultDetail.PropertyWithheld], shown[property].GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
            var view = await LastSubmissionAsync(noProperty, property);
            Assert.Equal([NibrsResultDetail.PropertyWithheld], view.GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
            IdentifierLeakAssert.NotInJson(view.GetRawText(), "304"); // not a bare DoesNotContain: the view holds random ids
        }

        // A reader of the incident without nibrs.report: the view's status, no last submission; the queue is refused.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher, [Permissions.IncidentRead, Permissions.ArrestRead, Permissions.PropertyRead]);
        using (var noReport = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id)))
        {
            var status = (await JsonAsync(await noReport.GetAsync($"/api/v1/incidents/{withArrest}/nibrs"))).GetProperty("reportStatus");
            Assert.Equal(JsonValueKind.Null, status.GetProperty("lastSubmission").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await noReport.GetAsync($"{Queue}?kind=Rejected")).StatusCode);
        }

        // A reader of nibrs.report who may not read incidents is shown none of them.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher, [Permissions.NibrsReport]);
        using (var noIncidents = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id)))
        {
            var page = await JsonAsync(await noIncidents.GetAsync($"{Queue}?kind=Rejected"));
            Assert.Equal(0, page.GetProperty("totalCount").GetInt32());
            Assert.Empty(page.GetProperty("items").EnumerateArray());
        }

        // A rejection the clerk marks resolved: one the state never took stays rejected and unchanged (it still has to be sent
        // again), shown as resolved; one after acceptance is done, the state holding the report (D15).
        string ItemOf(Guid source) => items.Single(i => SourceOf(i) == source).GetProperty("itemId").GetString()!;
        foreach (var source in new[] { withArrest, accepted })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PutAsync($"{Submissions}/{id}/items/{ItemOf(source)}/outcome",
                new { outcome = "Resolved" })).StatusCode);
        }
        var stillRejected = (await QueueAsync(agency.Writer, "Rejected")).ToDictionary(SourceOf, r => r.GetProperty("item").GetProperty("outcome").GetString());
        Assert.Equal(new Dictionary<Guid, string?> { [withArrest] = "Resolved", [property] = "Rejected" }, stillRejected);
        Assert.Empty(await QueueAsync(agency.Writer, "RejectedAfterAcceptance"));

        // A report no longer reported (voided) is not resent with the same error: it leaves the rejected and unchanged.
        await host.SetIncidentStatusAsync(property, RecordStatus.Voided);
        Assert.Equal([withArrest], (await QueueAsync(agency.Writer, "Rejected")).Select(SourceOf));
    }

    [Fact]
    public async Task ARestrictedArrest_WithholdsItsResultsNotTheRow_AndASubmissionSentSinceAnswersForTheReport()
    {
        using var agency = await AgencyAsync();
        var withArrest = await RobberyAsync(agency, $"Robbery with a restricted arrest {Guid.NewGuid():N}");
        var arrest = await CreateArrestAsync(agency.Writer, incidentId: withArrest);
        await JsonAsync(await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        await host.SendAsAsync(agency.WriterAccount, new UpdateArrestNibrsCommand(arrest, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));
        var plain = await RobberyAsync(agency, $"Robbery without one {Guid.NewGuid():N}");
        var id = await SentAsync(agency);
        var items = await ItemsAsync(agency.Writer, id);
        int LineOf(Guid source) => items.Single(i => SourceOf(i) == source).GetProperty("firstLine").GetInt32();
        string NumberOf(Guid source) => items.Single(i => SourceOf(i) == source).GetProperty("reportNumber").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(agency.Clerk, id, File(
            Error("652", NumberOf(withArrest), LineOf(withArrest), level: "6"), Error("404", NumberOf(plain), LineOf(plain)), Ending()))).StatusCode);

        // Paged in the order given, a page past the last answering the last.
        var first = await JsonAsync(await agency.Writer.GetAsync($"{Queue}?kind=Rejected&pageSize=1"));
        var past = await JsonAsync(await agency.Writer.GetAsync($"{Queue}?kind=Rejected&pageSize=1&page=9"));
        Assert.Equal((2, 1, 2), (first.GetProperty("totalCount").GetInt32(), first.GetProperty("items").GetArrayLength(), past.GetProperty("pageNumber").GetInt32()));
        Assert.Equal(2, new[] { first, past }.Select(p => SourceOf(Assert.Single(p.GetProperty("items").EnumerateArray()))).Distinct().Count());

        // The arrest restricted (sensitive), out of reach of a reader who reads arrests: the report is still rejected and
        // unchanged (it is built as the agency's), its arrestee's result one neutral line, on the queue and the view alike.
        await host.RestrictRecordAsync(arrest, RestrictableRecordTypes.Arrest, agency.Id, RecordRestrictions.Sensitive, removeGrants: true);
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher,
            [Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.PropertyRead]);
        using (var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id)))
        {
            var shown = (await QueueAsync(reader, "Rejected")).ToDictionary(SourceOf, r => r.GetProperty("item"));
            Assert.Equal(new HashSet<Guid> { withArrest, plain }, shown.Keys.ToHashSet());
            Assert.Empty(shown[withArrest].GetProperty("results").EnumerateArray());
            Assert.Equal([NibrsResultDetail.ArresteeWithheld], shown[withArrest].GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
            Assert.Equal(("404", "1"), Result(shown[plain]));
            var view = await LastSubmissionAsync(reader, withArrest);
            Assert.Equal([NibrsResultDetail.ArresteeWithheld], view.GetProperty("resultsWithheld").EnumerateArray().Select(w => w.GetString()));
        }

        // The plain robbery corrected (its victim's age): sending it again is not the file the state refused, so it leaves the
        // rejected and unchanged; the other stays.
        var victim = (await JsonAsync(await agency.Writer.GetAsync($"/api/v1/incidents/{plain}/nibrs"))).GetProperty("victims")[0].GetProperty("id").GetGuid();
        await host.SetIncidentStatusAsync(plain, RecordStatus.Draft);
        await host.SendAsAsync(agency.WriterAccount, new SaveIncidentVictimCommand(plain, victim, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "41", Sex = "F", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await host.SetIncidentStatusAsync(plain, RecordStatus.Open);
        Assert.Equal([withArrest], (await QueueAsync(agency.Writer, "Rejected")).Select(SourceOf));

        // Both added to the next preparation of the month and sent: the state's answer is awaited again, so neither is rejected
        // now, and each record's last submission is the new one.
        var again = await AskAsync(agency.Clerk, new { year = 2026, month = 11, includeRejectedFrom = id });
        await host.PrepareNibrsSubmissionsAsync();
        // Added to a prepared submission, not yet sent: it waits for that one (D16), so it is not one to add again.
        Assert.Empty(await QueueAsync(agency.Writer, "Rejected"));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{again}/sent", new { sentOn = await TodayAsync(agency) })).StatusCode);
        Assert.Empty(await QueueAsync(agency.Writer, "Rejected"));
        Assert.Equal(new HashSet<Guid> { withArrest, plain }, (await QueueAsync(agency.Writer, "AwaitingResponse")).Select(SourceOf).ToHashSet());
        var last = await LastSubmissionAsync(agency.Writer, plain);
        Assert.Equal((again, 2, "Pending"), (last.GetProperty("submissionId").GetGuid(), last.GetProperty("sequence").GetInt32(), last.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task TheQueuesSubmissionKinds_NeedAKind_AndNibrsReport()
    {
        using var agency = await AgencyAsync();

        var missing = await Problem.ReadAsync(await agency.Writer.GetAsync(Queue), HttpStatusCode.BadRequest);
        Assert.True(missing.GetProperty("errors").TryGetProperty("Kind", out _), missing.GetRawText());
        await Problem.ReadAsync(await agency.Writer.GetAsync($"{Queue}?kind=Held"), HttpStatusCode.BadRequest);
        var size = await Problem.ReadAsync(await agency.Writer.GetAsync($"{Queue}?kind=Rejected&pageSize=1000"), HttpStatusCode.BadRequest);
        Assert.True(size.GetProperty("errors").TryGetProperty("PageSize", out _), size.GetRawText());

        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{Queue}?kind=Rejected")).StatusCode);
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Queue}?kind=Rejected")).StatusCode);

        // Another agency's rejections are not this agency's.
        using var other = await AgencyAsync();
        var robbery = await RobberyAsync(other, $"Another agency's robbery {Guid.NewGuid():N}");
        var id = await SentAsync(other);
        var item = Assert.Single(await ItemsAsync(other.Writer, id));
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(other.Clerk, id,
            File(Error("404", item.GetProperty("reportNumber").GetString(), item.GetProperty("firstLine").GetInt32()), Ending()))).StatusCode);
        Assert.Equal([robbery], (await QueueAsync(other.Writer, "Rejected")).Select(SourceOf));
        Assert.Empty(await QueueAsync(agency.Writer, "Rejected"));

        // The route is in the OpenAPI document, its kinds as strings.
        var document = await JsonAsync(await agency.Writer.GetAsync("/api/v1/openapi.json"));
        Assert.True(document.GetProperty("paths").GetProperty(Queue).TryGetProperty("get", out _));
        Assert.Equal(["AwaitingResponse", "Rejected", "RejectedAfterAcceptance"], document.GetProperty("components").GetProperty("schemas")
            .GetProperty(nameof(NibrsSubmittedQueueKind)).GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
    }

    private static async Task<List<JsonElement>> QueueAsync(ApiClient client, string kind) =>
        (await JsonAsync(await client.GetAsync($"{Queue}?kind={kind}"))).GetProperty("items").EnumerateArray().ToList();

    /// <summary>The record a queue row or an item is about.</summary>
    private static Guid SourceOf(JsonElement row) =>
        (row.TryGetProperty("item", out var item) ? item : row).GetProperty("sourceId").GetGuid();

    private static async Task<JsonElement> LastSubmissionAsync(ApiClient client, Guid incidentId) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incidentId}/nibrs"))).GetProperty("reportStatus").GetProperty("lastSubmission");

    /// <summary>The one result shown on an item or a last submission: its number and segment level.</summary>
    private static (string Number, string Level) Result(JsonElement holder)
    {
        var result = Assert.Single(holder.GetProperty("results").EnumerateArray());
        return (result.GetProperty("number").GetString()!, result.GetProperty("segmentLevel").GetString()!);
    }
}
