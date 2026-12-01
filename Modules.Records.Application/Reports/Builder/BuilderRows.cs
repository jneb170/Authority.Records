using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Running;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>
/// A page of a builder report's row-level output (D23, D24, D31): one row per row of the source (an offense, a charge, a
/// case) in the period, each naming and linking its record, with the definition's columns, the ones the reader may not see
/// left out and named (D11). On screen, rows follow visibility as every list does (D10, D12); a file is PR 5's.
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

internal static class BuilderRows
{
    /// <summary>The sort key of a row-level output by its date (the default).</summary>
    public const string DateSort = "date";

    /// <summary>The page <paramref name="pageNumber"/> of a row-level definition's rows in the run's period (past the last: the last).</summary>
    public static async Task<ReportRecordsPage> PageAsync(
        BuilderPlan plan, ReportRunContext run, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        // Only the period itself: a list of records has no comparisons.
        var records = await BuilderRecords.LoadAsync(plan, run, [run.Period.Current], cancellationToken);
        var lookups = await BuilderEvaluation.LookupsAsync(plan, run, records, cancellationToken);
        var kept = BuilderEvaluation.Filtered(plan, records, lookups);
        var labels = await BuilderLabels.LoadAsync(plan, run, lookups, kept, cancellationToken);

        string Values(BuilderRecord record, string field) =>
            string.Join(", ", BuilderFields.Read(field, record, lookups).Select(v => labels.Label(field, v)));

        var definition = plan.Definition;
        var sortBy = definition.SortBy is { } s && plan.RowFields.Contains(s, StringComparer.Ordinal) ? s : null;
        if (sortBy == C.Address)
            await labels.LoadAddressesAsync(run, AddressesOf(kept, lookups), cancellationToken);
        var ordered = sortBy is null
            ? definition.SortDescending
                ? kept.OrderByDescending(r => r.Date).ThenByDescending(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
                : kept.OrderBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
            : definition.SortDescending
                ? kept.OrderByDescending(r => Values(r, sortBy), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal)
                : kept.OrderBy(r => Values(r, sortBy), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Date).ThenBy(r => r.Record.Number).ThenBy(r => r.Unit, StringComparer.Ordinal);
        var all = ordered.ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(all.Count / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        var shown = all.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        if (plan.RowFields.Contains(C.Address) && sortBy != C.Address)
            await labels.LoadAddressesAsync(run, AddressesOf(shown, lookups), cancellationToken);
        var numbers = await ReportRecordNumbers.LoadAsync(run.Db, shown.Select(r => r.Record).ToList(), cancellationToken);

        var columns = plan.RowFields.Select(f => new ReportHeading(f, plan.Source.Field(f)!.Label)).ToList();
        return new ReportRecordsPage(
            plan.Source.Key,
            columns,
            run.Period.Current.From,
            run.Period.Current.To,
            run.Readiness == Facts.ReportFactsStatus.Refreshing,
            shown.Select(r => new ReportRecordRow(
                r.Record.Type,
                r.Record.Id,
                r.Record.Number,
                numbers.TryGetValue(r.Record, out var number) ? number : null,
                r.Date,
                plan.RowFields.Select(f => Values(r, f)).ToList())).ToList(),
            all.Count,
            page,
            pageSize,
            plan.NotIncluded,
            [Standard.ReportLabels.InternalLine, .. BuilderEvaluation.CaptionsOf(plan, run, overlap: false)]);
    }

    private static IReadOnlyCollection<Guid> AddressesOf(IEnumerable<BuilderRecord> records, BuilderLookups lookups) =>
        records.Select(r => r.LocationId).OfType<Guid>().Where(l => !lookups.UnreadableLocations.Contains(l)).ToHashSet();
}
