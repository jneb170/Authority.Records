using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Running;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>
/// A page of a builder report's row-level output (D23, D24, D31): one row per row of the source (an offense, a charge, a
/// case) in the period, each naming and linking its record, with the definition's columns, the ones the reader may not see
/// left out and named (D11). On screen, rows follow visibility as every list does (D10); a file withholds a juvenile's rows (D12,
/// <c>ExportReportResultCommand</c>).
/// </summary>
/// <param name="Source">The source's key.</param>
/// <param name="Columns">The columns shown, in order: each value of a row's <c>values</c> is under the column at its index.</param>
/// <param name="From">The first day of the period as applied.</param>
/// <param name="To">The last day of the period as applied, included.</param>
/// <param name="Refreshing">The figures are being refreshed (D34): changes made since the last pass may not show yet.</param>
/// <param name="NotIncluded">The columns left out, and why (D11).</param>
/// <param name="Captions">What the output must say: the internal line first (D10), then the definition's own notes.</param>
public sealed record ReportRecordsPage(
    string Source,
    IReadOnlyList<ReportHeading> Columns,
    DateOnly From,
    DateOnly To,
    bool Refreshing,
    IReadOnlyList<ReportRecordRow> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    IReadOnlyList<ReportWithheld> NotIncluded,
    IReadOnlyList<string> Captions) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Select(i => i.GetAuditSubject());
}

/// <summary>One row of row-level output, naming its record.</summary>
/// <param name="RecordType">Incident, Arrest, Citation or Case.</param>
/// <param name="RecordNumber">The record's number, which its page's address uses; for a case, its incident's.</param>
/// <param name="Number">The agency's number for the record; for a case, its incident's.</param>
/// <param name="Date">The date that placed the row in the period, by the definition's date field.</param>
/// <param name="Values">The labels of the columns' values, in their order; several values of one field are joined.</param>
public sealed record ReportRecordRow(
    string RecordType, Guid RecordId, long RecordNumber, string? Number, DateOnly Date, IReadOnlyList<string> Values) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => RecordType == AuditSubjects.Case
        ? AuditSubject.ById(AuditSubjects.Case, RecordId)
        : new AuditSubject(RecordType, RecordId, RecordNumber);
}

/// <summary>
/// A row-level definition's rows in the run's period, every one, in the definition's order (D24): what a page shows a
/// slice of, and what a file holds (less a juvenile's rows, D12). The values of a row's columns are read with
/// <see cref="Values"/>; the addresses and numbers of the rows shown are loaded by <see cref="BuilderRows.RowsAsync"/>.
/// </summary>
internal sealed class BuilderRowList(BuilderPlan plan, IReadOnlyList<BuilderRecord> rows, BuilderLookups lookups, BuilderLabels labels)
{
    public BuilderPlan Plan { get; } = plan;

    /// <summary>Every row in order: by the definition's column, else by date, then record number and row.</summary>
    public IReadOnlyList<BuilderRecord> Rows { get; } = rows;

    public BuilderLookups Lookups { get; } = lookups;
    public BuilderLabels Labels { get; } = labels;

    /// <summary>The labels of <paramref name="field"/>'s values on <paramref name="record"/>; several values are joined.</summary>
    public string Values(BuilderRecord record, string field) =>
        string.Join(", ", BuilderFields.Read(field, record, Lookups).Select(v => Labels.Label(field, v)));
}

internal static class BuilderRows
{
    /// <summary>The sort key of a row-level output by its date (the default).</summary>
    public const string DateSort = "date";

    /// <summary>The page <paramref name="pageNumber"/> of a row-level definition's rows in the run's period (past the last: the last).</summary>
    public static async Task<ReportRecordsPage> PageAsync(
        BuilderPlan plan, ReportRunContext run, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        var list = await ReadAsync(plan, run, cancellationToken);
        var all = list.Rows;
        var lastPage = Math.Max(1, (int)Math.Ceiling(all.Count / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        var shown = all.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new ReportRecordsPage(
            plan.Source.Key,
            Columns(plan),
            run.Period.Current.From,
            run.Period.Current.To,
            run.Readiness == Facts.ReportFactsStatus.Refreshing,
            await RowsAsync(list, shown, run, cancellationToken),
            all.Count,
            page,
            pageSize,
            plan.NotIncluded,
            Captions(plan, run));
    }

    /// <summary>
    /// Every row of a row-level definition in the run's period (only the period itself: a list of records has no
    /// comparisons), each filtered as its figures are (D24), in the definition's order. Only the records the reader may open
    /// (D10), and refused past <see cref="ReportLimits.MaxRowsRead"/> rows read (D34).
    /// </summary>
    public static async Task<BuilderRowList> ReadAsync(BuilderPlan plan, ReportRunContext run, CancellationToken cancellationToken)
    {
        var records = await BuilderRecords.LoadAsync(plan, run, [run.Period.Current], cancellationToken);
        var lookups = await BuilderEvaluation.LookupsAsync(plan, run, records, cancellationToken);
        var kept = BuilderEvaluation.Filtered(plan, records, lookups);
        var labels = await BuilderLabels.LoadAsync(plan, run, lookups, kept, cancellationToken);
        var list = new BuilderRowList(plan, kept, lookups, labels);

        var definition = plan.Definition;
        var sortBy = definition.SortBy is { } s && plan.RowFields.Contains(s, StringComparer.Ordinal) ? s : null;
        if (sortBy == C.Address)
            await labels.LoadAddressesAsync(run, AddressesOf(kept, lookups), cancellationToken);
        var ordered = sortBy is null
            ? definition.SortDescending
                ? kept.OrderByDescending(r => r.Date).ThenByDescending(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
                : kept.OrderBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
            : definition.SortDescending
                ? kept.OrderByDescending(r => list.Values(r, sortBy), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
                : kept.OrderBy(r => list.Values(r, sortBy), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal);
        return new BuilderRowList(plan, ordered.ToList(), lookups, labels);
    }

    /// <summary>
    /// <paramref name="rows"/> of <paramref name="list"/> as the output shows them, each naming its record by its number,
    /// with the definition's columns; the exact addresses (D23) and the agency's numbers are read for these rows only.
    /// </summary>
    public static async Task<IReadOnlyList<ReportRecordRow>> RowsAsync(
        BuilderRowList list, IReadOnlyList<BuilderRecord> rows, ReportRunContext run, CancellationToken cancellationToken)
    {
        var plan = list.Plan;
        var sortedByAddress = plan.Definition.SortBy == C.Address && plan.RowFields.Contains(C.Address, StringComparer.Ordinal);
        if (plan.RowFields.Contains(C.Address) && !sortedByAddress)
            await list.Labels.LoadAddressesAsync(run, AddressesOf(rows, list.Lookups), cancellationToken);
        var numbers = await ReportRecordNumbers.LoadAsync(run.Db, rows.Select(r => r.Record).ToList(), cancellationToken);
        return rows.Select(r => new ReportRecordRow(
            r.Record.Type,
            r.Record.Id,
            r.Record.Number,
            numbers.TryGetValue(r.Record, out var number) ? number : null,
            r.Date,
            plan.RowFields.Select(f => list.Values(r, f)).ToList())).ToList();
    }

    /// <summary>The columns shown, in order: the definition's, less those the reader may not see.</summary>
    public static IReadOnlyList<ReportHeading> Columns(BuilderPlan plan) =>
        plan.RowFields.Select(f => new ReportHeading(f, plan.Source.Field(f)!.Label)).ToList();

    /// <summary>What a list of records must say: the internal line first (D10), then the definition's own notes.</summary>
    public static IReadOnlyList<string> Captions(BuilderPlan plan, ReportRunContext run) =>
        [Standard.ReportLabels.InternalLine, .. BuilderEvaluation.CaptionsOf(plan, run, overlap: false)];

    private static IReadOnlyCollection<Guid> AddressesOf(IEnumerable<BuilderRecord> records, BuilderLookups lookups) =>
        records.Select(r => r.LocationId).OfType<Guid>().Where(l => !lookups.UnreadableLocations.Contains(l)).ToHashSet();
}
