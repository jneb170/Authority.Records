using System.Text.Json.Serialization;

namespace Modules.Records.Application.Reports.Measures;

/// <summary>What kind of figure a measure gives (D1), which decides how it is tallied and what its drill-down lists.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeasureKind>))]
public enum MeasureKind
{
    /// <summary>A count of the rows the measure counts; its drill-down lists them.</summary>
    Count,

    /// <summary>A count of distinct units (incidents, persons) among the rows; its drill-down lists each unit once.</summary>
    DistinctCount,

    /// <summary>A median of the rows' values; its drill-down lists the rows it was computed over, each with its value.</summary>
    Median,

    /// <summary>The 90th percentile of the rows' values; its drill-down lists the rows, each with its value.</summary>
    Percentile90,

    /// <summary>
    /// A rate: its numerator measure's count over its denominator measure's. Its drill-down lists the numerator's rows and
    /// the denominator's rows apart (<c>ReportCellPart</c>).
    /// </summary>
    Rate,
}

/// <summary>
/// One measure (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>, D1): the single definition every standard report,
/// the analytics page, drill-down and (from PR 5) every print and file use. Its six counting choices (the
/// <c>police-analytics</c> skill) are stated here, and <see cref="HowCounted"/> is what the screen shows and every output
/// prints under "How this is counted". Which rows it counts is decided once per run, by the report's evaluation
/// (<c>StandardReportEvaluators</c>), whose items both the figure and its drill-down read (<c>ReportTable</c>).
/// </summary>
public sealed record MeasureDefinition
{
    public required string Key { get; init; }
    public required string Title { get; init; }

    /// <summary>The unit counted, named in the title (D1): never mixed in one column.</summary>
    public required string Unit { get; init; }

    /// <summary>The fact table the measure reads (<see cref="ReportSources"/>).</summary>
    public required string Source { get; init; }

    public MeasureKind Kind { get; init; } = MeasureKind.Count;

    /// <summary>Which offenses or records count (D5).</summary>
    public required string Classification { get; init; }

    /// <summary>Which date places a record in the period (D3); null for a figure at the time of the run.</summary>
    public string? DateBasis { get; init; }

    /// <summary>Which records are reportable for it (D2).</summary>
    public required string StatusRule { get; init; }

    public string Geography { get; init; } = "The ZIP code, the city or an area of the agency's own layers of the location on the record, with a row for no location (D6; 1.12, D24).";

    /// <summary>The figure's comparisons (D4), or that it has none.</summary>
    public string Comparison { get; init; } = "The prior period of the same length and the same period last year.";

    /// <summary>For a <see cref="MeasureKind.Rate"/>, the measure counted above the line.</summary>
    public string? Numerator { get; init; }

    /// <summary>For a <see cref="MeasureKind.Rate"/>, the measure counted below the line.</summary>
    public string? Denominator { get; init; }

    /// <summary>A figure at the time of the run, with no period and no comparison (D9, D20).</summary>
    public bool AtRunTime => DateBasis is null;

    /// <summary>
    /// What the screen and every output say about how the measure counts (D1), for the run's date basis: a measure dated by
    /// occurrence says so by default, and the entered or approval date when the run chose it (D2), so the note never
    /// describes a date the run did not use.
    /// </summary>
    public string HowCountedFor(ReportDateBasis? basis) =>
        basis is null or ReportDateBasis.Occurred || DateBasis != ReportMeasures.OccurredBasis
            ? HowCounted
            : (this with { DateBasis = ReportMeasures.DatedBy(basis.Value) }).HowCounted;

    /// <summary>
    /// What a builder run says about how the measure counts (D1, D24): dated by the date field the definition chose, which
    /// <paramref name="describes"/> names, where the measure is dated at all.
    /// </summary>
    public string HowCountedDatedBy(string? describes) =>
        DateBasis is null || describes is null ? HowCounted : (this with { DateBasis = describes }).HowCounted;

    /// <summary>What the screen and every output say about how the measure counts (D1), dated by its default basis.</summary>
    public string HowCounted =>
        string.Join(" ", new[]
        {
            $"Counts {Unit.ToLowerInvariant()}s.",
            Classification,
            StatusRule,
            DateBasis is null ? "As at the time of the report." : $"Dated by {DateBasis}.",
            Kind == MeasureKind.Rate ? $"A rate: {Numerator} over {Denominator}, \"n/a\" when the second is 0." : null,
            "Only records you may open are counted.",
        }.Where(t => !string.IsNullOrWhiteSpace(t)));
}

/// <summary>The fact tables a measure reads (D33), named by their grain.</summary>
public static class ReportSources
{
    public const string Incidents = "Incidents";
    public const string Offenses = "Offenses";
    public const string Victims = "Victims";
    public const string Arrests = "Arrests";
    public const string ArrestCharges = "ArrestCharges";
    public const string Citations = "Citations";
    public const string Violations = "Violations";
    public const string Clearances = "Clearances";
    public const string Cases = "Cases";
}

/// <summary>
/// Every measure (D1), in one place. A standard report is a list of these with fixed dimensions; the builder (PR 7) will
/// choose only from them.
/// </summary>
public static class ReportMeasures
{
    private const string Reportable =
        "Incidents that have left Draft and are neither voided nor deleted; one reopened or amended and waiting for review again is still counted, and the output says how many.";
    private const string GroupA = "NIBRS Group A offenses; unfounded offenses are left out.";
    private const string Occurred =
        "when the offense occurred, in the incident's own time zone (the reported date, else the entered date, when that is unknown, as NIBRS data element 3)";

    /// <summary>The date basis of a measure dated by occurrence, which a run may change to the entered or approval date.</summary>
    internal const string OccurredBasis = Occurred;

    /// <summary>How a run's date basis is described in a counting note.</summary>
    public static string DatedBy(ReportDateBasis basis) => basis switch
    {
        ReportDateBasis.Entered => "the date the incident was entered, in the agency's time zone",
        ReportDateBasis.Approved => "the date the incident first left Draft, in the agency's time zone",
        _ => Occurred,
    };
    private const string ArrestDate = "the arrest date in the arrest's own time zone (NIBRS data element 42)";
    private const string IssueDate = "the issue date in the citation's own time zone";
    private const string ArrestStatus = "Arrests past Draft that are not deleted or voided.";
    private const string CitationStatus = "Issued citations that are not deleted.";
    private const string CaseStatus = "Cases whose incident is neither voided nor deleted.";

    public const string IncidentsEntered = "incidents.entered";
    public const string IncidentsApproved = "incidents.approved";
    public const string IncidentsDistinct = "incidents.distinct";
    public const string IncidentsOpenNow = "incidents.open-now";
    public const string Offenses = "offenses";
    public const string OffensesCompleted = "offenses.completed";
    public const string OffensesAttempted = "offenses.attempted";
    public const string OffensesNibrsConvention = "offenses.nibrs-convention";
    public const string Victims = "victims";
    public const string Arrests = "arrests";
    public const string ArrestsAdult = "arrests.adult";
    public const string ArrestsJuvenile = "arrests.juvenile";
    public const string Arrestees = "arrestees";
    public const string ArrestCharges = "arrest-charges";
    public const string Citations = "citations";
    public const string Violations = "violations";
    public const string CitationsNeedingCorrection = "citations.needing-correction";
    public const string Clearances = "clearances";
    public const string ClearancesByArrest = "clearances.by-arrest";
    public const string ClearancesExceptional = "clearances.exceptional";
    public const string ClearancesRate = "clearances.rate";
    public const string ClearancesCohort = "clearances.cohort";
    public const string ClearancesCohortRate = "clearances.cohort-rate";
    public const string ClearancesJuvenile = "clearances.juvenile";
    public const string CasesOpen = "cases.open";
    public const string CasesStalled = "cases.stalled";
    public const string CasesAge = "cases.age";
    public const string CasesSuspended = "cases.suspended";
    public const string CasesSuspendedAge = "cases.suspended-age";
    public const string CasesOpened = "cases.opened";
    public const string CasesClosed = "cases.closed";
    public const string CasesFirstActivity = "cases.first-activity";
    public const string CasesFirstActivityP90 = "cases.first-activity-p90";
    public const string CasesFirstActivityNone = "cases.first-activity-none";

    // The builder's own measures (1.28, D24): a count per source where no standard measure counts that source's rows by a
    // date the builder chooses (D3), and the case medians over the cases counted.
    public const string IncidentsCounted = "incidents";
    public const string VictimIncidents = "victims.incidents";
    public const string CasesCounted = "cases";
    public const string CasesMedianAge = "cases.median-age";
    public const string CasesMedianFirstActivity = "cases.median-first-activity";

    public static readonly IReadOnlyList<MeasureDefinition> All =
    [
        new()
        {
            Key = IncidentsEntered, Title = "Incidents entered", Unit = "Incident", Source = ReportSources.Incidents,
            Classification = "Every reportable incident, with or without a Group A offense (an activity measure).",
            StatusRule = Reportable, DateBasis = "the date the incident was entered, in the agency's time zone",
        },
        new()
        {
            Key = IncidentsApproved, Title = "Incidents approved", Unit = "Incident", Source = ReportSources.Incidents,
            Classification = "Every reportable incident, with or without a Group A offense.",
            StatusRule = Reportable,
            DateBasis = "the date the incident first left Draft, in the agency's time zone (a processing date, so a list read once does not change)",
        },
        new()
        {
            Key = IncidentsDistinct, Title = "Incidents with a Group A offense", Unit = "Incident", Source = ReportSources.Offenses,
            Kind = MeasureKind.DistinctCount,
            Classification = "Distinct incidents among the offense rows counted: " + GroupA,
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = IncidentsOpenNow, Title = "Open incidents", Unit = "Incident", Source = ReportSources.Incidents,
            Classification = "Reportable incidents whose status is Open.", StatusRule = Reportable,
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = Offenses, Title = "Offenses", Unit = "Offense", Source = ReportSources.Offenses,
            Classification = GroupA + " An incident with a burglary and an assault counts in both rows.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = OffensesCompleted, Title = "Offenses completed", Unit = "Offense", Source = ReportSources.Offenses,
            Classification = GroupA + " Completed offenses only (NIBRS data element 7 is C).",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = OffensesAttempted, Title = "Offenses attempted", Unit = "Offense", Source = ReportSources.Offenses,
            Classification = GroupA + " Attempted offenses only (NIBRS data element 7 is A).",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = OffensesNibrsConvention, Title = "Offenses, as the FBI counts them", Unit = "Offense", Source = ReportSources.Offenses,
            Classification = GroupA + " Crimes against persons are counted once per victim, property and society crimes once per offense, " +
                             "as the FBI publishes them; motor vehicle theft is counted by offense until stolen vehicles are recorded.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = Victims, Title = "Victims", Unit = "Victim", Source = ReportSources.Victims,
            Classification = "Each victim's connection to a Group A offense; unfounded offenses are left out.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = Arrests, Title = "Arrests", Unit = "Arrest", Source = ReportSources.Arrests,
            Classification = "Each arrest once, under its most serious charge (D8).", StatusRule = ArrestStatus, DateBasis = ArrestDate,
        },
        new()
        {
            Key = ArrestsAdult, Title = "Arrests of adults", Unit = "Arrest", Source = ReportSources.Arrests,
            Classification = "Arrests that do not carry the juvenile restriction (the person was at least the agency's adult age).",
            StatusRule = ArrestStatus, DateBasis = ArrestDate,
        },
        new()
        {
            Key = ArrestsJuvenile, Title = "Arrests of juveniles", Unit = "Arrest", Source = ReportSources.Arrests,
            Classification = "Arrests that carry the juvenile restriction (the person was under the agency's adult age).",
            StatusRule = ArrestStatus, DateBasis = ArrestDate,
        },
        new()
        {
            Key = Arrestees, Title = "Persons arrested", Unit = "Person", Source = ReportSources.Arrests, Kind = MeasureKind.DistinctCount,
            Classification = "Distinct name records among the arrests counted; an arrest with no linked name counts as one person.",
            StatusRule = ArrestStatus, DateBasis = ArrestDate,
        },
        new()
        {
            Key = ArrestCharges, Title = "Arrest charges", Unit = "Charge", Source = ReportSources.ArrestCharges,
            Classification = "Every charge on the arrests counted: an arrest with three charges counts three times.",
            StatusRule = ArrestStatus, DateBasis = ArrestDate,
        },
        new()
        {
            Key = Citations, Title = "Citations issued", Unit = "Citation", Source = ReportSources.Citations,
            Classification = "Each issued citation once.", StatusRule = CitationStatus, DateBasis = IssueDate,
        },
        new()
        {
            Key = Violations, Title = "Violations cited", Unit = "Violation", Source = ReportSources.Violations,
            Classification = "Every charge on the citations counted.", StatusRule = CitationStatus, DateBasis = IssueDate,
        },
        new()
        {
            Key = CitationsNeedingCorrection, Title = "Issued citations needing correction", Unit = "Citation", Source = ReportSources.Citations,
            Classification = "Issued citations that lack what the law requires on a citation, as the Citations list's filter reads them.",
            StatusRule = CitationStatus, Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = Clearances, Title = "Offenses cleared", Unit = "Offense", Source = ReportSources.Clearances,
            Classification = GroupA + " Every offense on an incident cleared in the period, by arrest or by exceptional means (NIBRS clears incidents).",
            StatusRule = Reportable, DateBasis = "the date the incident was cleared: the earliest arrest or citation you may open that reports it, else its exceptional clearance date",
        },
        new()
        {
            Key = ClearancesByArrest, Title = "Offenses cleared by arrest", Unit = "Offense", Source = ReportSources.Clearances,
            Classification = GroupA + " Offenses on incidents cleared by an arrest or citation you may open that reports the incident's arrestee.",
            StatusRule = Reportable, DateBasis = "the earliest such arrest's date (NIBRS data element 42) or citation's issue date",
        },
        new()
        {
            Key = ClearancesExceptional, Title = "Offenses cleared exceptionally", Unit = "Offense", Source = ReportSources.Clearances,
            Classification = GroupA + " Offenses on incidents cleared by exceptional means and not by an arrest you may open.",
            StatusRule = Reportable, DateBasis = "the exceptional clearance date (NIBRS data element 5)",
        },
        new()
        {
            Key = ClearancesRate, Title = "Clearance rate (FBI convention)", Unit = "Offense", Source = ReportSources.Clearances, Kind = MeasureKind.Rate,
            Numerator = Clearances, Denominator = Offenses,
            Classification = "Offenses cleared in the period over offenses occurring in it. It mixes cohorts, so it can pass 100%.",
            StatusRule = Reportable, DateBasis = "each count's own date",
        },
        new()
        {
            Key = ClearancesCohort, Title = "Offenses occurring in the period and cleared since", Unit = "Offense", Source = ReportSources.Clearances,
            Classification = GroupA + " Of the offenses occurring in the period, those on incidents cleared, by arrest or exceptionally, by the date of the report.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = ClearancesCohortRate, Title = "Clearance rate (offenses occurring in the period)", Unit = "Offense", Source = ReportSources.Clearances,
            Kind = MeasureKind.Rate, Numerator = ClearancesCohort, Denominator = Offenses,
            Classification = "The share of the offenses occurring in the period that were cleared by the date of the report.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = ClearancesJuvenile, Title = "Offenses cleared by the arrest of persons under 18", Unit = "Offense", Source = ReportSources.Clearances,
            Classification = GroupA + " Of the offenses cleared by arrest, those where every arrestee you may open was under 18 at the arrest (the FBI's convention).",
            StatusRule = Reportable, DateBasis = "the earliest such arrest's date",
        },
        new()
        {
            Key = CasesOpen, Title = "Open cases", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases in any status but Suspended and Closed; unassigned cases are open.", StatusRule = CaseStatus,
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesStalled, Title = "Open cases with no recent activity", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases being worked (assigned, and neither suspended nor closed) with no activity logged for the agency's CaseStalledAfterDays or more, counted from the later of the last activity and the assignment, as the Cases list decides it, in whole days of the agency's calendar.",
            StatusRule = CaseStatus, Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesAge, Title = "Median age of open cases, in days", Unit = "Case", Source = ReportSources.Cases, Kind = MeasureKind.Median,
            Classification = "Days since assignment, or since the case was opened while it is unassigned.", StatusRule = CaseStatus,
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesSuspended, Title = "Suspended cases", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases whose status is Suspended, apart from the open ones.", StatusRule = CaseStatus,
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesSuspendedAge, Title = "Median time suspended, in days", Unit = "Case", Source = ReportSources.Cases, Kind = MeasureKind.Median,
            Classification = "Days since a suspended case was suspended.", StatusRule = CaseStatus,
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesOpened, Title = "Cases opened", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases opened in the period.", StatusRule = CaseStatus, DateBasis = "the date the case was opened, in the agency's time zone",
        },
        new()
        {
            Key = CasesClosed, Title = "Cases closed", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases closed in the period, by the disposition recorded. An administrative closure is not a clearance.",
            StatusRule = CaseStatus, DateBasis = "the date the case was closed, in the agency's time zone",
        },
        new()
        {
            Key = CasesFirstActivity, Title = "Median days from assignment to first activity", Unit = "Case", Source = ReportSources.Cases,
            Kind = MeasureKind.Median,
            Classification = "For cases assigned in the period with an activity logged since: days from the assignment to the first activity.",
            StatusRule = CaseStatus, DateBasis = "the date of the current assignment, in the agency's time zone",
            Comparison = "None.",
        },
        new()
        {
            Key = CasesFirstActivityP90, Title = "90th percentile of days from assignment to first activity", Unit = "Case", Source = ReportSources.Cases,
            Kind = MeasureKind.Percentile90,
            Classification = "As the median, at the 90th percentile.",
            StatusRule = CaseStatus, DateBasis = "the date of the current assignment, in the agency's time zone",
            Comparison = "None.",
        },
        new()
        {
            Key = CasesFirstActivityNone, Title = "Cases assigned with no activity yet", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Cases assigned in the period with no activity logged since the assignment.",
            StatusRule = CaseStatus, DateBasis = "the date of the current assignment, in the agency's time zone",
        },
        new()
        {
            Key = IncidentsCounted, Title = "Incidents", Unit = "Incident", Source = ReportSources.Incidents,
            Classification = "Each reportable incident once, with or without a Group A offense.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = VictimIncidents, Title = "Incidents with a victim counted", Unit = "Incident", Source = ReportSources.Victims,
            Kind = MeasureKind.DistinctCount,
            Classification = "Distinct incidents among the victim rows counted: victims of Group A offenses; unfounded offenses are left out.",
            StatusRule = Reportable, DateBasis = Occurred,
        },
        new()
        {
            Key = CasesCounted, Title = "Cases", Unit = "Case", Source = ReportSources.Cases,
            Classification = "Each case once. An administrative closure is not a clearance.",
            StatusRule = CaseStatus, DateBasis = "the date the case was opened, in the agency's time zone",
        },
        new()
        {
            Key = CasesMedianAge, Title = "Median age of the open cases counted, in days", Unit = "Case", Source = ReportSources.Cases,
            Kind = MeasureKind.Median,
            Classification = "Of the cases counted that are open (neither suspended nor closed): days since assignment, or since the case was opened while it is unassigned, at the time of the report.",
            StatusRule = CaseStatus, DateBasis = "the date the case was opened, in the agency's time zone",
            Comparison = "None: a figure at the time of the report.",
        },
        new()
        {
            Key = CasesMedianFirstActivity, Title = "Median days from assignment to first activity", Unit = "Case", Source = ReportSources.Cases,
            Kind = MeasureKind.Median,
            Classification = "Of the cases counted that are assigned and have an activity logged since: days from the assignment to the first activity.",
            StatusRule = CaseStatus, DateBasis = "the date the case was opened, in the agency's time zone",
            Comparison = "None.",
        },
    ];

    private static readonly IReadOnlyDictionary<string, MeasureDefinition> ByKey = All.ToDictionary(m => m.Key, StringComparer.Ordinal);

    /// <summary>The measure with <paramref name="key"/>; throws for an unknown key, which is a programming error.</summary>
    public static MeasureDefinition Get(string key) =>
        ByKey.TryGetValue(key, out var measure) ? measure : throw new KeyNotFoundException($"No measure {key}.");

    public static MeasureDefinition? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var measure) ? measure : null;
}
