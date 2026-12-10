using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;
using Eds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.ErrorDataSet;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The NIBRS submissions over HTTP (roadmap 1.15 PR 6a, "HTTP API"): a month counted, asked for, built by the worker's pass,
/// its file downloaded and audited as an export naming every record it draws from, sent, answered by an uploaded Error Data
/// Set, the rest accepted, the response downloaded and its removal refused; every refusal's code; 401, the antiforgery token,
/// 403 for a role without the permission (the administrator holds no restricted permission), 404 for another agency's
/// submission; the upload's type and size; a reader who may not read a report sees only how many there are; and the routes
/// in the OpenAPI document. Each test works in its own agency, since an agency has one unsent submission at a time.
/// </summary>
public sealed partial class NibrsSubmissionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Ori = "TX0000000";
    private const string Submissions = "/api/v1/nibrs/submissions";

    /// <summary>The month <see cref="ApiRecords.CreateCompleteIncidentAsync"/>'s incidents occur in (20 November 2026).</summary>
    private static readonly DateOnly Month = new(2026, 11, 1);

    private static readonly object November = new { year = 2026, month = 11 };

    private static readonly IncidentOffenseDetails Robbery = new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    private sealed class Agency(Guid id, TestAccount writerAccount, ApiClient writer, TestAccount clerkAccount, ApiClient clerk) : IDisposable
    {
        public Guid Id { get; } = id;
        public TestAccount WriterAccount { get; } = writerAccount;

        /// <summary>A supervisor: writes the records and reads the submissions (nibrs.report), but does not submit.</summary>
        public ApiClient Writer { get; } = writer;

        public TestAccount ClerkAccount { get; } = clerkAccount;

        /// <summary>A records clerk: holds nibrs.submit.</summary>
        public ApiClient Clerk { get; } = clerk;

        public void Dispose()
        {
            Writer.Dispose();
            Clerk.Dispose();
        }
    }

    /// <summary>A new agency of the host's jurisdiction (Texas, the default), with its ORI and first NIBRS month unless left out.</summary>
    private async Task<Agency> AgencyAsync(bool ori = true, bool startMonth = true, bool holdErrors = false)
    {
        var agencyId = Guid.NewGuid();
        var writer = await host.CreateUserAsync(RoleNames.Supervisor, agencyId);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agencyId);
        if (ori)
            await host.SetAgencySettingAsync(agencyId, ConfigurationKeys.AgencyOri, Ori);
        if (startMonth)
            await host.SetAgencySettingAsync(agencyId, ConfigurationKeys.NibrsSubmissionStartMonth, NibrsSettings.StartMonth(Month));
        // Unless asked, what the check finds does not hold a report, so the file carries every report these tests make.
        await host.SetAgencySettingAsync(agencyId, ConfigurationKeys.NibrsHoldReportsWithErrors, holdErrors ? NibrsSettings.Yes : NibrsSettings.No);
        return new Agency(agencyId, writer, await host.SignedInAsync(writer), clerk, await host.SignedInAsync(clerk));
    }

    /// <summary>An open incident reporting a robbery (120) with its victim and offender, occurring on 20 November 2026.</summary>
    private async Task<Guid> RobberyAsync(Agency agency, string description)
    {
        var id = await CreateCompleteIncidentAsync(agency.Writer, description);
        await host.SendAsAsync(agency.WriterAccount, new SaveIncidentOffenseCommand(id, null, "120", Robbery));
        await host.SendAsAsync(agency.WriterAccount, new SaveIncidentOffenderCommand(id, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }));
        await host.SendAsAsync(agency.WriterAccount, new SaveIncidentVictimCommand(id, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "40", Sex = "F", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await host.SendAsAsync(agency.WriterAccount, new SetIncidentCargoTheftCommand(id, false));
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);
        return id;
    }

    /// <summary>Asks for November 2026: 202 with the id, at the address its page is read from.</summary>
    private static async Task<Guid> AskAsync(ApiClient clerk, object? body = null)
    {
        var response = await clerk.PostAsync(Submissions, body ?? November);
        var id = (await JsonAsync(response, HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
        Assert.Equal($"{Submissions}/{id}", response.Headers.Location?.OriginalString);
        return id;
    }

    /// <summary>November 2026 asked for and built by the worker's pass: Prepared.</summary>
    private async Task<Guid> PreparedAsync(Agency agency)
    {
        var id = await AskAsync(agency.Clerk);
        await host.PrepareNibrsSubmissionsAsync();
        Assert.Equal("Prepared", await StatusAsync(agency.Clerk, id));
        return id;
    }

    /// <summary>Prepared and recorded sent today, the agency's date.</summary>
    private async Task<Guid> SentAsync(Agency agency)
    {
        var id = await PreparedAsync(agency);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{id}/sent", new { sentOn = await TodayAsync(agency) })).StatusCode);
        return id;
    }

    private async Task<string> TodayAsync(Agency agency) => (await host.AgencyTodayAsync(agency.Id)).ToString("yyyy-MM-dd");

    private static async Task<string?> StatusAsync(ApiClient client, Guid id) =>
        (await JsonAsync(await client.GetAsync($"{Submissions}/{id}"))).GetProperty("summary").GetProperty("status").GetString();

    private static async Task<List<JsonElement>> ItemsAsync(ApiClient client, Guid id, string query = "") =>
        (await JsonAsync(await client.GetAsync($"{Submissions}/{id}/items{query}"))).GetProperty("items").EnumerateArray().ToList();

    private static ByteArrayContent Text(byte[] bytes, string contentType = "text/plain")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }

    private static byte[] File(params string[] lines) => Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n");

    private static Task<HttpResponseMessage> UploadAsync(ApiClient clerk, Guid id, byte[] content, string query = "?fileName=eds.txt") =>
        clerk.PostAsync($"{Submissions}/{id}/responses{query}", Text(content));

    /// <summary>An Error Data Set record about <paramref name="number"/>, naming line <paramref name="line"/> of the file (none when null).</summary>
    private static string Error(string error, string? number, int? line, string level = "1", DateOnly? month = null)
    {
        var record = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(record, Eds.Year, (month ?? Month).Year.ToString("0000"));
        Put(record, Eds.Month, (month ?? Month).Month.ToString("00"));
        if (line is { } l)
            Put(record, Eds.SubmissionRecordNumber, l.ToString("0000000"));
        Put(record, Eds.ActionType, "I");
        Put(record, Eds.Ori, Ori);
        Put(record, Eds.IncidentNumber, number);
        Put(record, Eds.SegmentLevel, level);
        Put(record, Eds.ErrorNumber, error);
        Put(record, Eds.Message, "THE STATE'S MESSAGE");
        return record.ToString();
    }

    /// <summary>The EDS ending record: the state reported nothing else.</summary>
    private static string Ending()
    {
        var record = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(record, Eds.Year, Month.Year.ToString("0000"));
        Put(record, Eds.Month, Month.Month.ToString("00"));
        Put(record, Eds.Ori, NibrsResponseLayouts.EndingRecordOri);
        return record.ToString();
    }

    private static void Put(StringBuilder record, NibrsField field, string? value)
    {
        for (var i = 0; value is not null && i < value.Length; i++)
            record[field.Start - 1 + i] = value[i];
    }

    /// <summary>Every route of this slice, each with a body that passes its binding, for the checks every route shares.</summary>
    private static IEnumerable<(HttpMethod Method, string Url, object? Body)> Routes(Guid id)
    {
        yield return (HttpMethod.Get, "/api/v1/nibrs/due?year=2026&month=11", null);
        yield return (HttpMethod.Get, Submissions, null);
        yield return (HttpMethod.Post, Submissions, November);
        foreach (var route in SubmissionRoutes(id))
            yield return route;
    }

    /// <summary>The routes that name a submission.</summary>
    private static IEnumerable<(HttpMethod Method, string Url, object? Body)> SubmissionRoutes(Guid id)
    {
        var submission = $"{Submissions}/{id}";
        var response = $"{submission}/responses/{Guid.NewGuid()}";
        var item = $"{submission}/items/{Guid.NewGuid()}";
        yield return (HttpMethod.Get, submission, null);
        yield return (HttpMethod.Get, $"{submission}/items", null);
        yield return (HttpMethod.Get, $"{submission}/results?unmatched=true", null);
        yield return (HttpMethod.Get, $"{submission}/file", null);
        yield return (HttpMethod.Post, $"{submission}/discard", new { notUploaded = true });
        yield return (HttpMethod.Post, $"{submission}/sent", new { sentOn = "2026-12-01" });
        yield return (HttpMethod.Post, $"{submission}/withdrawal", null);
        yield return (HttpMethod.Post, $"{submission}/responses?fileName=eds.txt", Text(File(Ending())));
        yield return (HttpMethod.Get, response, null);
        yield return (HttpMethod.Delete, response, null);
        yield return (HttpMethod.Post, $"{submission}/acceptance", new { nothingElseReported = true });
        yield return (HttpMethod.Put, $"{item}/outcome", new { outcome = "Accepted" });
        yield return (HttpMethod.Post, $"{item}/state-copy", new { });
    }

    /// <summary>The routes that need nibrs.submit, of those that name a submission.</summary>
    private static bool NeedsSubmit((HttpMethod Method, string Url, object? Body) route) =>
        route.Method != HttpMethod.Get || route.Url.Contains("/file") || route.Url.Contains("/responses/") || route.Url.Contains("/results");

    [Fact]
    public async Task AMonth_IsCountedAskedForDownloadedSentAnsweredAndAccepted_OverHttp()
    {
        using var agency = await AgencyAsync();
        var first = await RobberyAsync(agency, $"First robbery {Guid.NewGuid():N}");
        // An arrest linked to the first: its arrestee is reported on the incident, so the file draws on the arrest too.
        var arrest = await CreateArrestAsync(agency.Writer, incidentId: first);
        await JsonAsync(await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/open"));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Writer.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);
        await host.SendAsAsync(agency.WriterAccount, new UpdateArrestNibrsCommand(arrest, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));
        var second = await RobberyAsync(agency, $"Second robbery {Guid.NewGuid():N}");

        var due = await JsonAsync(await agency.Writer.GetAsync("/api/v1/nibrs/due?year=2026&month=11"));
        Assert.Equal(("2026-11", 2, 0), (due.GetProperty("startMonth").GetString(), due.GetProperty("newGroupA").GetInt32(), due.GetProperty("changed").GetInt32()));

        // Asked for, it is built in the background.
        var id = await AskAsync(agency.Clerk);
        Assert.Equal("Preparing", await StatusAsync(agency.Writer, id));
        await host.PrepareNibrsSubmissionsAsync();
        var page = await JsonAsync(await agency.Writer.GetAsync($"{Submissions}/{id}"));
        Assert.Equal(("Prepared", "TexasDpsFlatFile", 2, true, 2, 0),
            (page.GetProperty("summary").GetProperty("status").GetString(), page.GetProperty("summary").GetProperty("format").GetString(),
             page.GetProperty("summary").GetProperty("newReportCount").GetInt32(), page.GetProperty("hasFile").GetBoolean(),
             page.GetProperty("itemsShown").GetInt32(), page.GetProperty("itemsNotShown").GetInt32()));
        var listed = Assert.Single((await JsonAsync(await agency.Writer.GetAsync(Submissions))).GetProperty("items").EnumerateArray());
        Assert.Equal((id, 2026, 11, "Prepared"), (listed.GetProperty("id").GetGuid(), listed.GetProperty("reportingYear").GetInt32(),
            listed.GetProperty("reportingMonth").GetInt32(), listed.GetProperty("status").GetString()));
        var items = await ItemsAsync(agency.Writer, id, "?filter=Written");
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(("Report", "None", false), (i.GetProperty("action").GetString(), i.GetProperty("outcome").GetString(), i.GetProperty("held").GetBoolean())));
        var firstItem = Assert.Single(items, i => i.GetProperty("sourceId").GetGuid() == first);

        // The file, byte for byte, an attachment never cached; its download is audited as an export naming every record in it.
        var download = await agency.Clerk.GetAsync($"{Submissions}/{id}/file");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("text/plain", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.False(string.IsNullOrEmpty(download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName));
        Assert.Contains("no-store", download.Headers.CacheControl?.ToString());
        var lines = Encoding.ASCII.GetString(await download.Content.ReadAsByteArrayAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(page.GetProperty("fileLineCount").GetInt32(), lines.Length);
        var export = Assert.Single(await host.AuditRowsOfAsync(agency.ClerkAccount.UserId),
            r => r.RequestName == nameof(GetNibrsSubmissionFileQuery) && r.EventType != IRestrictedRecordAccessLog.Opened);
        Assert.Equal((nameof(AuditKind.Export), AuditOutcomes.Succeeded), (export.Category, export.Outcome));
        var named = (await host.AuditSubjectsAsync(export.Id)).Select(s => s.RecordId).ToHashSet();
        Assert.True(named.SetEquals([id, first, arrest, second]), string.Join(", ", named));

        // Sent, then answered: an error on the first report's line, and the ending record.
        Assert.Equal(HttpStatusCode.NoContent,
            (await agency.Clerk.PostAsync($"{Submissions}/{id}/sent", new { sentOn = await TodayAsync(agency), stateReference = "DPS-B-1" })).StatusCode);
        Assert.Equal("Sent", await StatusAsync(agency.Writer, id));
        var content = File(Error("404", firstItem.GetProperty("reportNumber").GetString(), firstItem.GetProperty("firstLine").GetInt32()), Ending());
        var loaded = await JsonAsync(await UploadAsync(agency.Clerk, id, content, "?fileName=eds-2026-11.txt"));
        Assert.Equal(("ErrorDataSet", 1, 0, 1, true),
            (loaded.GetProperty("kind").GetString(), loaded.GetProperty("matchedCount").GetInt32(), loaded.GetProperty("unmatchedCount").GetInt32(),
             loaded.GetProperty("rejectedCount").GetInt32(), loaded.GetProperty("endingRecordLoaded").GetBoolean()));
        var responseId = loaded.GetProperty("responseId").GetGuid();
        var rejected = Assert.Single(await ItemsAsync(agency.Writer, id, "?outcome=Rejected"));
        Assert.Equal(first, rejected.GetProperty("sourceId").GetGuid());
        Assert.Equal("404", Assert.Single(rejected.GetProperty("results").EnumerateArray()).GetProperty("number").GetString());
        Assert.Empty((await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{id}/results?unmatched=true"))).GetProperty("page").GetProperty("items").EnumerateArray());

        // The rest is accepted once the clerk confirms DPS reported nothing else (the Texas format).
        Assert.Equal("nibrs.submission.confirm-nothing-else", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{id}/acceptance"), (HttpStatusCode)422)));
        var rest = await JsonAsync(await agency.Clerk.PostAsync($"{Submissions}/{id}/acceptance", new { nothingElseReported = true }));
        Assert.Equal((1, 0, 0), (rest.GetProperty("acceptedCount").GetInt32(), rest.GetProperty("acceptedWithWarningsCount").GetInt32(), rest.GetProperty("leftPendingCount").GetInt32()));
        Assert.Equal("Closed", await StatusAsync(agency.Writer, id));

        // The response as it was loaded; its acceptances reached the reports, so it is not removed.
        var stored = await agency.Clerk.GetAsync($"{Submissions}/{id}/responses/{responseId}");
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal(content, await stored.Content.ReadAsByteArrayAsync());
        Assert.Equal("text/plain", stored.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", stored.Headers.CacheControl?.ToString());
        Assert.Equal("nibrs.submission.response-reached-reports", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.DeleteAsync($"{Submissions}/{id}/responses/{responseId}"), (HttpStatusCode)422)));
    }

    [Fact]
    public async Task TheRefusals_HaveTheirCodes_AndBadValuesAre400()
    {
        using (var noStart = await AgencyAsync(startMonth: false))
        {
            Assert.Equal("nibrs.submission.start-month-unset", Problem.Code(await Problem.ReadAsync(
                await noStart.Clerk.PostAsync(Submissions, November), (HttpStatusCode)422)));
        }
        using (var noOri = await AgencyAsync(ori: false))
        {
            Assert.Equal("nibrs.submission.ori-required", Problem.Code(await Problem.ReadAsync(
                await noOri.Clerk.PostAsync(Submissions, November), (HttpStatusCode)422)));
        }

        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Refusals robbery {Guid.NewGuid():N}");
        var month = await Problem.ReadAsync(await agency.Clerk.PostAsync(Submissions, new { year = 2026, month = 13 }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(month));
        Assert.True(month.GetProperty("errors").TryGetProperty("Month", out _));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await agency.Clerk.PostAsync(Submissions, new { }), HttpStatusCode.BadRequest)));
        // A report added by name is its kind, as a string, and its id.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await agency.Clerk.PostAsync(Submissions,
            new { year = 2026, month = 11, include = new[] { new { kind = "Warrant", id = Guid.NewGuid() } } }), HttpStatusCode.BadRequest)));
        // Its kind is required: left out, it would name another record than meant.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await agency.Clerk.PostAsync(Submissions,
            new { year = 2026, month = 11, include = new[] { new { id = Guid.NewGuid() } } }), HttpStatusCode.BadRequest)));
        var unnamed = await Problem.ReadAsync(await agency.Clerk.PostAsync(Submissions,
            new { year = 2026, month = 11, include = new[] { new { kind = "Incident", id = Guid.Empty } } }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(unnamed));
        Assert.Equal("nibrs.submission.month-out-of-range", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync(Submissions, new { year = 2026, month = 10 }), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.zero-report-not-allowed", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync(Submissions, new { year = 2026, month = 11, zeroReport = true }), (HttpStatusCode)422)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.GetAsync("/api/v1/nibrs/due?year=2026&month=0"), HttpStatusCode.BadRequest)));

        // One at a time: another while one is being prepared, or while a prepared one's downloaded file was never recorded sent.
        // This one adds a report by name, which the submission keeps.
        var id = await AskAsync(agency.Clerk, new { year = 2026, month = 11, include = new[] { new { kind = "Incident", id = Guid.NewGuid() } } });
        Assert.Equal(1, (await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{id}"))).GetProperty("includedReportCount").GetInt32());
        Assert.Equal("nibrs.submission.in-progress", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync(Submissions, November), (HttpStatusCode)422)));
        await host.PrepareNibrsSubmissionsAsync();
        Assert.Equal(HttpStatusCode.OK, (await agency.Clerk.GetAsync($"{Submissions}/{id}/file")).StatusCode);
        Assert.Equal("nibrs.submission.unsent-file-downloaded", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync(Submissions, November), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.unsent-file-downloaded", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{id}/discard"), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.wrong-status", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{id}/withdrawal"), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.wrong-status", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(agency.Clerk, id, File(Ending())), (HttpStatusCode)422)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{id}/sent", new { stateReference = "DPS" }), HttpStatusCode.BadRequest)));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{id}/discard", new { notUploaded = true })).StatusCode);
        Assert.Equal("Discarded", await StatusAsync(agency.Clerk, id));
        Assert.Equal("nibrs.submission.wrong-status", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.GetAsync($"{Submissions}/{id}/file"), (HttpStatusCode)422)));

        // A sent one: an item the route names that is not in it is a 404; an outcome is required and one of four.
        var sent = await SentAsync(agency);
        var unknownItem = await Problem.ReadAsync(
            await agency.Clerk.PutAsync($"{Submissions}/{sent}/items/{Guid.NewGuid()}/outcome", new { outcome = "Accepted" }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(unknownItem));
        await Problem.ReadAsync(await agency.Clerk.PostAsync($"{Submissions}/{sent}/items/{Guid.NewGuid()}/state-copy"), HttpStatusCode.NotFound);
        var item = Assert.Single(await ItemsAsync(agency.Clerk, sent)).GetProperty("itemId").GetGuid();
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PutAsync($"{Submissions}/{sent}/items/{item}/outcome", new { errors = new[] { "404" } }), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PutAsync($"{Submissions}/{sent}/items/{item}/outcome", new { outcome = "Pending" }), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PutAsync($"{Submissions}/{sent}/items/{item}/outcome", new { outcome = "Rejected" }), HttpStatusCode.BadRequest)));
        Assert.Equal("nibrs.submission.not-duplicate", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{sent}/items/{item}/state-copy"), (HttpStatusCode)422)));

        // A file not this submission's is refused whole; a file name with a folder is refused.
        Assert.Equal("nibrs.submission.response-mismatch", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(agency.Clerk, sent, File(Error("404", null, line: null, month: Month.AddMonths(-1)))), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.file-name", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(agency.Clerk, sent, File(Ending()), "?fileName=..%2Feds.txt"), (HttpStatusCode)422)));

        // Lists' values.
        foreach (var url in new[]
                 {
                     $"{Submissions}/{sent}/items?filter=Everything",
                     $"{Submissions}/{sent}/items?pageSize={ListPaging.MaxPageSize + 1}",
                     $"{Submissions}/{sent}/results",
                     $"{Submissions}/{sent}/results?unmatched=false",
                     $"{Submissions}/{sent}/results?unmatched=true&pageSize={ListPaging.MaxPageSize + 1}",
                     $"{Submissions}?pageSize=0",
                 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await agency.Clerk.GetAsync(url)).StatusCode);
        }

        // Outcomes by hand: a rejection with the state's duplicate error lets the clerk record the state's copy.
        var today = await TodayAsync(agency);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PutAsync($"{Submissions}/{sent}/items/{item}/outcome",
            new { outcome = "Rejected", errors = new[] { "056" }, answeredOn = today })).StatusCode);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{sent}/items/{item}/state-copy", new { receivedOn = "2999-01-01" }), HttpStatusCode.BadRequest)));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{sent}/items/{item}/state-copy", new { receivedOn = today })).StatusCode);
        Assert.Equal("Rejected", Assert.Single(await ItemsAsync(agency.Clerk, sent)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task ASentSubmission_IsWithdrawn_WhileTheStateHasNotAnsweredIt()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Withdrawn robbery {Guid.NewGuid():N}");
        var id = await SentAsync(agency);

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{id}/withdrawal")).StatusCode);
        Assert.Equal("Withdrawn", await StatusAsync(agency.Clerk, id));
        Assert.Equal("Withdrawn", Assert.Single(await ItemsAsync(agency.Clerk, id)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task AResponseThatFitsAWithdrawnSubmissionToo_IsLoadedOnceTheClerkConfirmsWhich_OnTheDatesGiven()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Ambiguous robbery {Guid.NewGuid():N}");
        var withdrawn = await SentAsync(agency);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Clerk.PostAsync($"{Submissions}/{withdrawn}/withdrawal")).StatusCode);
        // Its report is due again, so the month is prepared and sent again.
        var id = await SentAsync(agency);
        var today = await TodayAsync(agency);

        // The withdrawn file may have reached the state after all: an Error Data Set holding only its ending record fits both.
        Assert.Equal("nibrs.submission.response-ambiguous", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(agency.Clerk, id, File(Ending())), (HttpStatusCode)422)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(agency.Clerk, id, File(Ending()), "?fileName=eds.txt&thisSubmissionConfirmed=true&receivedOn=2999-01-01"), HttpStatusCode.BadRequest)));
        var loaded = await JsonAsync(await UploadAsync(agency.Clerk, id, File(Ending()), $"?fileName=eds.txt&thisSubmissionConfirmed=true&receivedOn={today}"));
        Assert.True(loaded.GetProperty("endingRecordLoaded").GetBoolean());
        Assert.Equal(0, (await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{withdrawn}"))).GetProperty("responseCount").GetInt32());

        var rest = await JsonAsync(await agency.Clerk.PostAsync($"{Submissions}/{id}/acceptance", new { acceptedOn = today, nothingElseReported = true }));
        Assert.Equal((1, "Closed"), (rest.GetProperty("acceptedCount").GetInt32(), rest.GetProperty("submissionStatus").GetString()));
        Assert.Equal("Accepted", Assert.Single(await ItemsAsync(agency.Clerk, id)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task AMonthWhoseEveryReportIsHeld_HasNoFileToDownloadOrSend_AndListsWhatHoldsIt()
    {
        using var agency = await AgencyAsync(holdErrors: true);
        // A robbery with no victim or offender: the check's errors hold it.
        var id = await CreateCompleteIncidentAsync(agency.Writer, $"Held robbery {Guid.NewGuid():N}");
        await host.SendAsAsync(agency.WriterAccount, new SaveIncidentOffenseCommand(id, null, "120", Robbery));
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);
        var submission = await PreparedAsync(agency);

        var page = await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{submission}"));
        Assert.Equal((false, 1), (page.GetProperty("hasFile").GetBoolean(), page.GetProperty("summary").GetProperty("heldCount").GetInt32()));
        var held = Assert.Single(await ItemsAsync(agency.Clerk, submission, "?filter=Held"));
        Assert.Equal((id, true), (held.GetProperty("sourceId").GetGuid(), held.GetProperty("held").GetBoolean()));
        Assert.NotEmpty(held.GetProperty("heldRules").EnumerateArray());
        Assert.Empty(await ItemsAsync(agency.Clerk, submission, "?filter=Written"));

        Assert.Equal("nibrs.submission.no-file", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.GetAsync($"{Submissions}/{submission}/file"), (HttpStatusCode)422)));
        Assert.Equal("nibrs.submission.nothing-to-send", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{submission}/sent", new { sentOn = await TodayAsync(agency) }), (HttpStatusCode)422)));
    }

    [Fact]
    public async Task TheUnmatchedLines_AreListedToTheClerk_AndTheirListNamesTheSubmission()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Unmatched robbery {Guid.NewGuid():N}");
        var id = await SentAsync(agency);
        var loaded = await JsonAsync(await UploadAsync(agency.Clerk, id, File(Error("999", "26-NOTHERE", line: null))));
        Assert.Equal(1, loaded.GetProperty("unmatchedCount").GetInt32());

        var results = await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{id}/results?unmatched=true"));
        var line = Assert.Single(results.GetProperty("page").GetProperty("items").EnumerateArray());
        Assert.Equal((loaded.GetProperty("responseId").GetGuid(), 1, 1, "Error", "999", "26-NOTHERE"),
            (line.GetProperty("responseId").GetGuid(), line.GetProperty("responseSequence").GetInt32(), line.GetProperty("responseLine").GetInt32(),
             line.GetProperty("kind").GetString(), line.GetProperty("number").GetString(), line.GetProperty("returnedNumber").GetString()));
        var row = Assert.Single(await host.AuditRowsOfAsync(agency.ClerkAccount.UserId), r => r.RequestName == nameof(GetNibrsSubmissionResultsQuery));
        Assert.Equal((nameof(AuditKind.List), AuditSubjects.NibrsSubmission, id), (row.Category, row.RecordType, row.AggregateId));
        Assert.DoesNotContain("NOTHERE", row.Payload);

        // A reader of the reports may not list them: nibrs.submit.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await agency.Writer.GetAsync($"{Submissions}/{id}/results?unmatched=true"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task TheUpload_IsTheFileItself_AsText_UpTo20Mb()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Upload robbery {Guid.NewGuid():N}");
        var id = await SentAsync(agency);

        // Another Content-Type never reaches the route.
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
            await agency.Clerk.PostAsync($"{Submissions}/{id}/responses?fileName=eds.txt", new { content = "x" }), HttpStatusCode.UnsupportedMediaType)));
        var empty = await Problem.ReadAsync(await UploadAsync(agency.Clerk, id, []), HttpStatusCode.BadRequest);
        Assert.Contains("empty", empty.GetProperty("errors").GetProperty("Content")[0].GetString());
        var unnamed = await Problem.ReadAsync(await UploadAsync(agency.Clerk, id, File(Ending()), ""), HttpStatusCode.BadRequest);
        Assert.True(unnamed.GetProperty("errors").TryGetProperty("FileName", out _));
        var tooLarge = new byte[LoadNibrsSubmissionResponseValidator.MaxBytes + 1];
        Array.Fill(tooLarge, (byte)' ');
        var large = await Problem.ReadAsync(await UploadAsync(agency.Clerk, id, tooLarge), HttpStatusCode.BadRequest);
        Assert.Contains("at most 20 MB", large.GetProperty("errors").GetProperty("Content")[0].GetString());
        // A body that does not say its length, far over the limit, is cut off one byte past it and refused the same way.
        var unknownLength = new UnknownLengthContent(new byte[LoadNibrsSubmissionResponseValidator.MaxBytes * 2]);
        var cut = await Problem.ReadAsync(await agency.Clerk.PostAsync($"{Submissions}/{id}/responses?fileName=eds.txt", unknownLength), HttpStatusCode.BadRequest);
        Assert.Contains("at most 20 MB", cut.GetProperty("errors").GetProperty("Content")[0].GetString());
        // One that does not say its length but fits is read whole.
        var fits = await JsonAsync(await agency.Clerk.PostAsync($"{Submissions}/{id}/responses?fileName=eds.txt", new UnknownLengthContent(File(Ending()))));
        Assert.Equal(("ErrorDataSet", true), (fits.GetProperty("kind").GetString(), fits.GetProperty("hasEndingRecord").GetBoolean()));
        Assert.Equal(1, (await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{id}"))).GetProperty("responseCount").GetInt32());

        // Kestrel refuses a larger body with a 413 before reading it (the test server applies no limit).
        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var upload = Assert.Single(routes, e => e.RoutePattern.RawText == "/api/v1/nibrs/submissions/{id:guid}/responses"
                                                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);
        Assert.Equal(LoadNibrsSubmissionResponseValidator.MaxBytes, upload.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
    }

    [Fact]
    public async Task AReaderWhoMayNotReadAReport_IsToldOnlyHowManyThereAre()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Unreadable robbery {Guid.NewGuid():N}");
        var id = await PreparedAsync(agency);
        // A role holding nibrs.report but not incident.read.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Dispatcher, [Permissions.NibrsReport]);
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id));

        var page = await JsonAsync(await reader.GetAsync($"{Submissions}/{id}"));
        Assert.Equal((0, 1, 1), (page.GetProperty("itemsShown").GetInt32(), page.GetProperty("itemsNotShown").GetInt32(),
            page.GetProperty("summary").GetProperty("newReportCount").GetInt32()));
        Assert.Empty(await ItemsAsync(reader, id));
        Assert.Equal(0, (await JsonAsync(await reader.GetAsync("/api/v1/nibrs/due?year=2026&month=11"))).GetProperty("newGroupA").GetInt32());
    }

    [Fact]
    public async Task EveryRoute_Is401WithoutASession_AndEveryUnsafeOneNeedsTheAntiforgeryToken()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Token robbery {Guid.NewGuid():N}");
        var id = await PreparedAsync(agency);
        using var anonymous = host.NewClient();

        foreach (var (method, url, body) in Routes(id))
        {
            var response = await anonymous.SendAsync(method, url, body, withToken: false);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {url}: {(int)response.StatusCode}");
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        }

        foreach (var (method, url, body) in Routes(id).Where(r => r.Method != HttpMethod.Get))
        {
            var response = await agency.Clerk.SendAsync(method, url, body, withToken: false);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{method} {url}: {(int)response.StatusCode}");
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        }

        // Nothing was changed without the token.
        Assert.Equal("Prepared", await StatusAsync(agency.Clerk, id));
        Assert.Single((await JsonAsync(await agency.Clerk.GetAsync(Submissions))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ARoleWithoutThePermission_IsRefused_AndTheAdministratorHoldsNoRestrictedPermission()
    {
        using var agency = await AgencyAsync();
        await RobberyAsync(agency, $"Permission robbery {Guid.NewGuid():N}");
        var id = await PreparedAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency.Id));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        var routes = Routes(id).ToList();

        // nibrs.submit: restricted access, which neither the supervisor's role nor the administrator's holds.
        foreach (var client in new[] { agency.Writer, admin })
        {
            foreach (var (method, url, body) in Routes(id).Where(NeedsSubmit))
            {
                var response = await client.SendAsync(method, url, body);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {url}: {(int)response.StatusCode}");
                Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
            }
        }

        // nibrs.report: what is due, the submissions and their items. An officer holds neither.
        foreach (var (method, url, body) in routes.Where(r => r.Method == HttpMethod.Get && !NeedsSubmit(r)))
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.SendAsync(method, url, body), HttpStatusCode.Forbidden)));

        // Nothing changed, and the refusal of the file's download is audited, naming the submission.
        Assert.Equal("Prepared", await StatusAsync(agency.Clerk, id));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await agency.Clerk.GetAsync($"{Submissions}/{id}"))).GetProperty("fileDownloadedAtUtc").ValueKind);
        var denied = Assert.Single(await host.AuditRowsOfAsync(agency.WriterAccount.UserId),
            r => r.RequestName == nameof(GetNibrsSubmissionFileQuery) && r.Outcome == AuditOutcomes.Denied);
        Assert.Equal((AuditSubjects.NibrsSubmission, id), (denied.RecordType, denied.AggregateId));
    }

    [Fact]
    public async Task AnotherAgencysSubmission_IsNotFoundOnEveryRoute()
    {
        using var theirs = await AgencyAsync();
        var description = $"Their robbery {Guid.NewGuid():N}";
        await RobberyAsync(theirs, description);
        var id = await PreparedAsync(theirs);
        using var mine = await AgencyAsync();

        foreach (var (method, url, body) in SubmissionRoutes(id))
        {
            var response = await mine.Clerk.SendAsync(method, url, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url}: {(int)response.StatusCode} {text}");
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(description, text);
        }

        // Theirs is untouched, and not in this agency's list.
        Assert.Equal("Prepared", await StatusAsync(theirs.Clerk, id));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await theirs.Clerk.GetAsync($"{Submissions}/{id}"))).GetProperty("fileDownloadedAtUtc").ValueKind);
        Assert.Empty((await JsonAsync(await mine.Clerk.GetAsync(Submissions))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task TheRoutes_AreInTheOpenApiDocument_WithTheEnumerationsAsStrings()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");

        foreach (var (path, methods) in new[]
                 {
                     ("/api/v1/nibrs/due", new[] { "get" }),
                     ("/api/v1/nibrs/submissions", ["get", "post"]),
                     ("/api/v1/nibrs/submissions/{id}", ["get"]),
                     ("/api/v1/nibrs/submissions/{id}/items", ["get"]),
                     ("/api/v1/nibrs/submissions/{id}/results", ["get"]),
                     ("/api/v1/nibrs/submissions/{id}/file", ["get"]),
                     ("/api/v1/nibrs/submissions/{id}/discard", ["post"]),
                     ("/api/v1/nibrs/submissions/{id}/sent", ["post"]),
                     ("/api/v1/nibrs/submissions/{id}/withdrawal", ["post"]),
                     ("/api/v1/nibrs/submissions/{id}/responses", ["post"]),
                     ("/api/v1/nibrs/submissions/{id}/responses/{responseId}", ["get", "delete"]),
                     ("/api/v1/nibrs/submissions/{id}/acceptance", ["post"]),
                     ("/api/v1/nibrs/submissions/{id}/items/{itemId}/outcome", ["put"]),
                     ("/api/v1/nibrs/submissions/{id}/items/{itemId}/state-copy", ["post"]),
                 })
        {
            Assert.True(paths.TryGetProperty(path, out var item), path);
            foreach (var method in methods)
                Assert.True(item.TryGetProperty(method, out _), $"{method} {path}");
        }

        // The file comes as text, and the upload takes it as the body.
        Assert.True(paths.GetProperty("/api/v1/nibrs/submissions/{id}/file").GetProperty("get").GetProperty("responses").GetProperty("200")
            .GetProperty("content").TryGetProperty("text/plain", out _));
        Assert.True(paths.GetProperty("/api/v1/nibrs/submissions/{id}/responses").GetProperty("post").GetProperty("requestBody")
            .GetProperty("content").TryGetProperty("text/plain", out _));

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.Equal(new[] { "Preparing", "Prepared", "Failed", "Discarded", "Sent", "Withdrawn", "Closed" },
            schemas.GetProperty(nameof(NibrsSubmissionStatus)).GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(new[] { "None", "Pending", "Accepted", "AcceptedWithWarnings", "Rejected", "Withdrawn", "Resolved" },
            schemas.GetProperty(nameof(NibrsSubmissionOutcome)).GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Contains("outcome", schemas.GetProperty("RecordNibrsItemOutcomeRequest").GetProperty("required").EnumerateArray().Select(v => v.GetString()));
    }

    /// <summary>A text body that cannot compute its length, so it reaches the server without a Content-Length.</summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
