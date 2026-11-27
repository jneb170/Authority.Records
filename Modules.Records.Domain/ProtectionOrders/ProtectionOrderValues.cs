namespace Modules.Records.Domain.ProtectionOrders;

// The fixed lists of roadmap 1.18 (Documents/specs/1.18-protection-orders.md). They are facts the
// court or the agency records, not agency policy, so they are not picklists.

/// <summary>How the order states its end (D5).</summary>
public enum ProtectionOrderExpiryKind
{
    /// <summary>The order states an expiry date (NCIC EXP).</summary>
    Date,

    /// <summary>The order is for life or states that it does not expire (NCIC <c>NONEXP</c>).</summary>
    NonExpiring,

    /// <summary>The order states no period; the law or later events set it. Never read as in effect.</summary>
    NotStated,
}

/// <summary>Which side of the order a party is on (D10).</summary>
public enum ProtectionOrderPartyRole
{
    Restrained,
    Protected,
}

/// <summary>From whom the agency received the order or a later notice of it (D21).</summary>
public enum ProtectionOrderSource
{
    CourtOrClerk,
    Magistrate,
    ProtectedPerson,
    OtherAgency,
    State,
    Other,
}

/// <summary>
/// The NCIC Brady indicator as recorded from the order or the court (D23). The RMS never works it out:
/// whether an order disqualifies the subject under federal law is a legal determination.
/// </summary>
public enum BradyIndicator
{
    NotDetermined,
    Yes,
    No,
    Unknown,
}

/// <summary>What kind of place a stay-away condition protects (CCP art. 17.292(c)(3), Family Code 85.022(b)(3), (4)).</summary>
public enum ProtectionOrderPlaceKind
{
    Residence,
    WorkplaceOrBusiness,
    ChildCareFacility,
    School,
    Other,
}

/// <summary>The unit a minimum distance is written in on the order.</summary>
public enum DistanceUnit
{
    Feet,
    Yards,
    Miles,
}

/// <summary>Whom a condition binds (Family Code 85.021 binds "a party"; most conditions bind the restrained person).</summary>
public enum ConditionAppliesTo
{
    RestrainedPerson,
    AllParties,
    ProtectedPerson,
}

/// <summary>
/// What this agency's records say about whether the order is in effect today (D2). Derived from the
/// order's facts and the date, never stored.
/// </summary>
public enum ProtectionOrderStatus
{
    /// <summary>A standing termination (vacated, dismissed, rescinded, superseded) takes effect on or before today.</summary>
    Terminated,

    /// <summary>Past its stated expiry date, for an order whose expiry the law can move after that date.</summary>
    PastStatedExpiry,

    /// <summary>Past its stated expiry date.</summary>
    Expired,

    /// <summary>Its effective date is after today.</summary>
    NotYetInEffect,

    /// <summary>Its stated expiry date is today (any stated time is shown, never applied).</summary>
    ExpiresToday,

    /// <summary>The order states no period. Never read as plainly in effect.</summary>
    ExpiryNotRecorded,

    /// <summary>In effect by this agency's records.</summary>
    InEffect,
}

/// <summary>A postal address as written on the order (D26), structured so a TCIC entry needs no remodelling.</summary>
public sealed record PostalAddress(
    string? Street,
    string? City,
    string? State,
    string? Zip,
    string? County,
    string? CountyCode)
{
    public const int StreetMaxLength = 100;
    public const int CityMaxLength = 50;
    public const int ZipMaxLength = 10;
    public const int CountyMaxLength = 50;
    public const int CountyCodeMaxLength = 3;

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Street) && string.IsNullOrWhiteSpace(City) && string.IsNullOrWhiteSpace(State)
        && string.IsNullOrWhiteSpace(Zip) && string.IsNullOrWhiteSpace(County) && string.IsNullOrWhiteSpace(CountyCode);

    /// <summary>The address trimmed, with blank parts as null and the state upper-cased; null when nothing is left.</summary>
    public static PostalAddress? Normalize(PostalAddress? address)
    {
        if (address is null || address.IsEmpty)
            return null;
        return new PostalAddress(
            Clean(address.Street),
            Clean(address.City),
            Clean(address.State)?.ToUpperInvariant(),
            Clean(address.Zip),
            Clean(address.County),
            Clean(address.CountyCode));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// True when two addresses name the same street address in the same city, however they are written: case,
    /// punctuation, spacing and the usual suffix and direction words ("Street" and "St", "North" and "N") are ignored.
    /// A false "no" here would show a victim's address (D11), so the comparison leans to "same".
    /// </summary>
    public static bool SamePlace(PostalAddress a, PostalAddress b) =>
        Canonical(a.Street) is { Length: > 0 } street && street == Canonical(b.Street)
        && Canonical(a.City) == Canonical(b.City);

    /// <summary>True when free text such as a place of service contains <paramref name="address"/>'s street, however written.</summary>
    public static bool Mentions(string? text, PostalAddress address) =>
        Canonical(address.Street) is { Length: > 0 } street && $" {Canonical(text)} ".Contains($" {street} ", StringComparison.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> Abbreviations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["STREET"] = "ST", ["AVENUE"] = "AVE", ["AV"] = "AVE", ["ROAD"] = "RD", ["DRIVE"] = "DR", ["LANE"] = "LN",
        ["BOULEVARD"] = "BLVD", ["COURT"] = "CT", ["PLACE"] = "PL", ["CIRCLE"] = "CIR", ["PARKWAY"] = "PKWY",
        ["HIGHWAY"] = "HWY", ["TERRACE"] = "TER", ["TRAIL"] = "TRL", ["WAY"] = "WAY", ["SQUARE"] = "SQ",
        ["NORTH"] = "N", ["SOUTH"] = "S", ["EAST"] = "E", ["WEST"] = "W",
        ["NORTHEAST"] = "NE", ["NORTHWEST"] = "NW", ["SOUTHEAST"] = "SE", ["SOUTHWEST"] = "SW",
        ["APARTMENT"] = "APT", ["SUITE"] = "STE", ["NUMBER"] = "NO",
    };

    private static string Canonical(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        var words = new string(value.ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Abbreviations.TryGetValue(w, out var short_) ? short_ : w);
        return string.Join(' ', words);
    }
}

/// <summary>
/// The NCIC Protection Order Conditions (PCO) codes, as NIEM 6.0's <c>PCOCodeSimpleType</c> lists them
/// (<c>.claude/skills/ncic-cjis/references/ncic-files-and-transactions.md</c>, read 2026-11-26). The
/// agency's <c>ProtectionOrderCondition</c> items with these values cannot be switched off (D9); any other
/// value is the agency's or the state's own condition and goes to NCIC as <see cref="Other"/> with its text.
/// </summary>
public static class NcicProtectionOrderConditions
{
    public const string NoAbuseOrStalking = "01";
    public const string NoThreatsToFamily = "02";
    public const string ExclusivePossessionOfResidence = "03";
    public const string StayAway = "04";
    public const string NoCommunication = "05";
    public const string SubjectHasVisitationOrCustody = "06";
    public const string NoFirearms = "07";

    /// <summary>"See the miscellaneous field": an order's condition no other code covers, with its text.</summary>
    public const string Other = "08";

    public const string ProtectedPersonHasCustody = "09";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        NoAbuseOrStalking, NoThreatsToFamily, ExclusivePossessionOfResidence, StayAway, NoCommunication,
        SubjectHasVisitationOrCustody, NoFirearms, Other, ProtectedPersonHasCustody,
    };

    /// <summary>The PCO code a condition value is sent as: itself when it is one, otherwise <see cref="Other"/>.</summary>
    public static string NcicCodeFor(string value) => All.Contains(value) ? value : Other;
}

/// <summary>
/// The state marker on picklist values that belong to one state's law (D8): a USPS code and a colon
/// (<c>TX:CCP-17.292</c>). A value without the marker is generic or the agency's own.
/// </summary>
public static class StateMarkedValues
{
    /// <summary>The state code a value is marked for, or null for an unmarked value.</summary>
    public static string? StateOf(string? value)
    {
        if (value is null || value.Length < 4 || value[2] != ':')
            return null;
        var code = value[..2];
        return char.IsAsciiLetterUpper(code[0]) && char.IsAsciiLetterUpper(code[1]) && Common.UsStates.Normalize(code) == code
            ? code
            : null;
    }

    /// <summary>True when <paramref name="value"/> may be used by an agency whose state is <paramref name="stateCode"/>.</summary>
    public static bool IsAvailableFor(string? value, string stateCode) =>
        StateOf(value) is not { } marked || string.Equals(marked, stateCode, StringComparison.Ordinal);

    public static string Mark(string stateCode, string localPart) => $"{stateCode}:{localPart}";
}
