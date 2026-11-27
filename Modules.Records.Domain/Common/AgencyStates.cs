using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Domain.Common;

/// <summary>US states, DC and the inhabited territories, by USPS code.</summary>
public static class UsStates
{
    public const string Texas = "TX";

    /// <summary>Value = USPS abbreviation, Label = full name.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("AL", "Alabama"), ("AK", "Alaska"), ("AZ", "Arizona"), ("AR", "Arkansas"),
        ("CA", "California"), ("CO", "Colorado"), ("CT", "Connecticut"), ("DE", "Delaware"),
        ("FL", "Florida"), ("GA", "Georgia"), ("HI", "Hawaii"), ("ID", "Idaho"),
        ("IL", "Illinois"), ("IN", "Indiana"), ("IA", "Iowa"), ("KS", "Kansas"),
        ("KY", "Kentucky"), ("LA", "Louisiana"), ("ME", "Maine"), ("MD", "Maryland"),
        ("MA", "Massachusetts"), ("MI", "Michigan"), ("MN", "Minnesota"), ("MS", "Mississippi"),
        ("MO", "Missouri"), ("MT", "Montana"), ("NE", "Nebraska"), ("NV", "Nevada"),
        ("NH", "New Hampshire"), ("NJ", "New Jersey"), ("NM", "New Mexico"), ("NY", "New York"),
        ("NC", "North Carolina"), ("ND", "North Dakota"), ("OH", "Ohio"), ("OK", "Oklahoma"),
        ("OR", "Oregon"), ("PA", "Pennsylvania"), ("RI", "Rhode Island"), ("SC", "South Carolina"),
        ("SD", "South Dakota"), ("TN", "Tennessee"), (Texas, "Texas"), ("UT", "Utah"),
        ("VT", "Vermont"), ("VA", "Virginia"), ("WA", "Washington"), ("WV", "West Virginia"),
        ("WI", "Wisconsin"), ("WY", "Wyoming"),
        // DC and territories
        ("DC", "District of Columbia"), ("PR", "Puerto Rico"), ("GU", "Guam"),
        ("VI", "U.S. Virgin Islands"), ("AS", "American Samoa"), ("MP", "Northern Mariana Islands"),
    ];

    /// <summary>The upper-cased USPS code when <paramref name="value"/> names a known state, otherwise null.</summary>
    public static string? Normalize(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        return code is not null && All.Any(s => s.Code == code) ? code : null;
    }

    public static string NameOf(string code) => All.FirstOrDefault(s => s.Code == code).Name ?? code;
}

/// <summary>
/// What the system knows about the law of the state an agency works under
/// (<see cref="ConfigurationKeys.AgencyState"/>). Features built for one state's forms, code lists or
/// statutes are switched on here rather than everywhere they are used, so an agency in another state
/// never sees a Texas form or a Texas statute cited on its behalf. Values that differ between states and
/// that an agency may need to correct when its law changes are only defaults; the agency's own setting
/// wins (see <see cref="ConfigurationKeys.AdultCriminalAge"/> and
/// <see cref="ConfigurationKeys.CaseFilingDisclosureLaw"/>).
/// </summary>
public sealed record StateProfile(string Code)
{
    /// <summary>Used when no age is known for the state: the most common age of adult criminal responsibility.</summary>
    public const int CommonAdultCriminalAge = 18;

    public static StateProfile Texas { get; } = new(UsStates.Texas);

    /// <summary>
    /// Used when the agency's state could not be read (a failed lookup, or a super user with no agency):
    /// no state's forms, code lists or statutes, so a failure never shows one state's to another.
    /// </summary>
    public static StateProfile Unknown { get; } = new(string.Empty);

    public string Name => Code.Length == 0 ? "Unknown" : UsStates.NameOf(Code);

    public bool IsTexas => Code == UsStates.Texas;

    /// <summary>
    /// The Texas Uniform Traffic Citation print (TX17-4R) and the fields only that form has
    /// (<see cref="Entities.CitationTexasDetails"/>: docket and page number).
    /// </summary>
    public bool HasTexasCitationForm => IsTexas;

    /// <summary>
    /// The Texas DPS offense code list (Appendix K), its eight-digit offense codes and the Texas UCR
    /// Offense Code Table that maps them to NIBRS.
    /// </summary>
    public bool HasDpsOffenseCodeList => IsTexas;

    /// <summary>
    /// The Texas DPS NIBRS addendum (roadmap 1.2): the Texas rules on NIBRS segments 1 to 7, the
    /// family violence indicator (Segment 8) and the sexual assault lines (Segment 9). Commands refuse
    /// them for other states, and the check and the report leave them out.
    /// </summary>
    public bool HasTexasNibrsAddendum => IsTexas;

    /// <summary>
    /// Offense levels in the Texas vocabulary: the DPS level and degree codes (FX, F1, F2, F3, FS, MA,
    /// MB, MC), Class A, B and C misdemeanors and the state jail felony (Penal Code chapter 12). Other
    /// states' charges record only felony or misdemeanor until the level model is state-neutral.
    /// </summary>
    public bool HasTexasOffenseLevels => IsTexas;

    /// <summary>The offense levels a charge under this state's law may carry, in catalog order.</summary>
    public IReadOnlyList<OffenseLevel> OffenseLevels =>
        HasTexasOffenseLevels ? Common.OffenseLevels.All : [OffenseLevel.FelonyUnspecified, OffenseLevel.MisdemeanorUnspecified];

    /// <summary>True when a charge under this state's law may carry <paramref name="level"/> (see <see cref="OffenseLevels"/>).</summary>
    public bool AllowsOffenseLevel(OffenseLevel level) => OffenseLevels.Contains(level);

    /// <summary>
    /// A charge catalog seed ships for this state (<c>Documents/charges.{state}.json</c>), offered on the
    /// Test Data page. Only Texas has one.
    /// </summary>
    public bool HasChargeSeed => IsTexas;

    /// <summary>
    /// The fewest days the law allows between issuing a citation and the court appearance it sets:
    /// Texas, 10 (Transportation Code sec. 543.006(a); see
    /// <see cref="ConfigurationKeys.TexasMinimumCitationDaysToAppearance"/>). Zero where no floor is on
    /// file. <see cref="ConfigurationKeys.CitationMinimumDaysToAppearance"/> may be higher, never lower.
    /// </summary>
    public int MinimumCitationDaysToAppearance => IsTexas ? ConfigurationKeys.TexasMinimumCitationDaysToAppearance : 0;

    /// <summary>
    /// Whether the defendant's demand for an earlier hearing lifts the minimum days to the court appearance: Texas,
    /// yes (Transportation Code sec. 543.006(a), "unless the person demands an earlier hearing"). False where no such
    /// exception is on file, so the agency's own minimum still holds there and the citation page does not offer the
    /// demand.
    /// </summary>
    public bool CitationMinimumWaivedOnEarlierHearingDemand => IsTexas;

    /// <summary>The law that sets <see cref="MinimumCitationDaysToAppearance"/>, as cited on screen; null where none is on file.</summary>
    public string? MinimumCitationDaysToAppearanceAuthority => IsTexas ? "Transportation Code sec. 543.006(a)" : null;

    /// <summary>
    /// The admonishment a citation must carry, word for word, in boldfaced or underlined type or in capital
    /// letters: Texas, Code of Criminal Procedure art. 14.06(b)(5), copied from the statute text on
    /// 2026-11-25 (tcss.legis.texas.gov, CR.14). Fixed by law, so it is not a setting; when the legislature
    /// changes it, change it here. Null where no such text is on file.
    /// </summary>
    public string? CitationFirearmAdmonishment => IsTexas ? TexasCitationFirearmAdmonishment : null;

    public const string TexasCitationFirearmAdmonishment =
        "If you are convicted of a misdemeanor offense involving violence where you are or were a spouse, intimate partner, " +
        "parent, or guardian of the victim or are or were involved in another, similar relationship with the victim, it may be " +
        "unlawful for you to possess or purchase a firearm, including a handgun or long gun, or ammunition, pursuant to federal " +
        "law under 18 U.S.C. Section 922(g)(9) or Section 46.04(b), Texas Penal Code. If you have any questions whether these " +
        "laws make it illegal for you to possess or purchase a firearm, you should consult an attorney.";

    /// <summary>
    /// Default for the notice a citation must carry about alternatives to paying the full fine and costs
    /// for a person unable to pay (Texas: Code of Criminal Procedure art. 14.06(b)(4), which prescribes the
    /// subject but no wording). The Texas default names the alternatives art. 45A.252(b) gives a justice or
    /// municipal court (read 2026-11-25): paying later or in installments (art. 45A.253), community service
    /// (art. 45A.254) and waiver (art. 45A.257), or a combination. The agency may word its own
    /// (<see cref="ConfigurationKeys.CitationFineAlternativesNotice"/>) but not leave it out. Null where none is on file.
    /// </summary>
    public string? DefaultCitationFineAlternativesNotice => IsTexas ? TexasCitationFineAlternativesNotice : null;

    public const string TexasCitationFineAlternativesNotice =
        "If you are convicted and are unable to pay the full fine and costs, the judge may allow you to pay later or in " +
        "installments, to discharge them by community service, or may waive all or part of them, or a combination of these " +
        "(Code of Criminal Procedure art. 45A.252). Ask the court about these options.";

    /// <summary>The notice about alternatives to full payment: the agency's wording when set, otherwise the state default.</summary>
    public string? CitationFineAlternativesNotice(string? configured) =>
        DefaultCitationFineAlternativesNotice is null ? null
        : string.IsNullOrWhiteSpace(configured) ? DefaultCitationFineAlternativesNotice
        : configured.Trim();

    /// <summary>
    /// Default age at which a person is prosecuted as an adult. Texas: 17 (Family Code 51.02(2) and
    /// Penal Code 8.07). Other states default to 18; an agency whose state uses another age sets
    /// <see cref="ConfigurationKeys.AdultCriminalAge"/>.
    /// </summary>
    public int DefaultAdultCriminalAge => LegalAdultCriminalAge ?? CommonAdultCriminalAge;

    /// <summary>
    /// The age of adult criminal responsibility the state's law sets, where it is on file: 17 in Texas,
    /// where a child is a person under 17 (Family Code 51.02(2)). Null elsewhere. The setting may not go
    /// under it, which would treat a juvenile as an adult; it may go over it, which is stricter (roadmap 1.26).
    /// </summary>
    public int? LegalAdultCriminalAge => IsTexas ? 17 : null;

    /// <summary>The law that sets <see cref="LegalAdultCriminalAge"/>, where it is on file.</summary>
    public string? LegalAdultCriminalAgeAuthority => IsTexas ? "Family Code 51.02(2)" : null;

    /// <summary>The law that requires the notice of alternatives to paying the fine on a citation, where it is on file.</summary>
    public string? CitationFineAlternativesNoticeAuthority => IsTexas ? "Code of Criminal Procedure art. 14.06(b)(4)" : null;

    /// <summary>
    /// Default for the law the prosecutor-filing statement cites as the disclosure duty, as it reads in
    /// the sentence "required to be disclosed to the defendant under ...". Null where none is known: the
    /// statement then cites no law until the agency sets <see cref="ConfigurationKeys.CaseFilingDisclosureLaw"/>.
    /// </summary>
    public string? DefaultDisclosureLaw => IsTexas ? "Article 39.14, Code of Criminal Procedure" : null;

    /// <summary>Texas requires the filing statement itself (CCP art. 2A.209); the disclosure duty is art. 39.14.</summary>
    public const string TexasFilingStatementAuthority =
        "Texas Code of Criminal Procedure art. 2A.209 (formerly art. 2.1397); disclosure under art. 39.14.";

    private const string TexasFilingStatementStatute = "Texas Code of Criminal Procedure art. 2A.209 (formerly art. 2.1397)";

    /// <summary>
    /// The statute that requires the filing statement itself, in short form for the certification
    /// checkbox ("art. 2A.209" in Texas). Null where the state has none on file.
    /// </summary>
    public string? FilingStatementStatute => IsTexas ? "art. 2A.209" : null;

    /// <summary>
    /// The authority printed under the filing statement: the statute requiring the statement, where the
    /// state has one, and the disclosure law the statement cites (<paramref name="disclosureLaw"/>, the
    /// agency's setting or the state default). Null when there is neither.
    /// </summary>
    public string? FilingStatementAuthority(string? disclosureLaw)
    {
        var law = string.IsNullOrWhiteSpace(disclosureLaw) ? null : disclosureLaw.Trim();
        if (IsTexas)
            return law is null || law == DefaultDisclosureLaw
                ? TexasFilingStatementAuthority
                : $"{TexasFilingStatementStatute}; disclosure under {law}.";
        return law is null ? null : $"Disclosure under {law}.";
    }

    /// <summary>
    /// What this state's law says about one of its own protection order types (roadmap 1.18, D7): the duration at
    /// issue, the rule when no period is stated, whether the expiry can move by law, and whether service is needed
    /// before the order is enforceable as an offense. Null for any other value, and for every state whose rules are
    /// not on file, so an agency outside Texas is never shown a Texas statute.
    /// </summary>
    public ProtectionOrderTypeRule? ProtectionOrderTypeRule(string? typeValue) =>
        IsTexas ? TexasProtectionOrderTypes.RuleFor(typeValue) : null;

    /// <summary>
    /// Resolves the stored <see cref="ConfigurationKeys.AgencyState"/> value, falling back to
    /// <see cref="ConfigurationKeys.DefaultAgencyState"/> when it is missing or not a known state.
    /// </summary>
    public static StateProfile FromConfigValue(string? value) =>
        UsStates.Normalize(value) is { } code ? new StateProfile(code) : new StateProfile(ConfigurationKeys.DefaultAgencyState);

    /// <summary>
    /// The agency's adult age: its setting when valid, else the state default. Never under the state's legal age
    /// (<see cref="LegalAdultCriminalAge"/>), even for a value stored before that floor was enforced: the law is the floor.
    /// </summary>
    public int AdultCriminalAge(string? configured) =>
        int.TryParse(configured?.Trim(), out var age) && age is >= ConfigurationKeys.MinAdultCriminalAge and <= ConfigurationKeys.MaxAdultCriminalAge
            ? Math.Max(age, LegalAdultCriminalAge ?? age)
            : DefaultAdultCriminalAge;

    /// <summary>The disclosure law the filing statement cites: the agency's setting when set, else the state default.</summary>
    public string? DisclosureLaw(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultDisclosureLaw : configured.Trim();
}
