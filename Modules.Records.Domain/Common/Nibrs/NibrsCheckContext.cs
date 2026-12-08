namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// What the NIBRS check needs to know beyond the incident itself: the agency's state and ORI,
/// whether it reports cargo theft, and the dates the date rules compare, all agency-local. The
/// application layer builds it (<c>IncidentNibrsContext.BuildAsync</c>) so the check stays a pure
/// function of its inputs.
/// </summary>
/// <param name="State">The agency's state (<see cref="ConfigurationKeys.AgencyState"/>).</param>
/// <param name="Ori">The agency's ORI (<see cref="ConfigurationKeys.AgencyOri"/>), or null when it is not set.</param>
/// <param name="ReportsCargoTheft">The agency reports DE 2A (<see cref="ConfigurationKeys.NibrsReportsCargoTheft"/>).</param>
/// <param name="IncidentDate">
/// DE 3: the incident's date in its own zone, or, when the occurrence date is unknown, the date the
/// report was taken (reported with Report Date Indicator R). Null only in tests that leave the date
/// rules out.
/// </param>
/// <param name="Today">The agency's date today, for the "not after today" rules.</param>
/// <param name="Arrestees">The incident's Arrestee Segments (roadmap 1.2): its reportable apprehensions with DE 40 and DE 44.</param>
/// <param name="NotYetReported">Labels of linked arrests and citations not reported yet (drafts, unissued), for RMS-004.</param>
public sealed record NibrsCheckContext(
    StateProfile State,
    string? Ori,
    bool ReportsCargoTheft,
    DateOnly? IncidentDate,
    DateOnly Today,
    IReadOnlyList<NibrsArrestee>? Arrestees = null,
    IReadOnlyList<string>? NotYetReported = null)
{
    public IReadOnlyList<NibrsArrestee> ArresteeList => Arrestees ?? [];
    public IReadOnlyList<string> NotYetReportedList => NotYetReported ?? [];

    /// <summary>
    /// DE 3's hour (0 to 23) in the incident's own zone, or null when it is unknown: the occurrence date is
    /// unknown, or the time is exactly local 00:00, which is how a date entered without a time is stored
    /// (specification 1.2, section 1). Read by the reportable projection (<see cref="NibrsIncidentReport"/>).
    /// </summary>
    public int? IncidentHour { get; init; }

    /// <summary>
    /// DE 3 is the date the report was taken, reported with Report Date Indicator R, because the occurrence
    /// date is unknown.
    /// </summary>
    public bool IsReportDate { get; init; }

    /// <summary>
    /// The incident's property entries (roadmap 1.10N, D11): its property involvements in an official role, loaded
    /// agency-pinned by <c>IncidentNibrsContext</c> (D12, <c>IncidentNibrsProperty</c>). Null only where no loader ran (tests
    /// that leave the property out): then the projection writes no Property Segment and the check runs no property rule.
    /// </summary>
    public IReadOnlyList<NibrsPropertyEntry>? Property { get; init; }

    /// <summary>
    /// The incident's property entries in a local role (roadmap 1.10N, D1 and D18), loaded with <see cref="Property"/>: never
    /// reported, only named by the messages of 074 and 078. Null where no loader ran.
    /// </summary>
    public IReadOnlyList<NibrsLocalPropertyEntry>? LocalProperty { get; init; }

    /// <summary><see cref="LocalProperty"/>, or none.</summary>
    public IReadOnlyList<NibrsLocalPropertyEntry> LocalPropertyList => LocalProperty ?? [];

    /// <summary>
    /// How many property entries in an official role are on the arrests and citations linked to the incident, which NIBRS
    /// never reports (roadmap 1.10N, D1), leaving out an item the incident itself reports: RMS-019 points them out (1.10N
    /// PR 4c). Loaded with <see cref="Property"/>, inside the incident's agency; 0 while <see cref="Property"/> is null.
    /// </summary>
    public int LinkedRecordPropertyCount { get; init; }

    /// <summary>
    /// The agency's drug order (<see cref="ConfigurationKeys.NibrsDrugPriority"/>, roadmap 1.10N D7), which decides the two
    /// drug types reported first past three drug entries, after the incident's own choice. Null: the state's default.
    /// </summary>
    public IReadOnlyList<string>? DrugPriority { get; init; }

    /// <summary><see cref="DrugPriority"/>, or the state's default (<see cref="StateProfile.DefaultNibrsDrugPriority"/>).</summary>
    public IReadOnlyList<string> DrugPriorityList => DrugPriority ?? State.DefaultNibrsDrugPriority;

    /// <summary>The earliest DE 3 the FBI accepts (error 172): it began accepting NIBRS data on 1 January 1991.</summary>
    public static readonly DateOnly EarliestIncidentDate = new(1991, 1, 1);

    /// <summary>
    /// A context for tests and tools: Texas, a valid Texas ORI, cargo theft reported, and the given
    /// dates. Tests that exercise the administrative rules pass their own values.
    /// </summary>
    public static NibrsCheckContext ForTests(DateOnly? incidentDate = null, DateOnly? today = null, StateProfile? state = null, string? ori = "TX0000000",
        bool reportsCargoTheft = true, IReadOnlyList<NibrsArrestee>? arrestees = null, IReadOnlyList<string>? notYetReported = null,
        int? incidentHour = null, bool isReportDate = false, IReadOnlyList<NibrsPropertyEntry>? property = null,
        IReadOnlyList<string>? drugPriority = null, IReadOnlyList<NibrsLocalPropertyEntry>? localProperty = null) =>
        new(state ?? StateProfile.Texas, ori, reportsCargoTheft, incidentDate, today ?? new DateOnly(2026, 11, 26), arrestees, notYetReported)
        {
            IncidentHour = incidentHour,
            IsReportDate = isReportDate,
            Property = property,
            LocalProperty = localProperty,
            DrugPriority = drugPriority,
        };
}
