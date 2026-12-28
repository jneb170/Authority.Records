using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Running;

// The slim rows a run reads from each fact table: only the columns its measures and dimensions use. Every loader applies,
// in SQL, the reader's visibility by the lists' own rule (D10), the measure's status rule, the run's filters (units,
// areas, codes) and the period's day ranges, and refuses a run that would read more than ReportLimits.MaxRowsRead rows.

internal sealed record OffenseRow(
    Guid IncidentId, long RecordNumber, string OffenseCode, string FbiCategory, string CrimeAgainst, bool Attempted,
    bool FamilyViolence, Guid? LocationId, string? AreaZip, string? AreaCity, DateOnly Date, bool OccurredEstimated,
    bool AwaitingReview, string? ExceptionalClearance, DateOnly? ExceptionalClearanceDate);

internal sealed record VictimRow(
    Guid VictimId, Guid IncidentId, long RecordNumber, string OffenseCode, string FbiCategory, string CrimeAgainst,
    bool FamilyViolence, Guid? LocationId, string? AreaZip, string? AreaCity, DateOnly Date, bool OccurredEstimated, bool AwaitingReview);

internal sealed record IncidentRow(
    Guid IncidentId, long RecordNumber, string Status, Guid? LocationId, string? AreaZip, string? AreaCity, DateOnly Date,
    bool AwaitingReview);

internal sealed record ArrestRow(
    Guid ArrestId, long RecordNumber, Guid? ChargeId, string? Level, string? NibrsCode, string? NibrsArrestOffenseCode,
    Guid? PersonNameId, Guid? LocationId, string? AreaZip, string? AreaCity, DateOnly Date);

internal sealed record CitationRow(
    Guid CitationId, long RecordNumber, string? OfficerKey, Guid? ChargeId, Guid? LocationId, string? AreaZip, string? AreaCity, DateOnly Date);

internal static class FactRows
{
    /// <summary>The date a row of an incident's tables is placed by (D3).</summary>
    public static ReportDateBasis IncidentBasis(ReportRunContext run, ReportDateBasis fallback = ReportDateBasis.Occurred) =>
        run.Parameters.DateBasis ?? fallback;

    /// <summary>Offense rows: Group A, not unfounded (D2), on incidents the reader may open (D10).</summary>
    public static async Task<IReadOnlyList<OffenseRow>> OffensesAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, ReportDateBasis basis, CancellationToken cancellationToken)
    {
        var query = Offenses(run);
        query = basis switch
        {
            ReportDateBasis.Entered => query.Where(InRanges<OffenseFact>(f => f.EnteredDay, ranges)),
            ReportDateBasis.Approved => query.Where(InRanges<OffenseFact>(f => f.ApprovedDay, ranges)),
            _ => query.Where(InRanges<OffenseFact>(f => f.OccurredDay, ranges)),
        };
        return await ReadAsync(ProjectOffenses(query, basis), cancellationToken);
    }

    /// <summary>The visible, reportable offense rows of the run's filters, with no date applied.</summary>
    public static IQueryable<OffenseFact> Offenses(ReportRunContext run)
    {
        var query = run.Db.OffenseFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access).Where(f => !f.Unfounded);
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.IncidentId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        if (run.Codes.Count > 0)
            query = query.Where(f => run.Codes.Contains(f.OffenseCode));
        return query;
    }

    public static IQueryable<OffenseRow> ProjectOffenses(IQueryable<OffenseFact> query, ReportDateBasis basis) => basis switch
    {
        ReportDateBasis.Entered => query.Select(f => new OffenseRow(f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst,
            f.Attempted, f.FamilyViolence, f.LocationId, f.AreaZip, f.AreaCity, f.EnteredDate, f.OccurredEstimated, f.AwaitingReview,
            f.ExceptionalClearance, f.ExceptionalClearanceDate)),
        ReportDateBasis.Approved => query.Select(f => new OffenseRow(f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst,
            f.Attempted, f.FamilyViolence, f.LocationId, f.AreaZip, f.AreaCity, f.ApprovedDate, f.OccurredEstimated, f.AwaitingReview,
            f.ExceptionalClearance, f.ExceptionalClearanceDate)),
        _ => query.Select(f => new OffenseRow(f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst,
            f.Attempted, f.FamilyViolence, f.LocationId, f.AreaZip, f.AreaCity, f.OccurredDate, f.OccurredEstimated, f.AwaitingReview,
            f.ExceptionalClearance, f.ExceptionalClearanceDate)),
    };

    /// <summary>Victim rows of Group A offenses that are not unfounded, on incidents the reader may open.</summary>
    public static async Task<IReadOnlyList<VictimRow>> VictimsAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, ReportDateBasis basis, CancellationToken cancellationToken)
    {
        var query = run.Db.VictimFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access).Where(f => !f.Unfounded);
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.IncidentId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        if (run.Codes.Count > 0)
            query = query.Where(f => run.Codes.Contains(f.OffenseCode));
        var rows = basis switch
        {
            ReportDateBasis.Entered => query.Where(InRanges<VictimFact>(f => f.EnteredDay, ranges))
                .Select(f => new VictimRow(f.VictimId, f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst, f.FamilyViolence,
                    f.LocationId, f.AreaZip, f.AreaCity, f.EnteredDate, f.OccurredEstimated, f.AwaitingReview)),
            ReportDateBasis.Approved => query.Where(InRanges<VictimFact>(f => f.ApprovedDay, ranges))
                .Select(f => new VictimRow(f.VictimId, f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst, f.FamilyViolence,
                    f.LocationId, f.AreaZip, f.AreaCity, f.ApprovedDate, f.OccurredEstimated, f.AwaitingReview)),
            _ => query.Where(InRanges<VictimFact>(f => f.OccurredDay, ranges))
                .Select(f => new VictimRow(f.VictimId, f.IncidentId, f.RecordNumber, f.OffenseCode, f.FbiCategory, f.CrimeAgainst, f.FamilyViolence,
                    f.LocationId, f.AreaZip, f.AreaCity, f.OccurredDate, f.OccurredEstimated, f.AwaitingReview)),
        };
        return await ReadAsync(rows, cancellationToken);
    }

    /// <summary>
    /// Incident rows the reader may open, dated by <paramref name="basis"/>; with no ranges, every one (a figure at the run),
    /// or with <paramref name="status"/> only those in it, so a figure at the run reads only what it counts.
    /// </summary>
    public static async Task<IReadOnlyList<IncidentRow>> IncidentsAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange>? ranges, ReportDateBasis basis, CancellationToken cancellationToken,
        string? status = null)
    {
        var query = run.Db.IncidentFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access);
        if (status is not null)
            query = query.Where(f => f.Status == status);
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.IncidentId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        if (ranges is not null)
        {
            query = basis switch
            {
                ReportDateBasis.Entered => query.Where(InRanges<IncidentFact>(f => f.EnteredDay, ranges)),
                ReportDateBasis.Approved => query.Where(InRanges<IncidentFact>(f => f.ApprovedDay, ranges)),
                _ => query.Where(InRanges<IncidentFact>(f => f.OccurredDay, ranges)),
            };
        }
        var rows = basis switch
        {
            ReportDateBasis.Entered => query.Select(f => new IncidentRow(f.IncidentId, f.RecordNumber, f.Status, f.LocationId, f.AreaZip, f.AreaCity, f.EnteredDate, f.AwaitingReview)),
            ReportDateBasis.Approved => query.Select(f => new IncidentRow(f.IncidentId, f.RecordNumber, f.Status, f.LocationId, f.AreaZip, f.AreaCity, f.ApprovedDate, f.AwaitingReview)),
            _ => query.Select(f => new IncidentRow(f.IncidentId, f.RecordNumber, f.Status, f.LocationId, f.AreaZip, f.AreaCity, f.OccurredDate, f.AwaitingReview)),
        };
        return await ReadAsync(rows, cancellationToken);
    }

    /// <summary>
    /// Arrest rows the reader may open, each under its most serious charge (D8). The code filter is the NIBRS code of that
    /// charge.
    /// </summary>
    public static async Task<IReadOnlyList<ArrestRow>> ArrestsAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, CancellationToken cancellationToken)
    {
        var query = run.Db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(run.Db, run.Access).Where(InRanges<ArrestFact>(f => f.ArrestDay, ranges));
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.ArrestId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        if (run.Codes.Count > 0)
            query = query.Where(f => f.MostSeriousNibrsCode != null && run.Codes.Contains(f.MostSeriousNibrsCode));
        return await ReadAsync(query.Select(f => new ArrestRow(f.ArrestId, f.RecordNumber, f.MostSeriousChargeId, f.MostSeriousLevel,
            f.MostSeriousNibrsCode, f.NibrsArrestOffenseCode, f.PersonNameId, f.LocationId, f.AreaZip, f.AreaCity, f.ArrestDate)), cancellationToken);
    }

    /// <summary>Every charge on the arrests the reader may open; the code filter is each charge's NIBRS code.</summary>
    public static async Task<IReadOnlyList<ArrestRow>> ArrestChargesAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, CancellationToken cancellationToken)
    {
        var query = run.Db.ArrestChargeFacts.AsNoTracking().WhereArrestVisibleTo(run.Db, run.Access).Where(InRanges<ArrestChargeFact>(f => f.ArrestDay, ranges));
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.ArrestId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        if (run.Codes.Count > 0)
            query = query.Where(f => f.NibrsCode != null && run.Codes.Contains(f.NibrsCode));
        return await ReadAsync(query.Select(f => new ArrestRow(f.ArrestId, f.RecordNumber, f.ChargeId, f.Level, f.NibrsCode,
            f.NibrsArrestOffenseCode, f.PersonNameId, f.LocationId, f.AreaZip, f.AreaCity, f.ArrestDate)), cancellationToken);
    }

    /// <summary>Issued citations the reader may open.</summary>
    public static async Task<IReadOnlyList<CitationRow>> CitationsAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, CancellationToken cancellationToken)
    {
        var query = run.Db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(run.Db, run.Access).Where(InRanges<CitationFact>(f => f.IssueDay, ranges));
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.CitationId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        return await ReadAsync(query.Select(f => new CitationRow(f.CitationId, f.RecordNumber, f.OfficerKey, null, f.LocationId, f.AreaZip,
            f.AreaCity, f.IssueDate)), cancellationToken);
    }

    /// <summary>Every charge on the issued citations the reader may open.</summary>
    public static async Task<IReadOnlyList<CitationRow>> ViolationsAsync(
        ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, CancellationToken cancellationToken)
    {
        var query = run.Db.ViolationFacts.AsNoTracking().WhereCitationVisibleTo(run.Db, run.Access).Where(InRanges<ViolationFact>(f => f.IssueDay, ranges));
        query = WhereUnits(query, run, f => f.OwningUnitId);
        query = WhereAreas(query, run, f => f.CitationId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
        return await ReadAsync(query.Select(f => new CitationRow(f.CitationId, f.RecordNumber, f.OfficerKey, f.ChargeId, f.LocationId, f.AreaZip,
            f.AreaCity, f.IssueDate)), cancellationToken);
    }

    /// <summary>
    /// The cases the reader may open, as the case list's rule reads them (D10), of those <paramref name="counted"/> admits:
    /// only what the layout counts (the open and suspended cases now, and those opened, assigned or closed in the period's
    /// ranges), so an agency's closed cases of years past never count toward the row limit.
    /// </summary>
    public static async Task<IReadOnlyList<CaseFact>> CasesAsync(
        ReportRunContext run, Expression<Func<CaseFact, bool>> counted, CancellationToken cancellationToken)
    {
        var query = run.Db.CaseFacts.AsNoTracking().WhereVisibleTo(run.Db, run.Access).Where(counted);
        query = WhereUnits(query, run, f => f.OwningUnitId);
        return await ReadAsync(query, cancellationToken);
    }

    /// <summary>Cases not closed now: open, or suspended (D9).</summary>
    public static Expression<Func<CaseFact, bool>> CasesNotClosed() =>
        f => f.Status != ClosedCase;

    /// <summary>Cases closed in any of <paramref name="ranges"/>.</summary>
    public static Expression<Func<CaseFact, bool>> CasesClosedIn(IReadOnlyList<ReportDateRange> ranges) =>
        InNullableRanges<CaseFact>(f => f.ClosedDay, ranges);

    /// <summary>What a case summary counts: the cases not closed, and those opened, assigned or closed in the ranges.</summary>
    public static Expression<Func<CaseFact, bool>> CasesForSummary(IReadOnlyList<ReportDateRange> ranges)
    {
        var parameter = Expression.Parameter(typeof(CaseFact), "f");
        Expression Body(LambdaExpression lambda) => new Rebinder(lambda.Parameters[0], parameter).Visit(lambda.Body);
        var body = Expression.OrElse(
            Expression.OrElse(Body(CasesNotClosed()), Body(InRanges<CaseFact>(f => f.OpenedDay, ranges))),
            Expression.OrElse(Body(InNullableRanges<CaseFact>(f => f.AssignedDay, ranges)), Body(CasesClosedIn(ranges))));
        return Expression.Lambda<Func<CaseFact, bool>>(body, parameter);
    }

    private static readonly string ClosedCase = nameof(CaseStatus.Closed);

    private sealed class Rebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    /// <summary>
    /// The ids of the arrests, citations or incidents among <paramref name="ids"/> that carry the Juvenile restriction now
    /// (D33: read when the report runs, never stored on the facts).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> JuvenileAsync(ReportRunContext run, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return new HashSet<Guid>();
        const int juvenile = (int)RecordRestrictions.Juvenile;
        var restricted = await run.Db.RestrictedRecords.AsNoTracking()
            .Where(r => r.AgencyId == run.AgencyId && (r.Restrictions & juvenile) != 0 && ids.Contains(r.RecordId))
            .Select(r => r.RecordId)
            .ToListAsync(cancellationToken);
        return restricted.ToHashSet();
    }

    /// <summary>Reads at most <see cref="ReportLimits.MaxRowsRead"/> rows, refusing the run rather than cutting it short (D34).</summary>
    public static async Task<IReadOnlyList<T>> ReadAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        var rows = await query.Take(ReportLimits.MaxRowsRead + 1).ToListAsync(cancellationToken);
        return rows.Count > ReportLimits.MaxRowsRead
            ? throw new ReportTooLargeException(
                $"This report would count more than {ReportLimits.MaxRowsRead:N0} rows. Narrow the period or the filters.")
            : rows;
    }

    /// <summary>
    /// The rows in one of the run's areas (D6), found through a location the reader may read now: the area copied onto a
    /// fact counts only while its location is still in the reader's <c>Locations</c> (not deleted, the jurisdiction's). A
    /// record whose location is unreadable sits under "Location not readable" in the area rows (<see
    /// cref="Standard.ReportLabels.UnreadableLocationsAsync"/>), so a filter must not find it by that area either; else
    /// varying the filter would reveal what the rows hide. Such records still count in a run with no area filter.
    /// </summary>
    private static IQueryable<T> WhereAreas<T>(
        IQueryable<T> query, ReportRunContext run, Expression<Func<T, Guid>> record,
        Expression<Func<T, Guid?>> location, Expression<Func<T, string?>> zip, Expression<Func<T, string?>> city) =>
        run.Areas.Count == 0 ? query
        : run.AreaLayerId is { } layerId ? WhereInLayer(query, run, layerId, run.Areas, record, location)
        : WhereInAreas(query, run, run.Areas, location, zip, city);

    /// <summary>
    /// The rows whose record is in one of the areas of a layer (1.12, D24), by their codes as the facts store them; found, as those of a ZIP code are, only
    /// through a location the reader may read now.
    /// </summary>
    private static IQueryable<T> WhereInLayer<T>(
        IQueryable<T> query, ReportRunContext run, Guid layerId, IReadOnlyList<string> codes,
        Expression<Func<T, Guid>> record, Expression<Func<T, Guid?>> location)
    {
        var locations = run.Db.Locations;
        var inside = run.Db.AreasIn(run.Access, layerId).Where(a => a.AreaCode != null && codes.Contains(a.AreaCode)).Select(a => a.RecordId);
        Expression<Func<Guid, Guid?, bool>> inArea = (id, at) => at != null && locations.Any(l => l.Id == at) && inside.Contains(id);
        var row = record.Parameters[0];
        var body = new Substitute(new Dictionary<ParameterExpression, Expression>
        {
            [inArea.Parameters[0]] = record.Body,
            [inArea.Parameters[1]] = new Rebinder(location.Parameters[0], row).Visit(location.Body),
        }).Visit(inArea.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, row));
    }

    /// <summary>
    /// The rows in one of <paramref name="areas"/> (normalised as the facts store them), by their ZIP code or city, found
    /// only through a location the reader may read now, as <see cref="WhereAreas{T}"/> explains. The builder's area filters
    /// (D24) use it with one of the two columns.
    /// </summary>
    internal static IQueryable<T> WhereInAreas<T>(
        IQueryable<T> query, ReportRunContext run, IReadOnlyList<string> areas,
        Expression<Func<T, Guid?>> location, Expression<Func<T, string?>> zip, Expression<Func<T, string?>> city)
    {
        var locations = run.Db.Locations;
        Expression<Func<Guid?, string?, string?, bool>> inArea = (at, areaZip, areaCity) =>
            at != null && locations.Any(l => l.Id == at)
            && ((areaZip != null && areas.Contains(areaZip)) || (areaCity != null && areas.Contains(areaCity)));
        var row = location.Parameters[0];
        var body = new Substitute(new Dictionary<ParameterExpression, Expression>
        {
            [inArea.Parameters[0]] = location.Body,
            [inArea.Parameters[1]] = new Rebinder(zip.Parameters[0], row).Visit(zip.Body),
            [inArea.Parameters[2]] = new Rebinder(city.Parameters[0], row).Visit(city.Body),
        }).Visit(inArea.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, row));
    }

    private sealed class Substitute(IReadOnlyDictionary<ParameterExpression, Expression> with) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            with.TryGetValue(node, out var replacement) ? replacement : base.VisitParameter(node);
    }

    private static IQueryable<T> WhereUnits<T>(IQueryable<T> query, ReportRunContext run, Expression<Func<T, Guid?>> unit) =>
        run.Units is not { } units ? query : WhereInUnits(query, units, unit);

    /// <summary>The rows whose unit is one of <paramref name="units"/> (a row with none is in none).</summary>
    internal static IQueryable<T> WhereInUnits<T>(IQueryable<T> query, IReadOnlySet<Guid> units, Expression<Func<T, Guid?>> unit)
    {
        var parameter = unit.Parameters[0];
        var contains = Expression.Call(
            typeof(Enumerable), nameof(Enumerable.Contains), [typeof(Guid)],
            Expression.Constant(units.ToList()),
            Expression.Convert(unit.Body, typeof(Guid)));
        var hasUnit = Expression.NotEqual(unit.Body, Expression.Constant(null, typeof(Guid?)));
        return query.Where(Expression.Lambda<Func<T, bool>>(Expression.AndAlso(hasUnit, contains), parameter));
    }

    /// <summary>
    /// The rows whose day number falls in any of <paramref name="ranges"/>: integer comparisons on the stored day number
    /// (D3), so no time-zone conversion runs in SQL.
    /// </summary>
    public static Expression<Func<T, bool>> InRanges<T>(Expression<Func<T, int>> day, IReadOnlyList<ReportDateRange> ranges)
    {
        var parameter = day.Parameters[0];
        Expression? body = null;
        foreach (var range in MergeOverlapping(ranges))
        {
            var inRange = Expression.AndAlso(
                Expression.GreaterThanOrEqual(day.Body, Expression.Constant(range.FromDay)),
                Expression.LessThanOrEqual(day.Body, Expression.Constant(range.ToDay)));
            body = body is null ? inRange : Expression.OrElse(body, inRange);
        }
        return Expression.Lambda<Func<T, bool>>(body ?? Expression.Constant(false), parameter);
    }

    /// <summary>As <see cref="InRanges{T}"/>, for a day number that may be missing (a row without the date is never in a range).</summary>
    public static Expression<Func<T, bool>> InNullableRanges<T>(Expression<Func<T, int?>> day, IReadOnlyList<ReportDateRange> ranges)
    {
        var parameter = day.Parameters[0];
        Expression? body = null;
        foreach (var range in MergeOverlapping(ranges))
        {
            var inRange = Expression.AndAlso(
                Expression.GreaterThanOrEqual(day.Body, Expression.Constant(range.FromDay, typeof(int?))),
                Expression.LessThanOrEqual(day.Body, Expression.Constant(range.ToDay, typeof(int?))));
            body = body is null ? inRange : Expression.OrElse(body, inRange);
        }
        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(Expression.NotEqual(day.Body, Expression.Constant(null, typeof(int?))), body ?? Expression.Constant(false)),
            parameter);
    }

    private static IEnumerable<ReportDateRange> MergeOverlapping(IReadOnlyList<ReportDateRange> ranges)
    {
        ReportDateRange? open = null;
        foreach (var range in ranges.OrderBy(r => r.From))
        {
            if (open is null)
                open = range;
            else if (range.FromDay <= open.ToDay + 1)
                open = new ReportDateRange(open.From, range.To > open.To ? range.To : open.To);
            else
            {
                yield return open;
                open = range;
            }
        }
        if (open is not null)
            yield return open;
    }
}
