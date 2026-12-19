using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>One fact row a builder run read, with what every measure and field needs of it.</summary>
internal sealed class BuilderRecord
{
    public required object Fact { get; init; }
    public required ReportRecordKey Record { get; init; }

    /// <summary>The row's own key, which a count counts once (an offense: its incident and code).</summary>
    public required string Unit { get; init; }

    /// <summary>The incident it is of, for a distinct count of incidents.</summary>
    public string? Incident { get; init; }

    /// <summary>The person arrested (or the arrest, with no linked name), for a distinct count of persons.</summary>
    public string? Person { get; init; }

    /// <summary>The date the definition's date field gives it (D3).</summary>
    public required DateOnly Date { get; init; }

    /// <summary>The hour of that date; null when no time was entered.</summary>
    public int? Hour { get; init; }

    public Guid? LocationId { get; init; }
    public Guid? ChargeId { get; init; }

    /// <summary>Dated by the reported (else entered) date because the occurrence is unknown (D3), where the date is the occurrence.</summary>
    public bool DateEstimated { get; init; }

    public bool AwaitingReview { get; init; }
}

/// <summary>An agency code group a run uses (D26): its codes, and what they are codes of.</summary>
internal sealed record BuilderCodeGroup(Guid Id, string Name, string Kind, IReadOnlySet<string> Codes);

/// <summary>
/// What a run reads beside the fact rows, each only when a field the definition uses needs it, and always through the
/// reader's own visible sets (D7, D10, D23): the locations they cannot read, the clearance and case of each incident they
/// may count, the juvenile restriction (read when the report runs, D33), arrests linked to an incident they may open,
/// citations needing correction, and the code groups the definition names.
/// </summary>
internal sealed class BuilderLookups
{
    public IReadOnlySet<Guid> UnreadableLocations { get; init; } = new HashSet<Guid>();
    public IReadOnlyDictionary<Guid, string> ClearanceByIncident { get; init; } = new Dictionary<Guid, string>();
    public IReadOnlyDictionary<Guid, string> CaseByIncident { get; init; } = new Dictionary<Guid, string>();
    public IReadOnlySet<Guid> Juvenile { get; init; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> LinkedToIncident { get; init; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> NeedingCorrection { get; init; } = new HashSet<Guid>();
    public IReadOnlyDictionary<Guid, string> Statutes { get; init; } = new Dictionary<Guid, string>();
    public IReadOnlyList<BuilderCodeGroup> CodeGroups { get; init; } = [];
    public required DateOnly Today { get; init; }
    public required int StalledAfterDays { get; init; }
}

/// <summary>
/// Reads a source's fact rows for a builder run (D22, D24): the rows of records the reader may open (D10), by the source's
/// status rule (Group A offenses, unfounded ones only where a filter asks for them: D2), in the run's date ranges by the
/// definition's date field (D3), narrowed in SQL by the filters a column can answer, and refused past
/// <see cref="ReportLimits.MaxRowsRead"/> rows (D34). Every filter is applied again to the rows read
/// (<see cref="BuilderFields"/>), so what SQL narrows changes only how much is read.
/// </summary>
internal static class BuilderRecords
{
    private static readonly IReadOnlyList<string> GroupA =
        NibrsOffenses.All.Where(o => o.Group == NibrsOffenseGroup.GroupA).Select(o => o.Code).ToList();

    public static async Task<IReadOnlyList<BuilderRecord>> LoadAsync(
        BuilderPlan plan, ReportRunContext run, IReadOnlyList<ReportDateRange> ranges, CancellationToken cancellationToken)
    {
        var db = run.Db;
        var date = plan.DateField.Key;
        switch (plan.Source.Key)
        {
            case C.Incidents:
            {
                var query = Incidents(db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, run.Access), plan, run, date, ranges);
                if (plan.Filter(C.ReviewStatus) is { } review)
                    query = query.Where(f => review.Contains(f.ReviewStatus));
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => IncidentRecord(f, date, "incident:" + f.IncidentId)).ToList();
            }
            case C.Offenses:
            {
                var query = Offenses(db.OffenseFacts.AsNoTracking().WhereVisibleTo(db, run.Access), plan, run, date, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => IncidentRecord(f, date, $"offense:{f.IncidentId}:{f.OffenseCode}")).ToList();
            }
            case C.Victims:
            {
                var query = Victims(db.VictimFacts.AsNoTracking().WhereVisibleTo(db, run.Access), plan, run, date, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => IncidentRecord(f, date, $"victim:{f.VictimId}:{f.OffenseCode}")).ToList();
            }
            case C.Arrests:
            {
                var query = Arrests(db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(db, run.Access), plan, run, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => ArrestRecord(f, "arrest:" + f.ArrestId, f.MostSeriousChargeId)).ToList();
            }
            case C.ArrestCharges:
            {
                var query = Arrests(db.ArrestChargeFacts.AsNoTracking().WhereArrestVisibleTo(db, run.Access), plan, run, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => ArrestRecord(f, $"charge:{f.ArrestId}:{f.ChargeId}", f.ChargeId)).ToList();
            }
            case C.Citations:
            {
                var query = Citations(db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, run.Access), plan, run, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => CitationRecord(f, "citation:" + f.CitationId, null)).ToList();
            }
            case C.Violations:
            {
                var query = Citations(db.ViolationFacts.AsNoTracking().WhereCitationVisibleTo(db, run.Access), plan, run, ranges);
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => CitationRecord(f, $"violation:{f.CitationId}:{f.ChargeId}", f.ChargeId)).ToList();
            }
            case C.Cases:
            {
                var query = db.CaseFacts.AsNoTracking().WhereVisibleTo(db, run.Access);
                query = date switch
                {
                    C.Assigned => query.Where(FactRows.InNullableRanges<CaseFact>(f => f.AssignedDay, ranges)),
                    C.Closed => query.Where(FactRows.InNullableRanges<CaseFact>(f => f.ClosedDay, ranges)),
                    _ => query.Where(FactRows.InRanges<CaseFact>(f => f.OpenedDay, ranges)),
                };
                if (plan.Units(C.OwningUnit) is { } owning)
                    query = WhereUnit(query, owning, f => f.OwningUnitId);
                if (plan.Units(C.AssignedUnit) is { } assigned)
                    query = WhereUnit(query, assigned, f => f.AssignedUnitId);
                if (plan.Filter(C.CaseState) is { } states)
                    query = query.Where(f => states.Contains(f.Status));
                var facts = await FactRows.ReadAsync(query, cancellationToken);
                return facts.Select(f => new BuilderRecord
                {
                    Fact = f,
                    Record = ReportLabels.Case(f.CaseId, f.IncidentRecordNumber),
                    Unit = "case:" + f.CaseId,
                    Incident = "incident:" + f.IncidentId,
                    Date = date switch
                    {
                        C.Assigned => f.AssignedDate!.Value,
                        C.Closed => f.ClosedDate!.Value,
                        _ => f.OpenedDate,
                    },
                }).ToList();
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(plan), plan.Source.Key, "Not a builder source.");
        }
    }

    private static BuilderRecord IncidentRecord(IncidentFactColumns f, string date, string unit) => new()
    {
        Fact = f,
        Record = ReportLabels.Incident(f.IncidentId, f.RecordNumber),
        Unit = unit,
        Incident = "incident:" + f.IncidentId,
        Date = date switch
        {
            C.Entered => f.EnteredDate,
            C.Approved => f.ApprovedDate,
            _ => f.OccurredDate,
        },
        Hour = date switch
        {
            C.Entered => f.EnteredHour,
            C.Approved => f.ApprovedHour,
            _ => f.OccurredHour,
        },
        LocationId = f.LocationId,
        DateEstimated = date == C.Occurred && f.OccurredEstimated,
        AwaitingReview = f.AwaitingReview,
    };

    private static BuilderRecord ArrestRecord(ArrestFactColumns f, string unit, Guid? charge) => new()
    {
        Fact = f,
        Record = ReportLabels.Arrest(f.ArrestId, f.RecordNumber),
        Unit = unit,
        Person = f.PersonNameId is { } person ? "person:" + person : "arrest:" + f.ArrestId,
        Date = f.ArrestDate,
        Hour = f.ArrestHour,
        LocationId = f.LocationId,
        ChargeId = charge,
    };

    private static BuilderRecord CitationRecord(CitationFactColumns f, string unit, Guid? charge) => new()
    {
        Fact = f,
        Record = ReportLabels.Citation(f.CitationId, f.RecordNumber),
        Unit = unit,
        Date = f.IssueDate,
        Hour = f.IssueHour,
        LocationId = f.LocationId,
        ChargeId = charge,
    };

    // ---- What SQL narrows ----------------------------------------------------------------------------------

    private static IQueryable<T> Incidents<T>(IQueryable<T> query, BuilderPlan plan, ReportRunContext run, string date, IReadOnlyList<ReportDateRange> ranges)
        where T : IncidentFactColumns
    {
        query = date switch
        {
            C.Entered => query.Where(FactRows.InRanges<T>(f => f.EnteredDay, ranges)),
            C.Approved => query.Where(FactRows.InRanges<T>(f => f.ApprovedDay, ranges)),
            _ => query.Where(FactRows.InRanges<T>(f => f.OccurredDay, ranges)),
        };
        if (plan.Filter(C.Status) is { } statuses)
            query = query.Where(f => statuses.Contains(f.Status));
        return Place(query, plan, run, f => f.OwningUnitId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);
    }

    private static IQueryable<OffenseFact> Offenses(
        IQueryable<OffenseFact> query, BuilderPlan plan, ReportRunContext run, string date, IReadOnlyList<ReportDateRange> ranges)
    {
        query = Incidents(query, plan, run, date, ranges).Where(f => GroupA.Contains(f.OffenseCode));
        // D2: unfounded offenses are left out of every crime measure, unless a filter on them asks for them.
        query = Unfounded(plan) switch
        {
            true => query.Where(f => f.Unfounded),
            false => query.Where(f => !f.Unfounded),
            null => query,
        };
        if (plan.Filter(C.OffenseCode) is { } codes)
            query = query.Where(f => codes.Contains(f.OffenseCode));
        if (plan.Filter(C.FbiCategory) is { } categories)
            query = query.Where(f => categories.Contains(f.FbiCategory));
        if (plan.Filter(C.CrimeAgainst) is { } against)
            query = query.Where(f => against.Contains(f.CrimeAgainst));
        return query;
    }

    private static IQueryable<VictimFact> Victims(
        IQueryable<VictimFact> query, BuilderPlan plan, ReportRunContext run, string date, IReadOnlyList<ReportDateRange> ranges)
    {
        query = Incidents(query, plan, run, date, ranges).Where(f => GroupA.Contains(f.OffenseCode));
        query = Unfounded(plan) switch
        {
            true => query.Where(f => f.Unfounded),
            false => query.Where(f => !f.Unfounded),
            null => query,
        };
        if (plan.Filter(C.OffenseCode) is { } codes)
            query = query.Where(f => codes.Contains(f.OffenseCode));
        if (plan.Filter(C.FbiCategory) is { } categories)
            query = query.Where(f => categories.Contains(f.FbiCategory));
        if (plan.Filter(C.CrimeAgainst) is { } against)
            query = query.Where(f => against.Contains(f.CrimeAgainst));
        return query;
    }

    /// <summary>
    /// Which offenses the unfounded rule admits (D2): false (the founded only) unless a filter on <c>unfounded</c> asks for
    /// them; true for the unfounded only; null for both.
    /// </summary>
    internal static bool? Unfounded(BuilderPlan plan) => plan.Filter(C.Unfounded) switch
    {
        null => false,
        var values when values.Contains("yes") && values.Contains("no") => null,
        var values => values.Contains("yes"),
    };

    private static IQueryable<T> Arrests<T>(IQueryable<T> query, BuilderPlan plan, ReportRunContext run, IReadOnlyList<ReportDateRange> ranges)
        where T : ArrestFactColumns =>
        Place(query.Where(FactRows.InRanges<T>(f => f.ArrestDay, ranges)), plan, run, f => f.OwningUnitId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);

    private static IQueryable<T> Citations<T>(IQueryable<T> query, BuilderPlan plan, ReportRunContext run, IReadOnlyList<ReportDateRange> ranges)
        where T : CitationFactColumns =>
        Place(query.Where(FactRows.InRanges<T>(f => f.IssueDay, ranges)), plan, run, f => f.OwningUnitId, f => f.LocationId, f => f.AreaZip, f => f.AreaCity);

    /// <summary>The owning unit (with the units beneath it) and the areas, found through a readable location (D6).</summary>
    private static IQueryable<T> Place<T>(
        IQueryable<T> query, BuilderPlan plan, ReportRunContext run,
        Expression<Func<T, Guid?>> unit, Expression<Func<T, Guid?>> location, Expression<Func<T, string?>> zip, Expression<Func<T, string?>> city)
    {
        if (plan.Units(C.OwningUnit) is { } units)
            query = WhereUnit(query, units, unit);
        Expression<Func<T, string?>> none = _ => null;
        if (plan.Filter(C.Zip) is { } zips)
            query = FactRows.WhereInAreas(query, run, zips, location, zip, none);
        if (plan.Filter(C.City) is { } cities)
            query = FactRows.WhereInAreas(query, run, cities, location, none, city);
        return query;
    }

    private static IQueryable<T> WhereUnit<T>(IQueryable<T> query, BuilderUnits units, Expression<Func<T, Guid?>> unit)
    {
        if (units.IncludesNone)
            return query; // a row with no unit can match: left to the filter on the rows read
        return FactRows.WhereInUnits(query, units.Ids, unit);
    }
}

/// <summary>A unit filter, expanded to the units beneath each unit named, and whether it names "no unit".</summary>
internal sealed record BuilderUnits(IReadOnlySet<Guid> Ids, bool IncludesNone)
{
    public bool Contains(Guid? unit) => unit is { } id ? Ids.Contains(id) : IncludesNone;
}
