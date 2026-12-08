namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// Which conditional NIBRS fields apply to an offense, for entry screens that show a field only
/// when the offense needs it (nibrs-ucr-reporting skill, working method 3). Reads the same tables
/// as <see cref="NibrsIncidentCheck"/>, so the screen and the check cannot disagree.
/// </summary>
public static class NibrsOffenseFields
{
    /// <summary>The Group A offenses a local agency reports on an incident, by code.</summary>
    public static IReadOnlyList<NibrsOffense> IncidentOffenses { get; } =
        NibrsOffenses.All.Where(o => o.Group == NibrsOffenseGroup.GroupA && !o.FederalOnly).ToList();

    /// <summary>DE 2A Cargo Theft applies to an incident reporting any of the codes (edits 119, 122).</summary>
    public static bool UsesCargoTheft(IEnumerable<string> codes) => codes.Any(NibrsCodes.CargoTheftOffenses.Contains);

    /// <summary>DE 7 must be C = Completed (edit 256).</summary>
    public static bool MustBeCompleted(string code) => NibrsIncidentCheck.MustBeCompleted.Contains(code);

    /// <summary>DE 9 may be 58 = Cyberspace (edit 205).</summary>
    public static bool AllowsCyberspace(string code) => NibrsIncidentCheck.CyberspaceAllowed.Contains(code);

    /// <summary>DE 10 Number of Premises Entered applies (edits 252, 257).</summary>
    public static bool UsesPremisesEntered(string code, string? locationType) =>
        locationType is not null && PremisesEnteredLocationTypes(code).Contains(locationType);

    /// <summary>The DE 9 locations at which the offense takes DE 10 (edits 252, 257): a burglary of a hotel or rental storage; none for any other offense.</summary>
    public static IReadOnlySet<string> PremisesEnteredLocationTypes(string code) =>
        NibrsIncidentCheck.PremisesEnteredOffenses.Contains(code) ? NibrsIncidentCheck.PremisesEnteredLocations : NoCodes;

    /// <summary>DE 11 Method of Entry applies (edits 253, 254).</summary>
    public static bool UsesMethodOfEntry(string code) => NibrsIncidentCheck.MethodOfEntryOffenses.Contains(code);

    /// <summary>DE 32 applies to a victim with these DE 31 circumstances: one of a justifiable homicide's (edits 455, 457).</summary>
    public static bool UsesJustifiableHomicideCircumstance(IEnumerable<string> circumstances) =>
        circumstances.Any(NibrsCodes.JustifiableHomicideCircumstances.Contains);

    private static readonly IReadOnlySet<string> NoCodes = new HashSet<string>();

    /// <summary>The DE 13 values the offense can't take (edits 267, 269): 99 = None for a homicide, a firearm for 13B Simple Assault.</summary>
    public static IReadOnlySet<string> WeaponsNotAllowed(string code) =>
        NibrsIncidentCheck.Homicides.Contains(code) ? NibrsIncidentCheck.HomicideWeaponsNotAllowed
        : code == NibrsIncidentCheck.SimpleAssault ? NibrsCodes.FirearmWeapons
        : NoCodes;

    /// <summary>The only DE 8A values the offense takes (edit 270: 88 = None for a justifiable homicide); empty when any value may be entered.</summary>
    public static IReadOnlySet<string> OnlyBiasMotivations(string code) =>
        code == NibrsIncidentCheck.JustifiableHomicide ? NibrsIncidentCheck.JustifiableHomicideBias : NoCodes;

    /// <summary>DE 13 Type Weapon/Force Involved applies and is required (edits 221, 222).</summary>
    public static bool UsesWeapons(string code) => NibrsIncidentCheck.WeaponOffenses.Contains(code);

    /// <summary>DE 12 is required for the offense (edit 220).</summary>
    public static bool RequiresCriminalActivity(string code) => NibrsIncidentCheck.CriminalActivityRequired.Contains(code);

    /// <summary>The DE 12 codes allowed for the offense (edit 219); empty when DE 12 does not apply.</summary>
    public static IReadOnlyList<NibrsCode> CriminalActivities(string code) =>
        NibrsIncidentCheck.CriminalActivityAllowed.TryGetValue(code, out var allowed)
            ? NibrsCodes.CriminalActivity.Codes.Where(c => allowed.Contains(c.Code)).ToList()
            : [];

    /// <summary>
    /// The offense needs property (errors 074, 076, 077): a Property Segment of a loss type it allows, from the report's
    /// property, or its answer of None or Unknown (roadmap 1.10N, D8).
    /// </summary>
    public static bool UsesProperty(string code) => NibrsIncidentCheck.PropertyOffenses.Contains(code);

    /// <summary>
    /// The property answers (DE 14 1 = None, 8 = Unknown) error 081 allows for the offense with this DE 7: both when it
    /// is attempted or DE 7 is not answered yet; when completed (U = Unfounded counts as completed, 1.10N D21), only those
    /// 081 lists for it. Empty for an offense that does not use property.
    /// </summary>
    public static IReadOnlyList<NibrsCode> PropertyLossAnswers(string code, string? attemptedCompleted)
    {
        if (!UsesProperty(code))
            return [];

        var completed = NibrsIncidentCheck.CountsAsCompleted(attemptedCompleted);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        if (!completed || NibrsIncidentCheck.CompletedNoneOffenses.Contains(code))
            allowed.Add(NibrsCodes.LossNone);
        if (!completed || NibrsIncidentCheck.CompletedUnknownOffenses.Contains(code))
            allowed.Add(NibrsCodes.LossUnknown);
        return NibrsCodes.PropertyLossType.Codes.Where(c => allowed.Contains(c.Code)).ToList();
    }

    /// <summary>DE 33 Type Injury applies to a victim connected to any of the codes (edit 419).</summary>
    public static bool UsesInjury(IEnumerable<string> codes) => codes.Any(NibrsIncidentCheck.InjuryOffenses.Contains);

    /// <summary>The DE 31 circumstances allowed for a victim connected to the codes; empty when DE 31 does not apply.</summary>
    public static IReadOnlyList<NibrsCode> Circumstances(IEnumerable<string> codes)
    {
        var allowed = codes.Where(NibrsIncidentCheck.CircumstancesByOffense.ContainsKey)
            .SelectMany(c => NibrsIncidentCheck.CircumstancesByOffense[c])
            .ToHashSet();
        return NibrsCodes.Circumstances.Codes.Where(c => allowed.Contains(c.Code)).ToList();
    }

    /// <summary>DE 25 L = Law Enforcement Officer is allowed for a victim connected to the codes (edit 482).</summary>
    public static bool AllowsOfficerVictim(IEnumerable<string> codes) => codes.Any(NibrsIncidentCheck.OfficerOffenses.Contains);

    /// <summary>DE 34 and DE 35 relationships are required for a person victim connected to the codes.</summary>
    public static bool RequiresRelationships(IEnumerable<string> codes) =>
        codes.Select(NibrsOffenses.Find).OfType<NibrsOffense>().Any(NibrsIncidentCheck.RequiresRelationships);
}
