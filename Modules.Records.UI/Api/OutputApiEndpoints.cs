using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.RateLimiting;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.ExportFilingPacketBundle;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.UI.Printing;
using Microsoft.Net.Http.Headers;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Api;

/// <summary>
/// Prints and exports over HTTP (roadmap 1.7): a record's report as a PDF, a list as CSV, a case filing's packet
/// as a PDF, and a report's result or the daily activity report as a PDF or CSV (roadmap 1.21, D32). Each endpoint sends the print or export command the pages send, so the permissions and rules are the
/// server's: for a report or a list, <c>records.print</c> or <c>records.export</c>, the record's or list's own read
/// permission, each section's permission, the juvenile rules and the agency's row cap, with every file first recorded
/// in the output log under its output number; for a packet, <c>case.work</c> as the case's investigator or a
/// supervisor, with every export recorded on the filing (<c>CaseFilingExport</c>), as the classic page does, alone or in a ZIP
/// with the files its disclosure sent (roadmap 1.8, D26).
/// </summary>
/// <remarks>
/// Every route is a <c>POST</c> with the antiforgery token: each one writes a log row, so a link from another site
/// must not be able to make one, and a list filter (a name, an address) stays out of the URL. A file comes back as an
/// attachment with <c>Cache-Control: no-store</c> (as every API response). A record outside the caller's agency, or
/// a deleted one, is a 404; an export over the agency's <c>ExportMaxRows</c> is a 422 <c>refused</c>, and that
/// refusal is logged too. Routes sit under each resource's own path (<c>Documents/specs/1.25-http-api-remaining.md</c>),
/// in this file so the record areas' files stay with the API track.
/// </remarks>
public static class OutputApiEndpoints
{
    // A file's response is declared with IFormFile's schema, which the OpenAPI document gives as a binary string (a
    // byte array would be described as base64 text). Nothing is uploaded.
    private const string Pdf = "application/pdf";
    private const string Csv = "text/csv; charset=utf-8";
    private const string Zip = "application/zip";

    /// <summary>
    /// The rate limiter policy of a packet with its files (roadmap 1.8, D26): each one is a second copy of the files on the uploads volume
    /// until it is sent, so one user has one at a time and the host <see cref="FilingBundlesAtOnce"/>.
    /// </summary>
    public const string FilingBundleConcurrencyPolicy = "api-filing-bundle";

    /// <summary>How many packets with their files the host puts together and sends at once.</summary>
    public const int FilingBundlesAtOnce = 3;

    /// <summary>
    /// How long one may take to be sent: it holds one of the host's places, and its room on the disk, until it is, so a client that reads
    /// slowly must not hold them for days (as for an upload, <c>Attachments:UploadTimeoutSeconds</c>).
    /// </summary>
    private static readonly TimeSpan FilingBundleSendTime = TimeSpan.FromHours(1);

    private const string NameReportNotes =
        "Optional body: `recipient`, who the copy is for; `sections` must be absent or empty (the name record has no optional " +
        "sections). Needs records.print and name.read. Where the agency's screens show pseudonyms, a victim with a pseudonym in " +
        "force (or a record merged into one) is printed without their name, identifiers or record number. The print is logged " +
        "under the output number it carries.";

    private const string ExportNotes =
        "Optional body: the list's filters and sort. Needs records.export and the list's read permission. Every matching row " +
        "is exported, with only the columns the list shows; rows for a person under the agency's adult criminal age are " +
        "withheld and counted in a note. A filter matching more rows than the agency's ExportMaxRows is a 422 `refused`, " +
        "and the refusal is logged. The file ends with the agency's marking and the output number it is logged under.";

    public static RouteGroupBuilder MapOutputApi(this RouteGroupBuilder api)
    {
        const string tag = "Prints and exports";

        Report(api.MapPost("/incidents/{id:guid}/report", (Guid id, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintIncidentReportCommand(id, null, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the incident's report (PDF)");
        Report(api.MapPost("/incidents/by-number/{recordNumber:long}/report", (long recordNumber, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintIncidentReportCommand(null, recordNumber, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the incident's report (PDF), by its record number");
        Report(api.MapPost("/arrests/{id:guid}/report", (Guid id, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintArrestReportCommand(id, null, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the arrest's report (PDF)");
        Report(api.MapPost("/arrests/by-number/{recordNumber:long}/report", (long recordNumber, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintArrestReportCommand(null, recordNumber, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the arrest's report (PDF), by its record number");
        Report(api.MapPost("/cases/{caseId:guid}/report", (Guid caseId, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintCaseReportCommand(caseId, null, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the case's report (PDF)");
        Report(api.MapPost("/incidents/by-number/{recordNumber:long}/case/report", (long recordNumber, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintCaseReportCommand(null, recordNumber, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the report of the case on an incident (PDF), by the incident's record number");

        // The name record (classic retirement B10: the classic page was printed by the browser). It has no optional sections.
        Report(api.MapPost("/names/{id:guid}/report", (Guid id, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintNameReportCommand(id, null, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the name record (PDF)")
            .WithDescription(NameReportNotes);
        Report(api.MapPost("/names/by-number/{recordNumber:long}/report", (long recordNumber, PrintReportRequest? body, ISender sender, CancellationToken ct) =>
                PdfAsync(sender, new PrintNameReportCommand(null, recordNumber, body?.Sections, body?.Recipient), ct)), tag)
            .WithSummary("Print the name record (PDF), by its record number")
            .WithDescription(NameReportNotes);

        // The filing packet (1.7, the classic /cases/filings/{id}/packet page): the export command the page and
        // POST /filings/{filingId}/packet send, drawn as the page draws it.
        api.MapPost("/filings/{filingId:guid}/packet/pdf", (Guid filingId, FilingPacketRequest? body, ISender sender, CancellationToken ct) =>
                FilingPacketPdfAsync(sender, new ExportFilingPacketCommand(filingId, body?.DisclosureNumber), ct))
            .WithTags(tag)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("Print the filing packet (PDF): what a disclosure sent the prosecutor, or a draft's preview")
            .WithDescription("Optional body: `disclosureNumber`, the disclosure whose packet to print, as it was stored when " +
                "sent; without it, on a draft, a preview built from the record now and stamped as not sent. Needs case.work as " +
                "the case's primary investigator or a supervisor, and, for a preview, the reads the packet carries (case, names, " +
                "locations, records). It lists the files on the report and the case, and holds none of them (packet/bundle sends them). " +
                "Each print is logged on the filing, as the JSON export is.");

        // The same packet with the files its disclosure sent (roadmap 1.8, D26).
        api.MapPost("/filings/{filingId:guid}/packet/bundle", (Guid filingId, FilingPacketBundleRequest body, ISender sender, HttpContext http, CancellationToken ct) =>
                FilingPacketBundleAsync(sender, new ExportFilingPacketBundleCommand(filingId, body.DisclosureNumber), http, ct))
            .RequireRateLimiting(FilingBundleConcurrencyPolicy)
            .WithTags(tag)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Zip)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .WithSummary("Download the filing packet with its files (ZIP): what a disclosure sent the prosecutor")
            .WithDescription("Body: `disclosureNumber`, the disclosure. The ZIP holds the packet's PDF, each file that disclosure sent (new, or " +
                "changed since it was sent) named by its reference (INC-A3.pdf, CASE-A1.docx), and manifest.csv with each file's reference, " +
                "type, title, size and SHA-256. Needs what printing the packet needs, and records.read. It holds the files you could " +
                "download one by one: one that may name a protected victim is listed as withheld and left out unless you hold " +
                "records.pseudonym over the report, one removed since unless you hold records.delete, and the manifest says why. Every file " +
                "is checked against its SHA-256 first: one that fails refuses the whole download (500 attachment-integrity). A draft has " +
                "sent nothing (422). One download at a time for each user, and a few for the server (429 download-busy). Each is " +
                "logged on the filing, as a print is.");

        Export(api.MapPost("/incidents/export", (IncidentListParameters? body, ISender sender, CancellationToken ct) =>
                CsvAsync(sender, new ExportIncidentListCommand(ToQuery(body ?? new IncidentListParameters())), ct)), tag)
            .WithSummary("Export the incidents list, as filtered and sorted, to CSV")
            .WithDescription(ExportNotes + " `page` and `pageSize` are ignored.");
        Export(api.MapPost("/arrests/export", (ArrestExportRequest? body, ISender sender, CancellationToken ct) =>
                CsvAsync(sender, new ExportArrestListCommand((body ?? new ArrestExportRequest()).ToQuery()), ct)), tag)
            .WithSummary("Export the arrests list, as filtered and sorted, to CSV")
            .WithDescription(ExportNotes);
        Export(api.MapPost("/citations/export", (CitationExportRequest? body, ISender sender, CancellationToken ct) =>
                CsvAsync(sender, new ExportCitationListCommand((body ?? new CitationExportRequest()).ToQuery()), ct)), tag)
            .WithSummary("Export the citations list, as filtered and sorted, to CSV")
            .WithDescription(ExportNotes);
        Export(api.MapPost("/names/export", (NameListParameters? body, ISender sender, CancellationToken ct) =>
                CsvAsync(sender, new ExportNameListCommand(ToQuery(body ?? new NameListParameters())), ct)), tag)
            .WithSummary("Export the names list, as filtered and sorted, to CSV")
            .WithDescription("The names list's filters; like the list endpoint, no licence-number filter. No SSN or licence number is exported. " +
                ExportNotes + " `page` and `pageSize` are ignored.");
        Export(api.MapPost("/locations/export", (LocationSearchRequest? body, ISender sender, CancellationToken ct) =>
                // The page is ignored: an export reads every page.
                CsvAsync(sender, new ExportLocationListCommand((body ?? new()).ToQuery() with { PageNumber = 1, PageSize = ListPaging.DefaultPageSize }), ct)), tag)
            .WithSummary("Export the locations list, as filtered and sorted, to CSV")
            .WithDescription(ExportNotes + " `page` and `pageSize` are ignored.");
        Export(api.MapPost("/cases/export", (CaseExportRequest? body, ISender sender, CancellationToken ct) =>
                CsvAsync(sender, new ExportCaseListCommand((body ?? new CaseExportRequest()).ToQuery()), ct)), tag)
            .WithSummary("Export a case queue to CSV")
            .WithDescription("`queue` is a number: 0 Mine, 1 Unassigned, 2 Open (the default), 3 Stalled, 4 Overdue, 5 Suspended, " +
                "6 Closed, 8 Screening, 9 Approvals, 10 Filing (7, all, is not offered: the page lists the tabs). " +
                "At most 500 cases, as the queue shows them. " + ExportNotes);

        // A report's result, the daily activity report or a custom report (roadmap 1.21, D32; 1.28): the export command
        // reruns it for the reader.
        api.MapPost("/reports/export", (ReportExportRequest body, ISender sender, CancellationToken ct) => ReportFileAsync(sender, body, ct))
            .WithTags(tag)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf, Csv)
            .WithSummary("Print or export a report: a standard report's figures, the daily activity report, or a custom report (PDF or CSV)")
            .WithDescription("`report` names one report: `standardKey` (a standard report's key, or `daily-activity`), `savedReportId` " +
                "(a saved report shared with you) or `definition` (a custom report's definition, as `POST /reports/run` takes it; needs " +
                "reports.build). `format` is Csv or Pdf. A standard or custom report takes `parameters`, as its run does (a custom " +
                "report only the period and the comparison); the daily activity report takes `date` (an agency-local date) " +
                "or `from` and `to` (a window of up to 24 hours, as wall-clock times in the agency's zone, 2026-11-30T22:00), else " +
                "yesterday. Needs reports.run and the report's reads, and records.print for a PDF of figures or of the daily activity " +
                "report, or records.export for a CSV and for a custom report's list of records in either format " +
                "(403 report-needs-permission). The report runs again for you, so the file counts and lists only what you may open. " +
                "A file of figures (a standard report's, or a custom report's table or chart) names no record. A file that lists " +
                "records withholds every row of a juvenile's record (a record restricted as juvenile, a case whose incident is, or an " +
                "arrest or citation of a person under the agency's adult criminal age at the time, by any known date of birth or the " +
                "age on its NIBRS arrestee segment), whatever you may open, and counts " +
                "them: the daily activity CSV (its PDF marks them JUVENILE), and a custom report's list of records as a CSV or a PDF, " +
                "which also withholds a victim's row when the victim was under the larger of that age and the state's child victim age, " +
                "by any known date of birth, the age on the NIBRS victim segment or an age estimated for them (an age entered as a " +
                "range by its youngest). A saved report not shared with you is a 404. " +
                "A file over the agency's ExportMaxRows is a 422 `refused`, and the refusal is logged. Every PDF page carries the " +
                "output number it is logged under and the agency's marking, and the PDF ends with how the report counts; the CSV ends " +
                "with all three. 503 report-facts-building and 422 report-too-large as the run.");

        return api;
    }

    private static async Task<IResult> ReportFileAsync(ISender sender, ReportExportRequest body, CancellationToken ct)
    {
        if (body.ToCommand(out var refused) is not { } command)
            return refused!;
        var export = await sender.Send(command, ct);
        return export.Document is { } document
            ? TypedResults.File(new ReportPdfDocument(document).GeneratePdf(), Pdf, document.FileName)
            : TypedResults.File(export.Content!, Csv, export.FileName);
    }

    private static RouteHandlerBuilder Report(RouteHandlerBuilder route, string tag) => route
        .WithTags(tag)
        .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
        .WithDescription("Optional body: `sections`, the section codes to print (null for the agency's defaults, empty for the front " +
            "page only), and `recipient`, who the copy is for. Needs records.print and the record's read permission; a section " +
            "you may not read is left out and named on the front page. An incident's property section gives the evidence tag and status of " +
            "each item that you may see in evidence (evidence.read). The print is logged under the output number it carries.");

    private static RouteHandlerBuilder Export(RouteHandlerBuilder route, string tag) => route
        .WithTags(tag)
        .Produces(StatusCodes.Status200OK, typeof(IFormFile), Csv);

    private static async Task<IResult> PdfAsync(ISender sender, IRequest<RecordReport> command, CancellationToken ct)
    {
        var report = await sender.Send(command, ct);
        var pdf = new RecordReportPdfDocument(report).GeneratePdf();
        return TypedResults.File(pdf, Pdf, report.FileName);
    }

    private static async Task<IResult> FilingPacketPdfAsync(ISender sender, ExportFilingPacketCommand command, CancellationToken ct)
    {
        var packet = await sender.Send(command, ct);
        var pdf = new FilingPacketPdfDocument(packet).GeneratePdf();
        return TypedResults.File(pdf, Pdf, FilingPacketPdfDocument.FileNameOf(packet));
    }

    /// <summary>The ZIP, with the headers a served attachment has (roadmap 1.8, D17). Its temporary file is gone once it is sent, or the client is.</summary>
    private static async Task<IResult> FilingPacketBundleAsync(
        ISender sender, ExportFilingPacketBundleCommand command, HttpContext http, CancellationToken ct)
    {
        await using var bundle = await sender.Send(command, ct);
        AttachmentApiEndpoints.SetFileHeaders(http.Response, Zip, bundle.Length, bundle.FileName);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(FilingBundleSendTime);
        try
        {
            await bundle.Content.CopyToAsync(http.Response.Body, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Cut off, so the client is left with a failed download, never part of a ZIP that looks whole.
            http.Abort();
        }
        return Results.Empty;
    }

    /// <summary>
    /// The rate limiter policy <see cref="FilingBundleConcurrencyPolicy"/>: a second of one user's, or one past
    /// <see cref="FilingBundlesAtOnce"/> of everyone's, is refused at once (no queue) with <c>download-busy</c>.
    /// </summary>
    internal sealed class FilingBundleLimiterPolicy : IRateLimiterPolicy<string>
    {
        private readonly ConcurrencyLimiter _host = new(new ConcurrencyLimiterOptions { PermitLimit = FilingBundlesAtOnce, QueueLimit = 0 });

        /// <summary>The options' answer (<see cref="RecordsApi.RateLimitRefusal"/>), by the policy's name.</summary>
        public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null;

        public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
            RateLimitPartition.Get(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
                _ => RateLimiter.CreateChained(
                    new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 }), _host));
    }

    private static async Task<IResult> CsvAsync(ISender sender, IRequest<CsvExport> command, CancellationToken ct)
    {
        var export = await sender.Send(command, ct);
        return TypedResults.File(export.Content, Csv, export.FileName);
    }

    // The list endpoints' own mapping, with the page ignored: an export reads every page.
    private static GetIncidentsPageQuery ToQuery(IncidentListParameters p) => new(
        new IncidentListFilter(p.IncidentNum, p.Status, p.CreatedFrom, p.CreatedTo),
        p.Sort ?? IncidentListSortFields.Created, p.Descending ?? true);

    private static GetNamesPageQuery ToQuery(NameListParameters p) => new(
        p.ToCriteria(), p.Sort ?? NameListSortFields.RecordNumber, p.Descending ?? true);

    internal static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>Which packet to download with its files (roadmap 1.8, D26).</summary>
/// <param name="DisclosureNumber">The disclosure: 1 went with the filing, 2 and up are supplemental.</param>
public sealed record FilingPacketBundleRequest([property: JsonRequired] int DisclosureNumber);

/// <summary>The body of <c>POST /reports/export</c> (roadmap 1.21, D32; 1.28).</summary>
/// <param name="Report">The report: a standard report's key (<c>standardKey</c>) or <c>daily-activity</c>, a saved report (<c>savedReportId</c>), or a custom report's <c>definition</c>.</param>
/// <param name="Format">Csv or Pdf; required, so a body without one is refused rather than taken for a CSV.</param>
/// <param name="Parameters">A standard report's run, as <c>POST /reports/standard/{key}/run</c> takes it, or a custom report's, as <c>POST /reports/run</c> takes it.</param>
/// <param name="Date">The daily activity report's agency-local date; with neither this nor a window, yesterday.</param>
/// <param name="From">The daily activity report's window start, a wall-clock time in the agency's zone (2026-11-30T22:00).</param>
/// <param name="To">The window's end, not included, at most 24 hours after its start.</param>
public sealed record ReportExportRequest(
    ReportReference Report,
    [property: JsonRequired] ReportFileFormat Format,
    ReportParameters? Parameters = null,
    DateOnly? Date = null,
    string? From = null,
    string? To = null)
{
    /// <summary>
    /// The export command, with the window's ends read as the daily activity endpoint reads them: wall-clock times in the
    /// agency's zone, an offset or <c>Z</c> refused rather than moved into another zone.
    /// </summary>
    public ExportReportResultCommand? ToCommand(out IResult? refused)
    {
        DailyActivityWindow? window = null;
        refused = null;
        if (Date is not null || !string.IsNullOrWhiteSpace(From) || !string.IsNullOrWhiteSpace(To))
        {
            if (new ReportApiEndpoints.DailyActivityParameters(Date, From, To).ToQuery(out refused) is not { } query)
                return null;
            window = new DailyActivityWindow(query.Date, query.From, query.To);
        }
        return new ExportReportResultCommand(Report, Format, Parameters, window);
    }
}

/// <summary>What to print. Both optional.</summary>
/// <param name="Sections">Section codes, in any order (they print in the report's). Null for the agency's default sections; empty for the front page only. Incident: persons, offenses, property, narratives, links, case. Arrest: photo, charges, incidents, narratives. Case: screening, activities, tasks, filings.</param>
/// <param name="Recipient">Who the copy is for, printed on it and logged (at most 120 characters).</param>
public sealed record PrintReportRequest(IReadOnlyList<string>? Sections = null, string? Recipient = null);

/// <summary>The Arrests list's filters and sort. Every one is optional.</summary>
/// <param name="ArrestedFrom">Arrested on or after this date (<c>2026-01-01</c>).</param>
/// <param name="ArrestedTo">Arrested on or before this date.</param>
/// <param name="Sort">One of <see cref="ArrestListSortFields"/>; the record number by default.</param>
/// <param name="StopDataMissing">True for those from a motor vehicle stop with no stop data recorded only.</param>
/// <param name="TrackingMissing">True for those that lack the state tracking number their charges need only.</param>
/// <param name="MagistrateDue">True for those of a person still held whom no magistrate has seen, near the agency's limit or past it, only.</param>
/// <param name="PastCustodyLimit">True for those of a person still held past the magistrate limit, a release limit or, for a juvenile, the
/// processing office's only.</param>
/// <param name="JuvenileDue">True for those of a juvenile whose processing office time, parent notice or referral is due or late only.</param>
public sealed record ArrestExportRequest(
    string? SuspectContains = null,
    DateOnly? ArrestedFrom = null,
    DateOnly? ArrestedTo = null,
    string? Status = null,
    string? Sort = null,
    bool? Descending = null,
    bool? StopDataMissing = null,
    bool? TrackingMissing = null,
    bool? MagistrateDue = null,
    bool? PastCustodyLimit = null,
    bool? JuvenileDue = null)
{
    public GetArrestsPageQuery ToQuery() => new(
        OutputApiEndpoints.Blank(SuspectContains), ArrestedFrom?.ToDateTime(TimeOnly.MinValue), ArrestedTo?.ToDateTime(TimeOnly.MinValue),
        OutputApiEndpoints.Blank(Status), Sort ?? ArrestListSortFields.RecordNumber, Descending ?? true,
        StopDataMissing: StopDataMissing ?? false, TrackingMissing: TrackingMissing ?? false,
        MagistrateDue: MagistrateDue ?? false, PastCustodyLimit: PastCustodyLimit ?? false, JuvenileDue: JuvenileDue ?? false);
}

/// <summary>The Citations list's filters and sort. Every one is optional.</summary>
/// <param name="IssuedFrom">Issued on or after this date (<c>2026-01-01</c>).</param>
/// <param name="IssuedTo">Issued on or before this date.</param>
/// <param name="IsIssued">True for issued citations only, false for pending ones only.</param>
/// <param name="NeedsCorrection">True for the citations waiting on a correction only.</param>
/// <param name="Sort">One of <see cref="CitationListSortFields"/>; the record number by default.</param>
/// <param name="CitationNumber">Contained in the citation number, as the list's search (1.25 PR 11a), so the export is the
/// list that was shown.</param>
/// <param name="StopDataMissing">True for those from a motor vehicle stop with no stop data recorded only.</param>
public sealed record CitationExportRequest(
    string? DescriptionContains = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    bool? IsIssued = null,
    bool? NeedsCorrection = null,
    string? Sort = null,
    bool? Descending = null,
    string? CitationNumber = null,
    bool? StopDataMissing = null)
{
    public GetCitationsPageQuery ToQuery() => new(
        OutputApiEndpoints.Blank(DescriptionContains), IssuedFrom?.ToDateTime(TimeOnly.MinValue), IssuedTo?.ToDateTime(TimeOnly.MinValue),
        IsIssued, Sort ?? CitationListSortFields.RecordNumber, Descending ?? true, NeedsCorrection: NeedsCorrection ?? false,
        CitationNumber: OutputApiEndpoints.Blank(CitationNumber), StopDataMissing: StopDataMissing ?? false);
}

/// <summary>A case queue and its search, as the Cases page lists them.</summary>
/// <param name="Queue">One of <see cref="CaseQueue"/> (Mine, Unassigned, Open, Stalled, ...); Open by default.</param>
/// <param name="InvestigatorUserId">Only this investigator's cases, in whichever queue.</param>
/// <param name="Search">The Cases page's search text.</param>
public sealed record CaseExportRequest(CaseQueue? Queue = null, Guid? InvestigatorUserId = null, string? Search = null)
{
    public GetCasesQuery ToQuery() => new(Queue ?? CaseQueue.Open, InvestigatorUserId, OutputApiEndpoints.Blank(Search));
}
