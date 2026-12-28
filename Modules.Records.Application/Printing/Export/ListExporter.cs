using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Export;

/// <summary>A record in an export, so the audit trail can say who exported it (1.4, 2.3).</summary>
/// <param name="RecordNumber">Null for a kind of record with no number: an evidence item has a tag, and is named by its id.</param>
public sealed record ExportedRecord(string RecordType, Guid Id, long? RecordNumber);

/// <summary>
/// A list exported to CSV (1.7): the file, its counts, the output number it was logged under and the records it
/// holds. Built from the rows already read, so listing them needs no second query.
/// </summary>
public sealed record CsvExport(
    string FileName,
    byte[] Content,
    int RowCount,
    int WithheldCount,
    string OutputNumber,
    IReadOnlyList<ExportedRecord> Records) : IAuditSubjects
{
    public const string ContentType = "text/csv; charset=utf-8";

    /// <summary>Every record in the file, for the export's audit row (1.4, D12).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Records.Select(r => new AuditSubject(r.RecordType, r.Id, r.RecordNumber));
}

/// <summary>One list's columns, how to read a row, and which rows are a juvenile's.</summary>
/// <param name="RowId">The row's own id, for a list with several rows about one record (a request's payments); the record's id when left out.</param>
/// <param name="NumericColumns">Columns whose values are figures the server wrote, kept as numbers (<see cref="Csv.Write"/>); never a typed text.</param>
internal sealed record ExportShape<TRow>(
    string OutputType,
    string RecordType,
    string FilePrefix,
    IReadOnlyList<string> Headers,
    Func<TRow, IReadOnlyList<string?>> Cells,
    Func<TRow, ExportedRecord> Record,
    Func<TRow, ExportContext, bool>? IsJuvenile = null,
    Func<IReadOnlyList<TRow>, CancellationToken, Task>? BeforeWrite = null,
    Func<TRow, Guid>? RowId = null,
    IReadOnlySet<int>? NumericColumns = null)
{
    /// <summary>What tells one row from another: the record's own id, unless a list has several rows about one record (<see cref="RowId"/>).</summary>
    public Guid IdOf(TRow row) => RowId is null ? Record(row).Id : RowId(row);
}

/// <summary>What the cells and the juvenile test need to know about the agency doing the export.</summary>
internal sealed record ExportContext(TimeZoneInfo Zone, DateTime TodayInAgency, int AdultCriminalAge)
{
    /// <summary>
    /// True when any known date of birth makes the person a juvenile on any of the given dates, or puts a date before
    /// the birth (bad data about a known person: withheld rather than released). False only when every known date of
    /// birth makes them an adult on every date, or no date of birth or date is known.
    /// </summary>
    public bool WasJuvenile(IEnumerable<DateTime?> datesOfBirth, IEnumerable<DateTime?> on) =>
        WasJuvenile(datesOfBirth, on, AdultCriminalAge);

    /// <inheritdoc cref="WasJuvenile(IEnumerable{DateTime?}, IEnumerable{DateTime?})"/>
    public static bool WasJuvenile(IEnumerable<DateTime?> datesOfBirth, IEnumerable<DateTime?> on, int adultCriminalAge)
    {
        var births = datesOfBirth.OfType<DateTime>().Select(d => d.Date).Distinct().ToList();
        var dates = on.OfType<DateTime>().Select(d => d.Date).Distinct().ToList();
        foreach (var birth in births)
            foreach (var date in dates)
                if (date < birth || PersonAge.On(birth, date) is not { } age || age < adultCriminalAge)
                    return true;
        return false;
    }

    public string Date(DateTime value) => value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public string AgencyDate(DateTime utc) => Date(AgencyTimeZone.ToAgencyTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone));

    /// <summary>
    /// A record's own wall-clock time, as "2026-12-13 02:47" in the zone it was entered in (#134): an incident's
    /// occurred and reported times (post-MVP item 2). Empty when not recorded.
    /// </summary>
    public string? RecordTime(DateTime? utc, short? offsetMinutes, string? timeZoneId) => utc is { } at
        ? RecordTimes.Incident(DateTime.SpecifyKind(at, DateTimeKind.Utc), offsetMinutes, timeZoneId, Zone).Local
            .ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : null;
}

/// <summary>
/// Exports a list by sending the list's own page query, page by page, through MediatR (1.7). The query runs with the
/// screen's filter and sort and its own permission check and visibility rules, so the export can never show more
/// than the list does. Refuses, and logs the refusal, when the filter matches more rows than the agency's
/// <see cref="ConfigurationKeys.ExportMaxRows"/>; withholds juvenile rows; logs the export.
/// </summary>
internal sealed class ListExporter(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyTimeZoneProvider timeZones,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private ExportContext? _context;

    /// <summary>The agency's zone, today in that zone and its adult age, read once per export.</summary>
    public async Task<ExportContext> ContextAsync(CancellationToken cancellationToken)
    {
        if (_context is not null) return _context;
        var agencyId = tenant.GetAgencyId();
        var zone = timeZones.GetTimeZone(agencyId);
        var state = await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken);
        return _context = new ExportContext(
            zone, AgencyTimeZone.ToAgencyTime(_clock.GetUtcNow().UtcDateTime, zone).Date, state.AdultCriminalAge);
    }

    /// <param name="fetchPage">Sends the list's page query for a 1-based page at the maximum page size.</param>
    /// <param name="filterDescription">The filter in words, without identifiers.</param>
    /// <param name="notes">Extra notes for the end of the file, e.g. that a capped list was cut by the screen's own limit.</param>
    /// <param name="withheldFilterDescription">
    /// The filter in words without the text the user typed, logged instead when the list showed a victim's true name behind
    /// a pseudonym (roadmap 1.14, D16, <see cref="AuditScope.TypedCriteriaWithheld"/>), so the log of outputs, as the audit
    /// row, never holds the typed name beside it.
    /// </param>
    public async Task<CsvExport> ExportAsync<TRow>(
        ExportShape<TRow> shape,
        Func<ISender, int, CancellationToken, Task<PagedResult<TRow>>> fetchPage,
        string filterDescription,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? notes = null,
        string? withheldFilterDescription = null)
    {
        var first = await fetchPage(sender, 1, cancellationToken);
        var rows = new List<TRow>(first.Items);
        var total = first.TotalCount;
        var lastTotal = total;
        return await FinishAsync(shape, rows, total, filterDescription, cancellationToken, notes,
            async () =>
            {
                // Read until a short page, by the latest page's count: a record added while the export runs moves
                // every row down one place, so a loop bounded by the first page's count would leave the last out.
                var last = first;
                for (var page = 2; last.Items.Count >= last.PageSize && page <= last.TotalPages; page++)
                {
                    last = await fetchPage(sender, page, cancellationToken);
                    lastTotal = last.TotalCount;
                    if (last.Items.Count == 0) break;
                    rows.AddRange(last.Items);
                }
            },
            () => lastTotal, withheldFilterDescription: withheldFilterDescription);
    }

    /// <summary>
    /// Exports rows a list query returns all at once (the case queues). <paramref name="capped"/> says the query cut
    /// the list at its own limit, so the row count is a lower bound.
    /// </summary>
    public Task<CsvExport> ExportAllAsync<TRow>(
        ExportShape<TRow> shape, IReadOnlyList<TRow> rows, string filterDescription, CancellationToken cancellationToken,
        IReadOnlyList<string>? notes = null, bool capped = false)
        => FinishAsync(shape, rows.ToList(), rows.Count, filterDescription, cancellationToken, notes, () => Task.CompletedTask,
            () => rows.Count, capped);

    private static string Rows(int n) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n:N0} {(n == 1 ? "row" : "rows")}");

    private async Task<CsvExport> FinishAsync<TRow>(
        ExportShape<TRow> shape, List<TRow> rows, int total, string filterDescription, CancellationToken cancellationToken,
        IReadOnlyList<string>? notes, Func<Task> readRest, Func<int> finalTotal, bool capped = false,
        string? withheldFilterDescription = null)
    {
        // Asked when the entry is written, after the pages that decide it were read.
        string Description() => withheldFilterDescription is not null && AuditScope.Current?.TypedCriteriaWithheld == true
            ? withheldFilterDescription
            : filterDescription;

        var agencyId = tenant.GetAgencyId();
        var (limit, marking) = await PrintSettings.ExportSettingsAsync(db, agencyId, cancellationToken);
        var log = new RecordOutputLog(db, tenant, timeZones, _clock);
        var reservation = await log.ReserveAsync(cancellationToken);

        if (total > limit)
        {
            log.AddRefusedExport(reservation, shape.OutputType, RecordOutputs.Csv, Description(), total);
            await db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException(
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"This list has {(capped ? "at least " : "")}{Rows(total)}, more than the {limit:N0} your agency allows in one export. Narrow the filter and export again."));
        }

        await readRest();

        // Rows can move between pages while they are read; keep each once.
        var seen = new HashSet<Guid>();
        var unique = rows.Where(r => seen.Add(shape.IdOf(r))).ToList();

        if (shape.BeforeWrite is not null)
            await shape.BeforeWrite(unique, cancellationToken);

        var context = await ContextAsync(cancellationToken);
        var zone = context.Zone;

        // A record a court sealed is on no list that leaves the screen, its custodian's either (3.3 B9), and nothing says one was left out.
        var sealedRows = (await SealedMarking.SealedAmongAsync(db, unique.Select(r => shape.Record(r).Id).ToList(), cancellationToken)).ToHashSet();
        var open = sealedRows.Count == 0 ? unique : unique.Where(r => !sealedRows.Contains(shape.Record(r).Id)).ToList();

        var kept = shape.IsJuvenile is null ? open : open.Where(r => !shape.IsJuvenile(r, context)).ToList();
        var withheld = open.Count - kept.Count;

        var allNotes = new List<string>(notes ?? []);
        if (withheld > 0)
            allNotes.Add($"{Rows(withheld)} for persons under {context.AdultCriminalAge} (or with a date before their birth) withheld from this export.");
        // Offset paging cannot see a row that moves up across a page boundary when another leaves the list mid-export.
        if (finalTotal() != unique.Count)
            allNotes.Add($"The list changed while it was exported: it held {Rows(finalTotal())} at the end, this file was read as {Rows(unique.Count)}. Export again for a consistent copy.");
        // The fixed internal-copy line, then the agency's own handling marking and any court order's, as on every print.
        var restricted = await NondisclosureMarking.ForRecordsAsync(db, kept.Select(r => shape.Record(r).Id).Distinct().ToList(), cancellationToken);
        allNotes.Add($"Output {reservation.DisplayNumber}. {NondisclosureMarking.After(marking, restricted)}");

        var content = Csv.Write(shape.Headers, kept.Select(r => shape.Cells(r)), allNotes, shape.NumericColumns);
        log.AddExport(reservation, shape.OutputType, RecordOutputs.Csv, Description(), kept.Count, withheld);
        await db.SaveChangesAsync(cancellationToken);

        var stamp = AgencyTimeZone.ToAgencyTime(reservation.AtUtc, zone).ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture);
        return new CsvExport($"{shape.FilePrefix}-{stamp}.csv", content, kept.Count, withheld, reservation.DisplayNumber,
            kept.Select(shape.Record).Distinct().ToList());
    }
}
