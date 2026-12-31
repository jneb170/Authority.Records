using System.Globalization;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// Prints the lookup log (roadmap 1G.1, D18): the lookups of <see cref="GetLookupLogQuery"/> for the same choices, all of them, without what was asked unless that is chosen. A copy
/// withholds more than the screen, whoever makes it: a lookup run for a sealed record or a child's reads "a restricted record", and one that may tell a victim's name behind a
/// pseudonym is withheld from everybody (<see cref="LookupLogUse.Copy"/>).
/// </summary>
/// <param name="IncludeAsked">What was asked is on the paper too.</param>
/// <param name="Recipient">Who the copy is for, printed on the first page and logged.</param>
/// <remarks><c>lookup.audit</c> is "see and print": an auditor holds no <c>records.print</c>.</remarks>
[RequiresPermission(Permissions.LookupAudit)]
[Audited(AuditKind.Print)]
public sealed record PrintLookupLogCommand(
    Guid? AskedByUserId = null, LookupKind? Kind = null, LookupOutcome? Outcome = null, DateOnly? From = null, DateOnly? To = null, LookupLogFind? Find = null,
    bool IncludeAsked = false, string? Recipient = null) : IRequest<RecordReport>, ILookupLogFilter, IAuditSubjectSource
{
    /// <summary>The request names none; the row names the lookups and records the paper does (<see cref="RecordReport.AlsoNames"/>).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [];
}

public sealed class PrintLookupLogValidator : AbstractValidator<PrintLookupLogCommand>
{
    public PrintLookupLogValidator()
    {
        this.AddLookupLogFilterRules();
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintLookupLogHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyTimeZoneProvider timeZones, ICaseAssigneeDirectory directory, IUserLookupService users,
    IMugshotStorageService storage, IFieldProtector protector, IAuditIdentifierTokenLookup? tokens = null, AuditIdentifierLookupLimiter? limiter = null)
    : IRequestHandler<PrintLookupLogCommand, RecordReport>
{
    public const string TooManyCode = "lookup-log-too-many";

    /// <summary>The most lookups on one paper, however many the agency allows in an export: some hundred pages.</summary>
    public const int MaxLines = 2_000;

    public async Task<RecordReport> Handle(PrintLookupLogCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (exportRows, _) = await PrintSettings.ExportSettingsAsync(db, agencyId, cancellationToken);
        var most = Math.Min(MaxLines, exportRows);
        var reading = new LookupLogReading(db, tenant, user, users, protector, tokens, limiter, LookupLogUse.Copy);
        var read = await reading.AllAsync(request, most, cancellationToken);
        if (read.Count > most)
            throw new DomainException(TooManyCode,
                $"There are more than {most.ToString("N0", CultureInfo.InvariantCulture)} lookups, the most one paper holds. Choose fewer days or one person, and print again.");
        var rows = await reading.ToDtosAsync(read, cancellationToken);

        var printer = new ReportPrinter(db, tenant, user, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var by = request.AskedByUserId is { } person ? (await users.GetDisplayNamesAsync([person], cancellationToken)).GetValueOrDefault(person, LookupLogReading.UnknownUser) : null;
        var asked = new LookupAskedOnCopy(printer.AdultCriminalAge, printer.Zone);
        var sections = Sections(request, by, rows, read, asked, printer);

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.LookupLog, RecordOutputs.Pdf, AuditSubjects.Agency, agencyId, null, [], request.Recipient);
        await db.SaveChangesAsync(cancellationToken);

        var restricted = await NondisclosureMarking.ForRecordsAsync(db, rows.Select(r => r.Record?.Id).OfType<Guid>().Distinct().ToList(), cancellationToken);
        return new RecordReport(
            await printer.HeaderAsync(reservation, request.Recipient, containsJuvenile: false, cancellationToken, restricted: restricted),
            "State and national lookups", "Lookup log", Watermark: null, sections, LookupLogCopies.LeftOut(request, request.IncludeAsked))
        {
            AlsoNames = LookupLogCopies.Named(rows),
        };
    }

    private static List<ReportSection> Sections(
        PrintLookupLogCommand request, string? by, IReadOnlyList<LookupLogRowDto> rows, IReadOnlyList<LookupAsRead> read, LookupAskedOnCopy asked, ReportPrinter printer)
    {
        List<string> headers = ["When", "Who", "Kind", "For", "Run for", "How it ended"];
        List<float> widths = [1.6f, 1.6f, 0.9f, 2.6f, 1.4f, 2.4f];
        if (request.IncludeAsked)
        {
            headers.Add("What was asked");
            widths.Add(2.6f);
        }
        return
        [
            new ReportSection("asked", "What this lists",
            [
                new ReportFields(
                [
                    new ReportField("Days", Days(request)),
                    new ReportField("Person", by ?? "All"),
                    new ReportField("Kind", request.Kind is { } kind ? LookupLabels.Of(kind) : "All"),
                    new ReportField("How it ended", request.Outcome is { } outcome ? LookupLogCopies.Words(outcome) : "All"),
                    new ReportField("Found by", request.Find is { } find ? find.Given().Single().Words : "No identifier"),
                    new ReportField("Lookups", rows.Count.ToString("N0", CultureInfo.InvariantCulture)),
                ]),
                new ReportNote("Who asked the state and national files, when and why. What a source answered is not in the log: \"answered\" says neither that there was a record nor that there was none."),
            ]),
            new ReportSection("lookups", "Lookups, the latest first",
            [
                new ReportTable(headers, rows.Zip(read, (row, r) => (IReadOnlyList<string?>)
                [
                    printer.Time(row.AskedAtUtc), row.AskedBy, LookupLabels.Of(row.Kind), LookupLogCopies.For(row), row.RunFor, LookupLogCopies.HowItEnded(row),
                    .. request.IncludeAsked ? new[] { asked.Words(row, r) } : [],
                ]).ToList(), "No lookups.", widths),
            ]),
        ];
    }

    private static string Days(PrintLookupLogCommand asked) => (asked.From, asked.To) switch
    {
        (null, null) => "All",
        ({ } from, null) => $"From {Day(from)}",
        (null, { } to) => $"To {Day(to)}",
        ({ } from, { } to) => from == to ? Day(from) : $"{Day(from)} to {Day(to)}",
    };

    private static string Day(DateOnly day) => ReportPrinter.Date(day.ToDateTime(TimeOnly.MinValue));
}

/// <summary>Exports the lookup log to a file of comma-separated values (roadmap 1G.1, D18): the same lookups as its print, withheld by the same rules.</summary>
/// <param name="IncludeAsked">What was asked is in the file too.</param>
[RequiresPermission(Permissions.LookupAudit)]
[Audited(AuditKind.Export)]
public sealed record ExportLookupLogCommand(
    Guid? AskedByUserId = null, LookupKind? Kind = null, LookupOutcome? Outcome = null, DateOnly? From = null, DateOnly? To = null, LookupLogFind? Find = null,
    bool IncludeAsked = false) : IRequest<CsvExport>, ILookupLogFilter;

public sealed class ExportLookupLogValidator : AbstractValidator<ExportLookupLogCommand>
{
    public ExportLookupLogValidator() => this.AddLookupLogFilterRules();
}

public sealed class ExportLookupLogHandler(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyTimeZoneProvider timeZones, IUserLookupService users, IFieldProtector protector,
    IAuditIdentifierTokenLookup? tokens = null, AuditIdentifierLookupLimiter? limiter = null)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportLookupLogCommand, CsvExport>
{
    private static readonly IReadOnlyList<string> Headers =
        ["Asked at", "Asked by", "Kind", "Run for record", "Record", "Reason", "Run for", "How it ended", "Sources", "Handed over at"];

    public async Task<CsvExport> Handle(ExportLookupLogCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        await PrepareAsync(cancellationToken);
        var (most, _) = await PrintSettings.ExportSettingsAsync(Db, agencyId, cancellationToken);
        var reading = new LookupLogReading(Db, tenant, user, users, protector, tokens, limiter, LookupLogUse.Copy);
        var read = await reading.AllAsync(request, most, cancellationToken);
        var rows = await reading.ToDtosAsync(read, cancellationToken);
        var asked = read.ToDictionary(r => r.Row.Id);
        var onCopy = new LookupAskedOnCopy(Context.Value.AdultCriminalAge, Context.Value.Zone);

        var shape = new ExportShape<LookupLogRowDto>(
            RecordOutputs.LookupLogList, AuditSubjects.Lookup, "lookup-log", request.IncludeAsked ? [.. Headers, "What was asked"] : Headers,
            r =>
            [
                Time(r.AskedAtUtc), r.AskedBy, LookupLabels.Of(r.Kind), r.Record is { } record ? LookupLogWords.OfRecordType(record.Type) : null,
                r.WithheldWords ?? (r.Record is { } known ? known.Number ?? LookupLogCopies.Gone : null), r.Unreadable ? LookupLogWords.Unreadable : r.Reason, r.RunFor, r.Ended,
                LookupLogCopies.Sources(r), r.HandedOverAtUtc is { } handed ? Time(handed) : null,
                .. request.IncludeAsked ? new[] { onCopy.Words(r, asked[r.Id]) } : [],
            ],
            // By its record where that is told, so that the file says what a court's order asks of a copy that names it.
            r => r.Record is { } record ? new ExportedRecord(record.Type, record.Id, null) : new ExportedRecord(AuditSubjects.Lookup, r.Id, null),
            RowId: r => r.Id);
        var export = await Exporter.ExportAllAsync(shape, rows, Description(request), cancellationToken,
            [
                "Who asked the state and national files, when and why. What a source answered is not in the log: \"answered\" says neither that there was a record nor that there was none.",
                .. LookupLogCopies.LeftOut(request, request.IncludeAsked).Select(l => $"Not included: {l}."),
            ], capped: rows.Count > most);
        // The audit row names every lookup in the file, and every record it names.
        return export with { Records = export.Records.Concat(rows.Select(r => new ExportedRecord(AuditSubjects.Lookup, r.Id, null))).Distinct().ToList() };

        string Time(DateTime utc) => AgencyTimeZone.ToAgencyTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Context.Value.Zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>The choices in words, for the log of outputs: what was searched by is said by its kind alone.</summary>
    private static string Description(ExportLookupLogCommand request) => ExportShapes.Describe(
        ("asked from", request.From?.ToDateTime(TimeOnly.MinValue)), ("asked to", request.To?.ToDateTime(TimeOnly.MinValue)), ("person", request.AskedByUserId),
        ("kind", request.Kind is { } kind ? LookupLabels.Of(kind) : null), ("ended", request.Outcome is { } outcome ? LookupLogCopies.Words(outcome) : null),
        ("found by", request.Find?.Given().Single().Words), ("with what was asked", request.IncludeAsked ? true : null)) + "; latest first";
}

/// <summary>What a copy says of what was asked: not of a person who was a child on the day, as an export of a list says nothing of one (1.7).</summary>
internal sealed class LookupAskedOnCopy(int adultCriminalAge, TimeZoneInfo zone)
{
    public string Words(LookupLogRowDto row, LookupAsRead read) =>
        row.WithheldWords ?? (row.Unreadable ? LookupLogWords.Unreadable
        : read.Text?.Fields is not { } fields ? "Not kept"
        : fields.DateOfBirth is { } born && ExportContext.WasJuvenile(
            [born.ToDateTime(TimeOnly.MinValue)], [AgencyTimeZone.ToAgencyTime(DateTime.SpecifyKind(row.AskedAtUtc, DateTimeKind.Utc), zone)], adultCriminalAge)
            ? $"withheld: a person under {adultCriminalAge.ToString(CultureInfo.InvariantCulture)}"
        : LookupLogWords.Of(fields));
}

/// <summary>What the print and the export of the lookup log have in common.</summary>
internal static class LookupLogCopies
{
    public const string Gone = "not there any more";

    public static string Words(LookupOutcome outcome) => outcome == LookupOutcome.RefusedByUs ? "Refused, not sent" : LookupLogWords.Of(outcome, LookupRefusal.None);

    /// <summary>The record it was run for, or the reason typed.</summary>
    public static string? For(LookupLogRowDto row) =>
        row.WithheldWords ?? (row.Record is { } record ? $"{LookupLogWords.OfRecordType(record.Type)} {record.Number ?? Gone}" : row.Unreadable ? LookupLogWords.Unreadable : row.Reason);

    public static string Sources(LookupLogRowDto row) => string.Join("; ", row.Sources.Select(s => $"{s.Name}: {s.Words}"));

    public static string HowItEnded(LookupLogRowDto row) => row.Sources.Count == 0 ? row.Ended : $"{row.Ended}. {Sources(row)}";

    /// <summary>What the copy leaves out, said whether or not there is any of it.</summary>
    public static IReadOnlyList<string> LeftOut(ILookupLogFilter request, bool includeAsked) =>
    [
        .. includeAsked ? Array.Empty<string>() : ["What was asked"],
        "The record, the reason and what was asked, of a lookup run for a restricted record or that may tell a protected name: its line says so",
        .. request.Find is null ? Array.Empty<string>() : ["Lookups that withhold something, which are not found by an identifier: this is so whether or not there are any"],
    ];

    /// <summary>Every lookup on it and every record it names, for its audit row.</summary>
    public static IReadOnlyList<AuditSubject> Named(IReadOnlyList<LookupLogRowDto> rows) =>
        rows.Select(r => r.GetAuditSubject()).Concat(rows.Select(r => r.Record).OfType<LookupLogRecordDto>().Select(r => AuditSubject.ById(r.Type, r.Id))).Distinct().ToList();
}
