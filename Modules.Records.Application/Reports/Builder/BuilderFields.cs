using System.Globalization;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>
/// A builder definition resolved for one run: its source and date field, its filters with their values normalised as the
/// facts store them (areas, D6) and its unit filters expanded to the units beneath them, the code groups it names, and the
/// row-level columns the reader may not see (D11), which are left out and named.
/// </summary>
internal sealed class BuilderPlan
{
    public required ReportSourceDefinition Source { get; init; }
    public required ReportDefinition Definition { get; init; }
    public required ReportDateField DateField { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Filters { get; init; }
    public required IReadOnlyDictionary<string, BuilderUnits> UnitFilters { get; init; }
    public required IReadOnlyList<BuilderCodeGroup> CodeGroups { get; init; }

    /// <summary>The row-level columns shown, in order: the definition's, less those the reader may not see.</summary>
    public required IReadOnlyList<string> RowFields { get; init; }

    public required IReadOnlyList<ReportWithheld> NotIncluded { get; init; }

    /// <summary>The saved report that ran, with its version, or null for a definition sent with the request.</summary>
    public Guid? SavedReportId { get; init; }
    public int? SavedReportVersion { get; init; }
    public string? SavedReportName { get; init; }

    public IReadOnlyList<string>? Filter(string field) => Filters.TryGetValue(field, out var values) ? values : null;

    public BuilderUnits? Units(string field) => UnitFilters.TryGetValue(field, out var units) ? units : null;

    /// <summary>Every field the run reads a value of: its dimensions, its filters and its row-level columns.</summary>
    public IReadOnlySet<string> FieldsUsed => Definition.Rows
        .Append(Definition.Columns)
        .Concat(Definition.Filters.Select(f => f.Field))
        .Concat(RowFields)
        .OfType<string>()
        .Where(f => f != SavedReports.PeriodDimension)
        .ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// The value of each catalog field on a row a builder run read (D23): the keys its dimension groups by and its filter
/// matches. A field derived from another record reads that record through the reader's visible sets
/// (<see cref="BuilderLookups"/>); a value that depends on the clock is computed now (D33). A field that can hold several
/// values (an offense's weapons) gives each once.
/// </summary>
internal static class BuilderFields
{
    private static readonly IReadOnlyList<string> NoneValue = [ReportFieldDefinition.None];
    private static IReadOnlyList<string> One(string? value) => value is null ? NoneValue : [value];
    private static IReadOnlyList<string> YesNo(bool value) => [value ? "yes" : "no"];
    private static IReadOnlyList<string> Id(Guid? id) => id is { } value ? [value.ToString("D")] : NoneValue;

    /// <summary>The keys of <paramref name="field"/> on <paramref name="record"/>.</summary>
    public static IReadOnlyList<string> Read(string field, BuilderRecord record, BuilderLookups lookups)
    {
        // Fields every source with a place shares, and the date's own.
        switch (field)
        {
            case C.Hour:
                return record.Hour is { } hour ? [hour.ToString(CultureInfo.InvariantCulture)] : NoneValue;
            case C.DayOfWeek:
                return [record.Date.DayOfWeek.ToString()];
            case C.Zip or C.City or C.HundredBlock:
                return [Area(field, record, lookups)];
            case C.Address:
                return [record.LocationId is not { } location ? ReportLabels.NoLocation
                    : lookups.UnreadableLocations.Contains(location) ? ReportLabels.UnreadableLocation
                    : location.ToString("D")];
        }

        return record.Fact switch
        {
            OffenseFact o => Offense(field, o, record, lookups),
            VictimFact v => Victim(field, v, record, lookups),
            IncidentFact i => Incident(field, i, lookups) ?? IncidentColumns(field, i, lookups),
            ArrestChargeFact c => Charge(field, c.ChargeId, c.Level, c.NibrsCode, c.FbiCategory, c.DpsOffenseCode, lookups) ?? Arrest(field, c, lookups),
            ArrestFact a => Arrest(field, a, lookups),
            ViolationFact v => Charge(field, v.ChargeId, v.Level, v.NibrsCode, v.FbiCategory, v.DpsOffenseCode, lookups) ?? Citation(field, v, lookups),
            CitationFact c => Citation(field, c, lookups),
            CaseFact c => Case(field, c, lookups),
            _ => throw Unknown(field, record),
        };
    }

    private static string Area(string field, BuilderRecord record, BuilderLookups lookups)
    {
        if (record.LocationId is not { } location)
            return ReportLabels.NoLocation;
        if (lookups.UnreadableLocations.Contains(location))
            return ReportLabels.UnreadableLocation;
        var (zip, city, block) = record.Fact switch
        {
            IncidentFactColumns f => (f.AreaZip, f.AreaCity, f.HundredBlock),
            ArrestFactColumns f => (f.AreaZip, f.AreaCity, f.HundredBlock),
            CitationFactColumns f => (f.AreaZip, f.AreaCity, f.HundredBlock),
            _ => (null, null, null),
        };
        var value = field switch
        {
            C.Zip => zip,
            C.City => city,
            _ => block,
        };
        return string.IsNullOrWhiteSpace(value) ? ReportLabels.NoArea : value.Replace('|', '/');
    }

    private static IReadOnlyList<string>? Incident(string field, IncidentFact f, BuilderLookups lookups) => field switch
    {
        C.ReviewStatus => [f.ReviewStatus],
        C.HasGroupA => YesNo(f.HasGroupAOffense),
        C.CfsNumber => YesNo(f.HasCfsNumber),
        _ => null,
    };

    private static IReadOnlyList<string> IncidentColumns(string field, IncidentFactColumns f, BuilderLookups lookups) => field switch
    {
        C.Status => [f.Status],
        C.AwaitingReview => YesNo(f.AwaitingReview),
        C.OwningUnit => Id(f.OwningUnitId),
        C.FamilyViolence => YesNo(f.FamilyViolence),
        // D7: cleared by an arrest or citation the reader may open; else exceptionally; else not cleared.
        C.Cleared => [lookups.ClearanceByIncident.TryGetValue(f.IncidentId, out var cleared) ? cleared
            : f.ExceptionalClearanceDate is not null ? "exceptional" : "not-cleared"],
        C.CaseStatus => One(lookups.CaseByIncident.GetValueOrDefault(f.IncidentId)),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a field of an incident's rows."),
    };

    private static IReadOnlyList<string> OffenseColumns(
        string field, IncidentFactColumns f, string code, string category, string crimeAgainst, bool attempted, bool unfounded, BuilderLookups lookups) => field switch
    {
        C.OffenseCode => [code],
        C.FbiCategory => [category],
        C.CrimeAgainst => [crimeAgainst],
        C.Attempted => [attempted ? "attempted" : "completed"],
        C.Unfounded => YesNo(unfounded),
        C.CodeGroup => Groups(lookups, ReportCodeGroupKinds.Nibrs, code),
        _ => IncidentColumns(field, f, lookups),
    };

    private static IReadOnlyList<string> Offense(string field, OffenseFact o, BuilderRecord record, BuilderLookups lookups) => field switch
    {
        C.LocationType => One(o.LocationType),
        C.Weapon => o.Weapons is null
            ? ["none"]
            : o.Weapons.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(C.WeaponCategoryOf).Distinct(StringComparer.Ordinal).ToList(),
        C.Firearm => YesNo(o.FirearmUsed),
        C.Bias => YesNo(o.BiasMotivation),
        C.MethodOfEntry => One(o.MethodOfEntry),
        C.CriminalActivity => o.CriminalActivities is null
            ? NoneValue
            : o.CriminalActivities.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList(),
        _ => OffenseColumns(field, o, o.OffenseCode, o.FbiCategory, o.CrimeAgainst, o.Attempted, o.Unfounded, lookups),
    };

    private static IReadOnlyList<string> Victim(string field, VictimFact v, BuilderRecord record, BuilderLookups lookups) => field switch
    {
        C.VictimType => [v.VictimType],
        C.AgeBand => [v.AgeBand],
        C.Sex => One(v.Sex),
        C.Race => One(v.Race),
        C.Ethnicity => One(v.Ethnicity),
        C.ResidentStatus => One(v.ResidentStatus),
        C.Injury => YesNo(v.InjuryPresent),
        C.Relationship => [v.RelationshipCategory],
        _ => OffenseColumns(field, v, v.OffenseCode, v.FbiCategory, v.CrimeAgainst, v.Attempted, v.Unfounded, lookups),
    };

    private static IReadOnlyList<string> Arrest(string field, ArrestFactColumns a, BuilderLookups lookups) => field switch
    {
        C.ArrestType => One(a.ArrestType),
        C.MostSeriousCharge => Id(a.MostSeriousChargeId),
        C.MostSeriousLevel => One(a.MostSeriousLevel),
        C.MostSeriousCategory => [CategoryOf(a.MostSeriousNibrsCode)],
        C.MostSeriousNibrsCode => One(a.MostSeriousNibrsCode),
        C.NibrsArrestOffense => One(a.NibrsArrestOffenseCode),
        C.AgeBand => [a.AgeBand],
        C.Sex => One(a.Sex),
        C.Race => One(a.Race),
        C.Ethnicity => One(a.Ethnicity),
        // D33: whether it is juvenile is whether it carries the Juvenile restriction now.
        C.Juvenile => YesNo(lookups.Juvenile.Contains(a.ArrestId)),
        C.OwningUnit => Id(a.OwningUnitId),
        // D23: through the incidents the reader may open.
        C.LinkedIncident => YesNo(lookups.LinkedToIncident.Contains(a.ArrestId)),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a field of an arrest's rows."),
    };

    private static IReadOnlyList<string>? Charge(
        string field, Guid chargeId, string? level, string? nibrs, string? category, string? dps, BuilderLookups lookups) => field switch
    {
        C.Charge => [chargeId.ToString("D")],
        C.Statute => One(lookups.Statutes.GetValueOrDefault(chargeId)),
        C.ChargeLevel => One(level),
        C.NibrsCode => One(nibrs),
        C.ChargeCategory => [CategoryOf(nibrs)],
        C.DpsCode => One(dps),
        C.CodeGroup => [.. Groups(lookups, ReportCodeGroupKinds.Nibrs, nibrs), .. Groups(lookups, ReportCodeGroupKinds.DpsOffense, dps)],
        _ => null,
    };

    private static IReadOnlyList<string> Citation(string field, CitationFactColumns c, BuilderLookups lookups) => field switch
    {
        C.Court => Id(c.CourtId),
        C.NeedsCorrection => YesNo(lookups.NeedingCorrection.Contains(c.CitationId)),
        // A badge is typed text: the row key's separator is spelt '/' in it, as a statute's is.
        C.Officer => One(c.OfficerKey?.Replace(BuilderEvaluation.KeySeparator, '/')),
        C.OwningUnit => Id(c.OwningUnitId),
        C.ViolationCount => [c.ViolationCount.ToString(CultureInfo.InvariantCulture)],
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a field of a citation's rows."),
    };

    private static IReadOnlyList<string> Case(string field, CaseFact c, BuilderLookups lookups)
    {
        var today = lookups.Today.DayNumber;
        var status = Enum.TryParse<CaseStatus>(c.Status, out var parsed) ? parsed : (CaseStatus?)null;
        switch (field)
        {
            case C.CaseState:
                return [c.Status];
            case C.Disposition:
                return One(c.Disposition);
            case C.AssignedUnit:
                return Id(c.AssignedUnitId);
            case C.Investigator:
                return Id(c.InvestigatorUserId);
            case C.CaseAge:
            {
                if (CaseAges.Age(c, status, today) is not { } age)
                    return [status == CaseStatus.Suspended ? "suspended" : "closed"];
                return [age switch { <= 30 => "0-30", <= 60 => "31-60", <= 90 => "61-90", <= 180 => "91-180", _ => "181+" }];
            }
            case C.Stalled:
                return YesNo(CaseAges.Stalled(c, status, today, lookups.StalledAfterDays) is not null);
            case C.Screening:
                return One(c.ScreeningDecision);
            case C.Solvability:
                return [c.SolvabilityFactorCount.ToString(CultureInfo.InvariantCulture)];
            case C.TaskOverdue:
                return YesNo(c.OpenTaskCount > 0 && c.NextTaskDueOn is { } due && due.DayNumber < today);
            case C.FilingStatus:
                return One(c.LatestFilingStatus);
            case C.OwningUnit:
                return Id(c.OwningUnitId);
            default:
                throw new ArgumentOutOfRangeException(nameof(field), field, "Not a field of a case's rows.");
        }
    }

    /// <summary>A charge's FBI category by its NIBRS code (D5), "group-b" for a Group B code, "none" for no code.</summary>
    private static string CategoryOf(string? nibrs) =>
        nibrs is not { } code ? ReportFieldDefinition.None
        : NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA ? NibrsOffenseGroups.CategoryOf(code)
        : "group-b";

    /// <summary>The ids of the run's code groups of <paramref name="kind"/> that list <paramref name="code"/> (D26).</summary>
    private static IReadOnlyList<string> Groups(BuilderLookups lookups, string kind, string? code) =>
        code is null
            ? []
            : lookups.CodeGroups.Where(g => g.Kind == kind && g.Codes.Contains(code)).Select(g => g.Id.ToString("D")).ToList();

    private static ArgumentOutOfRangeException Unknown(string field, BuilderRecord record) =>
        new(nameof(field), field, $"No field {field} on a row of {record.Fact.GetType().Name}.");
}

/// <summary>The figures a case is aged and judged stalled by when the report runs (D9), as case workload reads them.</summary>
internal static class CaseAges
{
    /// <summary>
    /// An open case's days since assignment, or since opening while unassigned; null for a suspended or closed case, which
    /// D9 does not count as open (a suspended case is aged from its suspension, on rows of its own).
    /// </summary>
    public static int? Age(CaseFact c, CaseStatus? status, int today) =>
        status is { } s && CaseStatuses.IsOpen(s) ? Math.Max(0, today - (c.AssignedDate ?? c.OpenedDate).DayNumber) : null;

    /// <summary>
    /// The days a case being worked has been quiet, when that is <paramref name="stalledAfter"/> or more; null otherwise. By
    /// the Cases list's rule, quiet since the later of its last activity and its assignment (the standard report's).
    /// </summary>
    public static int? Stalled(CaseFact c, CaseStatus? status, int today, int stalledAfter)
    {
        if (status is not { } s || !CaseStatuses.IsWorking(s))
            return null;
        var start = (c.AssignedDate ?? c.OpenedDate).DayNumber;
        var quietSince = c.LastActivityDate is { } last && last.DayNumber > start ? last.DayNumber : start;
        return today - quietSince >= stalledAfter ? today - quietSince : null;
    }

    /// <summary>Days from the assignment to the first activity since; null while unassigned or quiet.</summary>
    public static int? FirstActivity(CaseFact c) =>
        c.AssignedDate is { } assigned && c.FirstActivityDate is { } first ? first.DayNumber - assigned.DayNumber : null;
}
