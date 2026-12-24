namespace Modules.Records.Domain.Common;

/// <summary>
/// One reason a release copy withholds an item (roadmap 1.19, D16).
/// </summary>
/// <param name="Code">Stored with the decision, e.g. <c>TX-552.130</c>.</param>
/// <param name="Label">What the clerk sees, e.g. "Motor vehicle record information".</param>
/// <param name="PrintedCitation">What the copy prints, e.g. "Gov't Code 552.130".</param>
/// <param name="NeedsRuling">Withholding under it needs a ruling (Texas: an Attorney General decision, 552.301) unless a previous determination applies.</param>
/// <param name="NeedsNote">The clerk must say more (the law relied on, for a generic code).</param>
/// <param name="IsSystem">Applied by the system to a protected item; never chosen by hand.</param>
public sealed record ReleaseReason(string Code, string Label, string PrintedCitation, bool NeedsRuling, bool NeedsNote, bool IsSystem = false);

/// <summary>
/// The reason codes a release copy can cite, per state (D16). Texas statements read on tcss.legis.texas.gov on
/// 2026-11-27: 552.101, 552.108, 552.1175, 552.130, 552.136, 552.137, 552.138, 552.147; 552.142 with 3.3's, on 2026-11-29. An
/// agency outside Texas sees only the neutral codes. Each decision stores the code, label and citation as they were, so roadmap 3.4's exemption
/// library can add codes without a migration.
/// </summary>
public static class ReleaseReasons
{
    // ---- Every state ----

    /// <summary>A protected person's information (D12, D14): applied by the system, printed as confidential by law.</summary>
    public const string Protected = "PROTECTED";

    /// <summary>A licence, ID, plate, social security, card or e-mail detail (D15): applied by the system.</summary>
    public const string Identifier = "IDENTIFIER";

    /// <summary>What a record under an order of nondisclosure says of its person (roadmap 1.20; 3.3 D15, D26): applied by the system.</summary>
    public const string Nondisclosure = "NONDISCLOSURE";

    public const string Privacy = "Privacy";
    public const string Other = "Other";

    // ---- Texas ----

    public const string TexasProtected = "TX-PROTECTED";
    public const string TexasConfidentialByLaw = "TX-552.101";
    public const string TexasLawEnforcementInterference = "TX-552.108(a)(1)";
    public const string TexasNoConviction = "TX-552.108(a)(2)";
    public const string TexasInternalRecordInterference = "TX-552.108(b)(1)";
    public const string TexasInternalRecordNoConviction = "TX-552.108(b)(2)";
    public const string TexasPeaceOfficer = "TX-552.1175";
    public const string TexasMotorVehicle = "TX-552.130";
    public const string TexasCard = "TX-552.136";
    public const string TexasEmail = "TX-552.137";
    public const string TexasShelter = "TX-552.138";
    public const string TexasNondisclosure = "TX-552.142";
    public const string TexasSocialSecurity = "TX-552.147";

    private static readonly IReadOnlyList<ReleaseReason> Neutral =
    [
        new(Protected, "Protected person (a child, or a victim under a pseudonym)", "Confidential by law", NeedsRuling: false, NeedsNote: false, IsSystem: true),
        new(Identifier, "Identifying number or address (licence, ID, plate, VIN, social security, card, e-mail)", "Confidential identifier", NeedsRuling: false, NeedsNote: false, IsSystem: true),
        new(Nondisclosure, "Under a court order restricting disclosure to the public", "Restricted by court order", NeedsRuling: false, NeedsNote: false, IsSystem: true),
        new(Privacy, "Personal privacy", "Personal privacy", NeedsRuling: true, NeedsNote: false),
        new(Other, "Other (state the law relied on)", "Withheld under law", NeedsRuling: true, NeedsNote: true),
    ];

    private static readonly IReadOnlyList<ReleaseReason> Texas =
    [
        new(TexasProtected, "Protected person: a child (Family Code 58.008, CCP art. 58.105 and its parallels) or a victim under a pseudonym (CCP ch. 58), through Gov't Code 552.101",
            "Gov't Code 552.101", NeedsRuling: false, NeedsNote: false, IsSystem: true),
        // 552.142 has no clause that lets an agency withhold without asking, so it counts as needing a decision until the clerk
        // records a previous determination (3.3 D26). Its own citation is printed only where the agency chose so
        // (NondisclosureReleaseCitation); otherwise the copy lists it with everything confidential by law.
        new(TexasNondisclosure, "Under an order of nondisclosure (Gov't Code 411.0765; 552.142)", "Gov't Code 552.142", NeedsRuling: true, NeedsNote: false, IsSystem: true),
        new(TexasMotorVehicle, "Driver licence, title, registration or ID document information (552.130)", "Gov't Code 552.130", NeedsRuling: false, NeedsNote: false),
        new(TexasCard, "Credit, debit, charge card or access device number (552.136)", "Gov't Code 552.136", NeedsRuling: false, NeedsNote: false),
        // 552.137 has no "without the necessity of requesting a decision" clause, unlike 552.130(c), 552.136(c), 552.138(c)
        // and 552.147(b): withholding under it needs a ruling or a previous determination the clerk records (D8).
        new(TexasEmail, "E-mail address of a member of the public (552.137)", "Gov't Code 552.137", NeedsRuling: true, NeedsNote: false),
        new(TexasShelter, "Location of a family violence or trafficking shelter (552.138(b-1))", "Gov't Code 552.138", NeedsRuling: false, NeedsNote: false),
        new(TexasSocialSecurity, "Social security number of a living person (552.147)", "Gov't Code 552.147", NeedsRuling: false, NeedsNote: false),
        new(TexasLawEnforcementInterference, "Release would interfere with detection, investigation or prosecution (552.108(a)(1))", "Gov't Code 552.108(a)(1)", NeedsRuling: true, NeedsNote: false),
        new(TexasNoConviction, "Investigation did not result in conviction or deferred adjudication (552.108(a)(2))", "Gov't Code 552.108(a)(2)", NeedsRuling: true, NeedsNote: false),
        new(TexasInternalRecordInterference, "Internal record whose release would interfere with law enforcement (552.108(b)(1))", "Gov't Code 552.108(b)(1)", NeedsRuling: true, NeedsNote: false),
        new(TexasInternalRecordNoConviction, "Internal record of an investigation that did not result in conviction or deferred adjudication (552.108(b)(2))", "Gov't Code 552.108(b)(2)", NeedsRuling: true, NeedsNote: false),
        // 552.1175(f): redacted "without the necessity of requesting a decision"; (h) requires the Attorney General's form.
        new(TexasPeaceOfficer, "Peace officer's personal information (552.1175)", "Gov't Code 552.1175", NeedsRuling: false, NeedsNote: false),
        new(TexasConfidentialByLaw, "Confidential by law (552.101; name the law in the note)", "Gov't Code 552.101", NeedsRuling: true, NeedsNote: true),
        new(Privacy, "Common-law privacy (552.101)", "Gov't Code 552.101", NeedsRuling: true, NeedsNote: false),
        new(Other, "Other exception (name it in the note)", "Gov't Code ch. 552", NeedsRuling: true, NeedsNote: true),
    ];

    /// <summary>The codes an agency under <paramref name="state"/> may cite, system codes included.</summary>
    public static IReadOnlyList<ReleaseReason> For(StateProfile state) => state.HasPublicInformationAct ? Texas : Neutral;

    /// <summary>The reason with <paramref name="code"/> for the state, or null.</summary>
    public static ReleaseReason? Find(StateProfile state, string? code) =>
        code is null ? null : For(state).FirstOrDefault(r => r.Code == code);

    /// <summary>The system reason a protected person's items are withheld under.</summary>
    public static ReleaseReason ProtectedFor(StateProfile state) => Find(state, state.HasPublicInformationAct ? TexasProtected : Protected)!;

    /// <summary>The system reason the items of a person under an order of nondisclosure are withheld under (3.3 D26).</summary>
    public static ReleaseReason NondisclosureFor(StateProfile state) => Find(state, state.HasPublicInformationAct ? TexasNondisclosure : Nondisclosure)!;

    /// <summary>The system reason with <paramref name="code"/> for the state; without one, a protected person's.</summary>
    public static ReleaseReason SystemFor(StateProfile state, string? code) =>
        Find(state, code) is { IsSystem: true } reason ? reason : ProtectedFor(state);

    /// <summary>The reason an automatic identifier span is withheld under (D15): the Texas section for each kind.</summary>
    public static ReleaseReason IdentifierFor(StateProfile state, ReleaseSpanKind kind) =>
        !state.HasPublicInformationAct ? Find(state, Identifier)!
        : kind switch
        {
            ReleaseSpanKind.SocialSecurity => Find(state, TexasSocialSecurity)!,
            ReleaseSpanKind.Email => Find(state, TexasEmail)!,
            ReleaseSpanKind.Card => Find(state, TexasCard)!,
            ReleaseSpanKind.LicenceOrId or ReleaseSpanKind.VehicleNumber => Find(state, TexasMotorVehicle)!,
            _ => ProtectedFor(state),
        };
}

/// <summary>What an automatic span found (D15).</summary>
public enum ReleaseSpanKind
{
    /// <summary>A protected person's name, alias, address or phone.</summary>
    ProtectedPerson,

    /// <summary>A pseudonym victim's name, replaced by the pseudonym.</summary>
    Pseudonym,

    SocialSecurity,
    Email,
    Card,

    /// <summary>A driver's licence, a state ID or another number of a person's identification.</summary>
    LicenceOrId,

    /// <summary>The plate or VIN of a vehicle.</summary>
    VehicleNumber,
}
