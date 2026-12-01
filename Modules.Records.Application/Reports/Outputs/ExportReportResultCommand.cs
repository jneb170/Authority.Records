using System.Globalization;
using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>The file a report is exported to (D32).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportFileFormat>))]
public enum ReportFileFormat
{
    /// <summary>A CSV file: records in bulk, so it needs <c>records.export</c>.</summary>
    Csv,

    /// <summary>A PDF to print: it needs <c>records.print</c>.</summary>
    Pdf,
}

/// <summary>The daily activity report's day or shift, as <see cref="GetDailyActivityQuery"/> takes it.</summary>
/// <param name="Date">An agency-local date; with neither this nor a window, yesterday.</param>
/// <param name="From">The window's start, a wall-clock time in the agency's zone.</param>
/// <param name="To">The window's end (not included), at most 24 hours after its start.</param>
public sealed record DailyActivityWindow(DateOnly? Date = null, DateTime? From = null, DateTime? To = null);

/// <summary>
/// Prints or exports a report through 1.7 (roadmap 1.21, D32): a standard report's result, or the daily activity report, as
/// a PDF or a CSV. The report is run again for the reader, through the request the screen sends (its own permission,
/// validation and visibility), so a file never holds more than the reader may see. Then:
/// <list type="bullet">
/// <item>the file's own permission, beside <c>reports.run</c>: <c>records.print</c> for a PDF, <c>records.export</c> for a
/// CSV (refused as <c>report-needs-permission</c>, before anything is logged);</item>
/// <item>a CSV of the daily activity report withholds every row of a juvenile's record whatever the exporter holds, and
/// counts them (D12); its PDF marks them <c>JUVENILE</c> (D15). A standard report's file is aggregate and counts juveniles
/// under visibility, as the screen does;</item>
/// <item>a file over the agency's <c>ExportMaxRows</c> is refused, and the refusal logged, as 1.7 does;</item>
/// <item>the output is logged (<see cref="RecordOutputs.ReportResult"/> or <see cref="RecordOutputs.DailyActivity"/>, kind
/// Export) under the number every page or the file's end carries, with the filter in words built here.</item>
/// </list>
/// Audited as an Export: the daily activity report names every record its file holds; a standard report's names none.
/// </summary>
/// <param name="Report">The report: a standard report's key, or <c>daily-activity</c>. A saved report or a definition is refused until a builder report's files are added.</param>
/// <param name="Parameters">A standard report's run, as <see cref="RunStandardReportQuery"/> takes it; null for daily activity.</param>
/// <param name="Window">The daily activity report's day or shift; null for yesterday, and for a standard report.</param>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Export)]
public sealed record ExportReportResultCommand(
    ReportReference Report,
    ReportFileFormat Format,
    ReportParameters? Parameters = null,
    DailyActivityWindow? Window = null) : IRequest<ReportExport>;

/// <summary>
/// A report's file, logged under its output number: a CSV's bytes, or a PDF's print model, which the UI draws
/// (<c>ReportPdfDocument</c>). It names the records the file holds for its audit row: none for a standard report's figures.
/// </summary>
/// <param name="Content">A CSV's bytes; null for a PDF.</param>
/// <param name="Document">A PDF's print model; null for a CSV.</param>
/// <param name="RowCount">The rows the file holds: a CSV's lines of data, or the printed rows.</param>
/// <param name="WithheldCount">Rows of a juvenile's record withheld from a CSV (D12).</param>
public sealed record ReportExport(
    ReportFileFormat Format,
    string FileName,
    string OutputNumber,
    byte[]? Content,
    ReportDocument? Document,
    int RowCount,
    int WithheldCount,
    IReadOnlyList<AuditSubject> Records) : IAuditSubjects
{
    public const string CsvContentType = CsvExport.ContentType;

    public IEnumerable<AuditSubject> GetAuditSubjects() => Records;
}

public sealed class ExportReportResultCommandValidator : AbstractValidator<ExportReportResultCommand>
{
    public ExportReportResultCommandValidator()
    {
        RuleFor(x => x.Report).NotNull();
        // A builder report (1.28) names a saved report or carries a definition; its files, with D12's withholding for a
        // row-level one, are not built yet, so it is refused here rather than read as a standard key that is missing.
        RuleFor(x => x.Report)
            .Must(r => r.SavedReportId is null && r.Definition is null)
            .When(x => x.Report is not null)
            .WithMessage("A custom report's PDF and CSV are not built yet: export a standard report or the daily activity report.");
        RuleFor(x => x.Report.StandardKey)
            .Must(key => key == StandardReports.DailyActivity || StandardReports.Find(key) is not null)
            .When(x => x.Report is not null && x.Report.SavedReportId is null && x.Report.Definition is null)
            .WithMessage($"Choose a report: {StandardReports.DailyActivity}, {string.Join(", ", StandardReports.All.Select(r => r.Key))}.");
        RuleFor(x => x.Format).IsInEnum();

        When(x => x.Report is not null && x.Report.StandardKey == StandardReports.DailyActivity, () =>
        {
            RuleFor(x => x.Parameters).Null().WithMessage("The daily activity report takes a date or a window, not a standard report's parameters.");
            // Named as the daily report names them (Date, From, To): the fields of the export's body and of
            // GET /reports/daily-activity, so a window is refused under the same names whichever check refuses it.
            RuleFor(x => x.Window!).Custom((window, context) =>
            {
                var checks = new GetDailyActivityQueryValidator().Validate(new GetDailyActivityQuery(window.Date, window.From, window.To));
                foreach (var failure in checks.Errors)
                    context.AddFailure(failure.PropertyName, failure.ErrorMessage);
            }).When(x => x.Window is not null);
        });

        When(x => x.Report is not null && StandardReports.Find(x.Report.StandardKey) is not null, () =>
        {
            RuleFor(x => x.Window).Null().OverridePropertyName(nameof(DailyActivityWindow.Date))
                .WithMessage("A date or a window is for the daily activity report only.");
            RuleFor(x => x.Parameters).NotNull().SetValidator(new ReportParametersValidator()!);
            StandardReportRuns.AddChoiceRules(this, x => x.Report?.StandardKey ?? "", x => x.Parameters!);
        });
    }
}

public sealed class ExportReportResultHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<ExportReportResultCommand, ReportExport>
{
    public async Task<ReportExport> Handle(ExportReportResultCommand request, CancellationToken cancellationToken)
    {
        // D32: the file's own permission sits beside reports.run, checked before the report runs or anything is logged.
        var permission = request.Format == ReportFileFormat.Csv ? Permissions.RecordsExport : Permissions.RecordsPrint;
        if (!currentUser.HasPermission(permission))
            throw ReportRefusal.Needs(modules, tenant.GetAgencyId(), permission);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);

        return request.Report.StandardKey == StandardReports.DailyActivity
            ? await DailyActivityAsync(request, printer, cancellationToken)
            : await StandardAsync(request, printer, cancellationToken);
    }

    private async Task<ReportExport> StandardAsync(ExportReportResultCommand request, ReportPrinter printer, CancellationToken cancellationToken)
    {
        var report = StandardReports.Find(request.Report.StandardKey)!;
        var parameters = request.Parameters!;
        // The run the screen sends: its permissions, choices, visibility and limits, and the same evaluation (D1, D10).
        var result = await sender.Send(new RunStandardReportQuery(report.Key, parameters), cancellationToken);
        var description = ReportOutputLayout.Describe(result, report, parameters);
        var prefix = report.Key;

        if (request.Format == ReportFileFormat.Csv)
        {
            var (headers, rows) = ReportOutputLayout.Csv(result, report);
            return await CsvAsync(RecordOutputs.ReportResult, prefix, description, headers, rows, records: [], withheld: 0,
                Trailer(result.Metadata.Title, ReportOutputLayout.About(result, report, parameters, await UnitNamesAsync(parameters, cancellationToken),
                        printer.Time(result.Metadata.AsOfUtc)),
                    result.Metadata.Captions, ReportOutputLayout.Notes(result, csv: true), ReportOutputLayout.NotIncluded(result.Metadata.NotIncluded),
                    ReportOutputLayout.HowCounted(result.Metadata.HowCounted)),
                cancellationToken, ReportOutputLayout.CsvNumericColumns(headers));
        }

        var tables = ReportOutputLayout.Tables(result, report);
        var about = ReportOutputLayout.About(result, report, parameters, await UnitNamesAsync(parameters, cancellationToken),
            printer.Time(result.Metadata.AsOfUtc));
        return await PdfAsync(RecordOutputs.ReportResult, prefix, description, ReportOutputLayout.PrintedRows(result), records: [],
            containsJuvenile: false, printer, header => new ReportDocument(
                header, result.Metadata.Title, about, result.Metadata.Captions, ReportOutputLayout.Notes(result),
                ReportOutputLayout.NotIncluded(result.Metadata.NotIncluded), tables, ReportOutputLayout.HowCounted(result.Metadata.HowCounted),
                ReportOutputLayout.Wide(tables), FileName(prefix, header.OutputNumber, "pdf")),
            cancellationToken);
    }

    private async Task<ReportExport> DailyActivityAsync(ExportReportResultCommand request, ReportPrinter printer, CancellationToken cancellationToken)
    {
        var window = request.Window ?? new DailyActivityWindow();
        var report = await sender.Send(new GetDailyActivityQuery(window.Date, window.From, window.To), cancellationToken);
        var juveniles = await DailyActivityJuveniles.DecideAsync(db, tenant.GetAgencyId(), report, printer.Zone, printer.AdultCriminalAge, cancellationToken);
        // D15: an address only for a reader of locations; for anyone else the column is left out and named.
        var withAddresses = db.Access.CanReadLocations;
        var notIncluded = ReportOutputLayout.NotIncluded(report.NotIncluded).ToList();
        if (!withAddresses && report.Incidents is not null)
            notIncluded.Add($"Addresses (needs {Permissions.LocationRead})");
        var description = ReportOutputLayout.Describe(report);
        var about = DailyAbout(report, printer);
        var howCounted = ReportOutputLayout.HowCounted(report.HowCounted);
        const string prefix = StandardReports.DailyActivity;

        if (request.Format == ReportFileFormat.Csv)
        {
            var (headers, rows) = ReportOutputLayout.DailyCsv(report, juveniles, withAddresses, printer.Zone);
            // D12: a juvenile's row is withheld from the file whatever the exporter holds, and counted.
            var kept = rows.Where(r => !r.Juvenile).ToList();
            var withheld = rows.Count - kept.Count;
            var notes = ReportOutputLayout.DailyNotes(report).ToList();
            if (withheld > 0)
                notes.Add($"{withheld.ToString("#,##0", CultureInfo.InvariantCulture)} {(withheld == 1 ? "row" : "rows")} of a juvenile's record withheld from this file: a person under {printer.AdultCriminalAge} at the time by any known date of birth, or a record restricted as juvenile.");
            return await CsvAsync(RecordOutputs.DailyActivity, prefix, description, headers, kept.Select(r => r.Cells).ToList(),
                kept.Select(r => r.Record).Distinct().ToList(), withheld,
                Trailer("Daily activity", about, report.Captions, notes, notIncluded, howCounted), cancellationToken);
        }

        var tables = ReportOutputLayout.DailyTables(report, juveniles, withAddresses, printer.Time);
        // The PDF lists every record shown, juveniles marked rather than withheld (D15), and names them all (D31).
        // A case opened and closed in the window is two rows and one record: named once.
        var records = (report.Incidents ?? []).Select(i => OutputRecord.Incident(i.IncidentId, i.RecordNumber))
            .Concat((report.Arrests ?? []).Select(a => OutputRecord.Arrest(a.ArrestId, a.RecordNumber)))
            .Concat((report.Citations ?? []).Select(c => OutputRecord.Citation(c.CitationId, c.RecordNumber)))
            .Concat((report.Cases ?? []).Select(k => OutputRecord.Case(k.CaseId, k.IncidentRecordNumber)))
            .Distinct()
            .ToList();
        return await PdfAsync(RecordOutputs.DailyActivity, prefix, description, tables.Sum(t => t.Rows.Count), records,
            containsJuvenile: juveniles.Any, printer, header => new ReportDocument(
                header, "Daily activity", about, report.Captions, ReportOutputLayout.DailyNotes(report), notIncluded, tables, howCounted,
                ReportOutputLayout.Wide(tables), FileName(prefix, header.OutputNumber, "pdf")),
            cancellationToken);
    }

    private static List<ReportDocumentField> DailyAbout(DailyActivityDto report, ReportPrinter printer)
    {
        var about = new List<ReportDocumentField> { new("Report", $"Daily activity (version {DailyActivity.Version})") };
        if (report.Date is { } date)
            about.Add(new("Date", ReportOutputLayout.PrintDate(date)));
        else
            about.Add(new("Shift", $"{printer.WallClock(report.From!.Value, null)} to {printer.WallClock(report.To!.Value, null)}"));
        about.Add(new("Figures as of", printer.Time(report.AsOfUtc)));
        return about;
    }

    /// <summary>
    /// Logs and writes a CSV (1.7): reserves its number, refuses (and logs the refusal) over the agency's row cap, and ends
    /// the file with what ran, how it counts, and the output number with the agency's marking.
    /// </summary>
    private async Task<ReportExport> CsvAsync(
        string outputType, string prefix, string description, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows,
        IReadOnlyList<OutputRecord> records, int withheld, IReadOnlyList<string> trailer, CancellationToken cancellationToken,
        IReadOnlySet<int>? numericColumns = null)
    {
        var (log, reservation, marking) = await ReserveAsync(outputType, RecordOutputs.Csv, description, rows.Count + withheld, cancellationToken);
        var content = Csv.Write(headers, rows, [.. trailer, $"Output {reservation.DisplayNumber}. {marking}"], numericColumns);
        log.AddExport(reservation, outputType, RecordOutputs.Csv, description, rows.Count, withheld);
        await db.SaveChangesAsync(cancellationToken);
        return new ReportExport(ReportFileFormat.Csv, FileName(prefix, reservation.DisplayNumber, "csv"), reservation.DisplayNumber, content,
            null, rows.Count, withheld, records.Select(r => r.Subject).ToList());
    }

    /// <summary>Logs a PDF (1.7) and builds its print model with the header that carries its number.</summary>
    private async Task<ReportExport> PdfAsync(
        string outputType, string prefix, string description, int rowCount, IReadOnlyList<OutputRecord> records, bool containsJuvenile,
        ReportPrinter printer, Func<ReportHeader, ReportDocument> build, CancellationToken cancellationToken)
    {
        var (log, reservation, _) = await ReserveAsync(outputType, RecordOutputs.Pdf, description, rowCount, cancellationToken);
        log.AddExport(reservation, outputType, RecordOutputs.Pdf, description, rowCount, withheldCount: 0);
        await db.SaveChangesAsync(cancellationToken);
        var header = await printer.HeaderAsync(reservation, recipient: null, containsJuvenile, cancellationToken);
        var document = build(header);
        return new ReportExport(ReportFileFormat.Pdf, document.FileName, reservation.DisplayNumber, null, document, rowCount, 0,
            records.Select(r => r.Subject).ToList());
    }

    /// <summary>
    /// Reserves the output's number, and refuses a file over the agency's <c>ExportMaxRows</c>, logging the refusal first,
    /// as 1.7 does: a cap that refuses, never one that cuts (D34).
    /// </summary>
    private async Task<(RecordOutputLog Log, RecordOutputLog.Reservation Reservation, string Marking)> ReserveAsync(
        string outputType, string format, string description, int rows, CancellationToken cancellationToken)
    {
        var (limit, marking) = await PrintSettings.ExportSettingsAsync(db, tenant.GetAgencyId(), cancellationToken);
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        if (rows > limit)
        {
            log.AddRefusedExport(reservation, outputType, format, description, rows);
            await db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"This report's file would have {rows:N0} rows, more than the {limit:N0} your agency allows in one export. Narrow the period or the filters and export again."));
        }
        return (log, reservation, marking);
    }

    /// <summary>The lines a CSV ends with: the report, what ran, its captions and notes, what was left out, and how it counts.</summary>
    private static IReadOnlyList<string> Trailer(
        string title, IReadOnlyList<ReportDocumentField> about, IReadOnlyList<string> captions, IReadOnlyList<string> notes,
        IReadOnlyList<string> notIncluded, IReadOnlyList<ReportDocumentCounting> howCounted)
    {
        var lines = new List<string> { title };
        lines.AddRange(about.Select(a => $"{a.Label}: {a.Value}"));
        lines.AddRange(captions);
        lines.AddRange(notes);
        if (notIncluded.Count > 0)
            lines.Add($"Not included: {string.Join("; ", notIncluded)}.");
        lines.AddRange(howCounted.Select(h => $"How this is counted, {h.Measure}: {h.Text}"));
        return lines;
    }

    /// <summary>The units a run was narrowed to, by name, in the agency (the run has already refused any other).</summary>
    private async Task<IReadOnlyList<string>> UnitNamesAsync(ReportParameters parameters, CancellationToken cancellationToken)
    {
        var ids = parameters.OwningUnitIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];
        var agencyId = tenant.GetAgencyId();
        return await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == agencyId && ids.Contains(u.Id))
            .OrderBy(u => u.Name)
            .Select(u => u.Name)
            .ToListAsync(cancellationToken);
    }

    private static string FileName(string prefix, string outputNumber, string extension) => $"{prefix}-{outputNumber}.{extension}";
}
