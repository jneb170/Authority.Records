namespace Modules.Records.Domain.Common;

/// <summary>
/// What a citation must contain before it can be issued (issue #124). A citation is a charging
/// instrument handed to the defendant, so once it is issued someone else relies on it: the court
/// files it as the complaint and the defendant is told when and where to appear.
/// <para>
/// Two kinds of element:
/// <list type="bullet">
/// <item><b>Always required</b>, because Texas law names them or because the printed form is not a
/// valid complaint without them: the defendant's name and address, the offense charged, its date,
/// time and place, the officer, and the court with the time and place to appear (CCP art. 14.06(b)
/// and (c), Transportation Code sec. 543.003, verified 2026-11-22; the officer, as the complainant
/// whose sworn statement the citation carries, is treated as required too). No setting removes
/// these.</item>
/// <item><b>Agency-chosen</b>, listed in <see cref="ConfigurationKeys.CitationIssueRequiredFields"/>,
/// with <see cref="RecommendedOptional"/> as the default when the setting is unset. An agency can
/// require more, never less than the law.</item>
/// </list>
/// The appearance must also be after the issue time, and at least
/// <see cref="ConfigurationKeys.CitationMinimumDaysToAppearance"/> days after it, never fewer than
/// the state's floor (<see cref="StateProfile.MinimumCitationDaysToAppearance"/>: in Texas,
/// Transportation Code sec. 543.006(a) sets 10 for a traffic notice to appear; the record cannot
/// reliably tell a traffic citation from another, so the floor applies to all). Where the state's law makes an
/// exception for a defendant who demanded an earlier hearing (Texas does:
/// <see cref="StateProfile.CitationMinimumWaivedOnEarlierHearingDemand"/>), neither minimum applies once the demand is
/// recorded (<see cref="CitationIssueFacts.DefendantDemandedEarlierHearing"/>): the appearance then only has to be
/// after the issue time. Elsewhere the agency's minimum still holds.
/// </para>
/// This is engineering, not legal advice: the agency's legal advisor and the court decide what
/// its citations must carry.
/// </summary>
public static class CitationIssueRequirements
{
    // ---- Always required ----
    public const string DefendantName       = "DefendantName";
    public const string DefendantAddress    = "DefendantAddress";
    public const string Offense             = "Offense";
    public const string OffenseDateTime     = "OffenseDateTime";
    public const string OffenseLocation     = "OffenseLocation";
    public const string Officer             = "Officer";
    public const string Court               = "Court";
    public const string CourtAddress        = "CourtAddress";
    public const string AppearanceDateTime  = "AppearanceDateTime";

    // ---- Agency-chosen ----
    public const string ViolationStatute    = "ViolationStatute";
    public const string OfficerIdentifier   = "OfficerIdentifier";
    public const string OfficerUnit         = "OfficerUnit";
    public const string DefendantDateOfBirth = "DefendantDateOfBirth";
    /// <summary>The defendant's race and ethnicity give one of the state list's categories
    /// (<see cref="CitationRaceOrEthnicity.GivesCategory"/>) where the state has a combined list, and state a race or an
    /// ethnicity (<see cref="CitationRaceOrEthnicity.IsStated"/>) elsewhere; not recommended, so citations issue without it
    /// until an agency adds it.</summary>
    public const string DefendantRaceOrEthnicity = "DefendantRaceOrEthnicity";
    public const string DriversLicense      = "DriversLicense";
    public const string VehiclePlate        = "VehiclePlate";
    public const string DefendantSignature  = "DefendantSignature";
    /// <summary>Whether the citation came from a motor vehicle stop is answered, and the stop's data is recorded when it did
    /// (roadmap 1.17, A4). Asked only where the agency records stop data (<see cref="CitationIssuePolicy.RecordsStopData"/>); not
    /// recommended, so by default a citation is issued first and the stop recorded after.</summary>
    public const string StopData            = "StopData";

    /// <summary>Not an element: a problem with the appearance date (before the issue time, or too soon).</summary>
    public const string AppearanceTooSoon   = "AppearanceTooSoon";

    /// <summary>Not an element: a warning on an issued citation whose appearance is sooner than the state's floor.</summary>
    public const string AppearanceUnderStateFloor = "AppearanceUnderStateFloor";

    /// <summary>Token for <see cref="ConfigurationKeys.CitationIssueRequiredFields"/> meaning "nothing beyond the legal minimum".</summary>
    public const string None = "None";

    /// <summary>Elements every citation needs, whatever the agency sets.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> Legal =
    [
        (DefendantName,      "Defendant's name"),
        (DefendantAddress,   "Defendant's address"),
        (Offense,            "Offense charged"),
        (OffenseDateTime,    "Date and time of the offense"),
        (OffenseLocation,    "Location of the offense"),
        (Officer,            "Officer's name"),
        (Court,              "Court"),
        (CourtAddress,       "Court address (place to appear)"),
        (AppearanceDateTime, "Court appearance date and time"),
    ];

    /// <summary>Elements an agency may also require. Codes are what the setting stores.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> Optional =
    [
        (ViolationStatute,     "Statute or ordinance, and section"),
        (OfficerIdentifier,    "Officer's badge or ID number"),
        (OfficerUnit,          "Officer's unit number"),
        (DefendantDateOfBirth, "Defendant's date of birth"),
        (DefendantRaceOrEthnicity, "Defendant's race or ethnicity"),
        (DriversLicense,       "Defendant's driver licence number and state"),
        (VehiclePlate,         "Vehicle licence plate"),
        (DefendantSignature,   "Defendant's signature (or \"refused\")"),
        (StopData,             "Whether it came from a motor vehicle stop, and the stop's data"),
    ];

    /// <summary>The recommended default when <see cref="ConfigurationKeys.CitationIssueRequiredFields"/> is unset.</summary>
    public static readonly IReadOnlyList<string> RecommendedOptional = [ViolationStatute, OfficerIdentifier];

    public static string Label(string code)
        => Legal.Concat(Optional).FirstOrDefault(x => x.Code == code).Label ?? code;

    /// <summary>
    /// Parses a <see cref="ConfigurationKeys.CitationIssueRequiredFields"/> value: element codes from
    /// <see cref="Optional"/> separated by commas or semicolons, or <see cref="None"/>. Legal codes are
    /// accepted and ignored (they are always required). Blank or unset gives the recommended default.
    /// </summary>
    public static bool TryParseOptional(string? value, out IReadOnlySet<string> codes, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            codes = new HashSet<string>(RecommendedOptional, StringComparer.Ordinal);
            return true;
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        var tokens = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (string.Equals(token, None, StringComparison.OrdinalIgnoreCase))
                continue;

            var optional = Optional.FirstOrDefault(x => string.Equals(x.Code, token, StringComparison.OrdinalIgnoreCase)).Code;
            if (optional is not null)
            {
                result.Add(optional);
                continue;
            }

            if (Legal.Any(x => string.Equals(x.Code, token, StringComparison.OrdinalIgnoreCase)))
                continue;

            codes = new HashSet<string>(RecommendedOptional, StringComparer.Ordinal);
            error = $"'{token}' is not a citation element. Use any of: {string.Join(", ", Optional.Select(x => x.Code))}, or {None}.";
            return false;
        }

        codes = result;
        return true;
    }

    /// <summary>
    /// The problems that keep a citation from being issued, in form order; empty when it can be issued.
    /// </summary>
    /// <param name="issueTimeUnknown">Only the date of the offense was entered (the citation's <c>IssuedAtTimeUnknown</c>):
    /// the date and time of the offense is a legal element, so a date alone does not meet it.</param>
    public static IReadOnlyList<CitationIssueProblem> Evaluate(
        Guid? courtId,
        DateTime issueDate,
        CitationIssueFacts facts,
        CitationIssuePolicy policy,
        bool issueTimeUnknown = false)
    {
        var problems = new List<CitationIssueProblem>();
        void Missing(string code) => problems.Add(new CitationIssueProblem(code, Label(code)));
        bool Requires(string code) => policy.AdditionalRequired.Contains(code);

        if (!facts.HasDefendantName) Missing(DefendantName);
        if (!facts.HasDefendantAddress) Missing(DefendantAddress);
        if (Requires(DefendantDateOfBirth) && !facts.HasDefendantDateOfBirth && !facts.DefendantIsBusiness) Missing(DefendantDateOfBirth);
        var raceOrEthnicity = policy.RaceOrEthnicityFromStateList ? facts.HasDefendantRaceOrEthnicity : facts.HasDefendantRaceOrEthnicityStated;
        if (Requires(DefendantRaceOrEthnicity) && !raceOrEthnicity && !facts.DefendantIsBusiness) Missing(DefendantRaceOrEthnicity);
        if (Requires(DriversLicense) && !facts.HasDriversLicense && !facts.DefendantIsBusiness) Missing(DriversLicense);
        if (Requires(VehiclePlate) && !facts.HasVehiclePlate) Missing(VehiclePlate);

        if (!facts.HasOffense) Missing(Offense);
        if (Requires(ViolationStatute) && !facts.HasViolationStatute) Missing(ViolationStatute);
        if (issueDate == default || issueTimeUnknown) Missing(OffenseDateTime);
        if (!facts.HasOffenseLocation) Missing(OffenseLocation);

        if (!facts.HasOfficerName) Missing(Officer);
        if (Requires(OfficerIdentifier) && !facts.HasOfficerIdentifier) Missing(OfficerIdentifier);
        if (Requires(OfficerUnit) && !facts.HasOfficerUnit) Missing(OfficerUnit);

        if (courtId is null || courtId == Guid.Empty) Missing(Court);
        if (!facts.HasCourtAddress) Missing(CourtAddress);

        if (facts.CourtAppearanceDateTime is not { } appearance)
        {
            Missing(AppearanceDateTime);
        }
        else if (issueDate != default)
        {
            if (appearance <= issueDate)
            {
                problems.Add(new CitationIssueProblem(AppearanceTooSoon, "Court appearance must be after the citation is issued"));
            }
            else if (!(facts.DefendantDemandedEarlierHearing && policy.EarlierHearingDemandWaivesMinimum)
                     && IsAppearanceUnderMinimum(issueDate, appearance, policy.MinimumDaysToAppearance))
            {
                problems.Add(new CitationIssueProblem(AppearanceTooSoon,
                    $"Court appearance must be at least {policy.MinimumDaysToAppearance} days after the issue date"
                    + (policy.EarlierHearingDemandWaivesMinimum ? ", unless the defendant demanded an earlier hearing (record it on the citation)" : "")));
            }
        }

        if (Requires(DefendantSignature) && !facts.HasDefendantSignature) Missing(DefendantSignature);
        if (Requires(StopData) && policy.RecordsStopData && !facts.HasStopData) Missing(StopData);

        return problems;
    }

    /// <summary>
    /// True when the appearance falls on a calendar day fewer than <paramref name="minimumDays"/> days
    /// after the issue date. The rule <see cref="Evaluate"/> applies to the agency's minimum and
    /// <see cref="IssuedWarnings"/> to the state's floor.
    /// </summary>
    public static bool IsAppearanceUnderMinimum(DateTime issueDate, DateTime appearance, int minimumDays)
        => minimumDays > 0 && appearance.Date < issueDate.Date.AddDays(minimumDays);

    /// <summary>
    /// What is worth flagging on a citation that has already been issued without making it invalid:
    /// today, an appearance set sooner than the state's floor
    /// (<see cref="StateProfile.MinimumCitationDaysToAppearance"/>). Issuing refuses such a citation unless
    /// the defendant demanded an earlier hearing, but one issued before the floor was enforced may carry it.
    /// It is a warning, not a problem: the citation the defendant holds stays as issued. Recording that the
    /// defendant demanded an earlier hearing (<paramref name="defendantDemandedEarlierHearing"/>) clears it where
    /// the state's law makes that exception (<see cref="StateProfile.CitationMinimumWaivedOnEarlierHearingDemand"/>);
    /// elsewhere the warning neither clears nor suggests recording it.
    /// An appearance at or before the issue time is a problem (<see cref="Evaluate"/>), so it is not repeated
    /// here.
    /// </summary>
    public static IReadOnlyList<CitationIssueProblem> IssuedWarnings(
        DateTime issueDate, DateTime? appearance, StateProfile state, bool defendantDemandedEarlierHearing)
    {
        var floor = state.MinimumCitationDaysToAppearance;
        var demandWaives = state.CitationMinimumWaivedOnEarlierHearingDemand;
        if ((defendantDemandedEarlierHearing && demandWaives)
            || issueDate == default || appearance is not { } at || at <= issueDate || !IsAppearanceUnderMinimum(issueDate, at, floor))
            return [];

        var days = (at.Date - issueDate.Date).Days;
        var authority = state.MinimumCitationDaysToAppearanceAuthority is { } law ? $" ({law})" : string.Empty;
        return
        [
            new CitationIssueProblem(AppearanceUnderStateFloor,
                $"The court appearance is {days} day{(days == 1 ? "" : "s")} after the issue date, sooner than the {floor} days " +
                $"{state.Name} law requires{authority}" +
                (demandWaives ? " unless the defendant demanded an earlier hearing. If the defendant did, record it on the citation." : ".")),
        ];
    }
}

/// <summary>
/// What a citation holds, reduced to what <see cref="CitationIssueRequirements"/> checks. Most of it
/// lives in rows beside the <c>Citation</c> aggregate (the defendant snapshot, offense details, officer
/// profile, vehicle), so the caller that loads those rows builds this.
/// <see cref="DefendantDemandedEarlierHearing"/> is not an element: when set, the appearance is not held to the
/// minimum days (see <see cref="Entities.CitationOffenseDetails.DefendantDemandedEarlierHearing"/>).
/// </summary>
public sealed record CitationIssueFacts(
    bool HasDefendantName,
    bool HasDefendantAddress,
    bool HasOffense,
    bool HasOffenseLocation,
    bool HasOfficerName,
    bool HasCourtAddress,
    DateTime? CourtAppearanceDateTime,
    bool HasViolationStatute = false,
    bool HasOfficerIdentifier = false,
    bool HasOfficerUnit = false,
    bool HasDefendantDateOfBirth = false,
    bool HasDriversLicense = false,
    bool HasVehiclePlate = false,
    bool HasDefendantSignature = false,
    bool DefendantIsBusiness = false,
    bool DefendantDemandedEarlierHearing = false,
    bool HasDefendantRaceOrEthnicity = false,
    bool HasDefendantRaceOrEthnicityStated = false,
    bool HasStopData = false);

/// <summary>The agency's choices for <see cref="CitationIssueRequirements"/>.</summary>
/// <param name="EarlierHearingDemandWaivesMinimum">
/// Whether a recorded demand for an earlier hearing lifts <paramref name="MinimumDaysToAppearance"/>: the state
/// profile's <see cref="StateProfile.CitationMinimumWaivedOnEarlierHearingDemand"/>.
/// </param>
/// <param name="RaceOrEthnicityFromStateList">
/// Whether <see cref="CitationIssueRequirements.DefendantRaceOrEthnicity"/> needs one of the categories of the state's
/// combined list (<see cref="StateProfile.HasCitationRaceOrEthnicityList"/>, which the form prints), rather than any
/// stated race or ethnicity.
/// </param>
/// <param name="RecordsStopData">
/// Whether the agency records stop data: its state asks for it (<see cref="StateProfile.RequiresMotorVehicleStopData"/>) and it
/// keeps its field contacts here. Where it does not, <see cref="CitationIssueRequirements.StopData"/> asks nothing.
/// </param>
public sealed record CitationIssuePolicy(
    IReadOnlySet<string> AdditionalRequired, int MinimumDaysToAppearance, bool EarlierHearingDemandWaivesMinimum = false,
    bool RaceOrEthnicityFromStateList = false, bool RecordsStopData = false)
{
    /// <summary>The recommended defaults, used when the agency has set nothing.</summary>
    public static CitationIssuePolicy Default { get; } = new(
        new HashSet<string>(CitationIssueRequirements.RecommendedOptional, StringComparer.Ordinal),
        ConfigurationKeys.DefaultCitationMinimumDaysToAppearance);

    /// <summary>
    /// Only what no setting can remove: the <see cref="CitationIssueRequirements.Legal"/> elements and an
    /// appearance after the issue time, with no agency-chosen elements and no minimum days. Used to
    /// re-check a citation that has already been issued: the agency's settings when it was issued are
    /// not recorded, so its current settings (which may have been tightened since) cannot be held
    /// against a citation the defendant already holds. The days check is left out too because whether
    /// the 10-day traffic floor applied cannot be told reliably from the record.
    /// </summary>
    public static CitationIssuePolicy LegalMinimum { get; } = new(new HashSet<string>(StringComparer.Ordinal), 0);
}

/// <summary>One thing missing or wrong on a citation that is not ready to issue.</summary>
public sealed record CitationIssueProblem(string Code, string Message);
