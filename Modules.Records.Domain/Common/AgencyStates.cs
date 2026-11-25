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

    /// <summary>The law that sets <see cref="MinimumCitationDaysToAppearance"/>, as cited on screen; null where none is on file.</summary>
    public string? MinimumCitationDaysToAppearanceAuthority => IsTexas ? "Transportation Code sec. 543.006(a)" : null;

    /// <summary>
    /// Default age at which a person is prosecuted as an adult. Texas: 17 (Family Code 51.02(2) and
    /// Penal Code 8.07). Other states default to 18; an agency whose state uses another age sets
    /// <see cref="ConfigurationKeys.AdultCriminalAge"/>.
    /// </summary>
    public int DefaultAdultCriminalAge => IsTexas ? 17 : CommonAdultCriminalAge;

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
    /// Resolves the stored <see cref="ConfigurationKeys.AgencyState"/> value, falling back to
    /// <see cref="ConfigurationKeys.DefaultAgencyState"/> when it is missing or not a known state.
    /// </summary>
    public static StateProfile FromConfigValue(string? value) =>
        UsStates.Normalize(value) is { } code ? new StateProfile(code) : new StateProfile(ConfigurationKeys.DefaultAgencyState);

    /// <summary>The agency's adult age: its setting when valid, else the state default.</summary>
    public int AdultCriminalAge(string? configured) =>
        int.TryParse(configured?.Trim(), out var age) && age is >= ConfigurationKeys.MinAdultCriminalAge and <= ConfigurationKeys.MaxAdultCriminalAge
            ? age
            : DefaultAdultCriminalAge;

    /// <summary>The disclosure law the filing statement cites: the agency's setting when set, else the state default.</summary>
    public string? DisclosureLaw(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultDisclosureLaw : configured.Trim();
}
