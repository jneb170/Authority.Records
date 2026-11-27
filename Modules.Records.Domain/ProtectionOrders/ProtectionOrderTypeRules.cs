namespace Modules.Records.Domain.ProtectionOrders;

/// <summary>
/// What one state's law says about one of its own order types (roadmap 1.18, D7): the duration an order
/// may have at issue, what happens when it states no period, whether its expiry can move by law after the
/// stated date, and whether violating it is an offense only once it is served. Every value comes from a
/// statute row marked verified in <c>.claude/skills/texas-arrest-to-court/references/statutes-and-deadlines.md</c>.
/// The RMS uses them only for advisories and status wording; it never refuses an order because of them.
/// </summary>
/// <param name="MinDaysAtIssue">Fewest days after issue the stated expiry may be, or null.</param>
/// <param name="MaxDaysAtIssue">Most days after issue the stated expiry may be, or null.</param>
/// <param name="DurationAuthority">The law the range comes from, as cited on screen.</param>
/// <param name="NoPeriodStated">What the law says when the order states no period, or null.</param>
/// <param name="ExpiryMayMoveByLaw">What can extend the order after its stated expiry, or null when nothing can.</param>
/// <param name="ServiceRequiredBeforeEnforcement">What the law says about an unserved order, or null.</param>
public sealed record ProtectionOrderTypeRule(
    int? MinDaysAtIssue,
    int? MaxDaysAtIssue,
    string? DurationAuthority,
    string? NoPeriodStated,
    string? ExpiryMayMoveByLaw,
    string? ServiceRequiredBeforeEnforcement);

/// <summary>
/// The Texas order types (D8), as <c>ProtectionOrderType</c> picklist values, and their rules. Only a Texas
/// agency is seeded with them, and the commands refuse them for an agency in another state.
/// </summary>
public static class TexasProtectionOrderTypes
{
    public const string EmergencyProtection = "TX:CCP-17.292";
    public const string EmergencyProtectionDeadlyWeapon = "TX:CCP-17.292(b)(2)";
    public const string TemporaryExParte = "TX:FC-83";
    public const string ProtectiveOrder = "TX:FC-85";
    public const string DivorceSuit = "TX:FC-6.504";
    public const string AbuseOrNeglect = "TX:FC-261F";
    public const string VictimTemporaryExParte = "TX:CCP-7B.002";
    public const string VictimProtectiveOrder = "TX:CCP-7B.003";
    public const string BondConditions = "TX:BOND";
    public const string OtherJurisdiction = "TX:FC-88";

    private const string Title4ExpiryMoves =
        "The law can extend it after its stated expiry: Family Code 85.025(c) when the respondent was confined on that date or " +
        "released less than a year before it, and 85.025(a-2) to (a-4) when a divorce, a parent-child suit or a family violence " +
        "case is still pending. Confirm in TCIC.";

    private static readonly IReadOnlyDictionary<string, ProtectionOrderTypeRule> Rules =
        new Dictionary<string, ProtectionOrderTypeRule>(StringComparer.Ordinal)
        {
            // CCP art. 17.292(j): "up to the 91st day but not less than 61 days after the date of issuance".
            [EmergencyProtection] = new(61, 91, "Code of Criminal Procedure art. 17.292(j)", null, null, null),
            // CCP art. 17.292(j): under (b)(2), "up to the 121st day but not less than 91 days".
            [EmergencyProtectionDeadlyWeapon] = new(91, 121, "Code of Criminal Procedure art. 17.292(j)", null, null, null),
            // Family Code 83.002: at most 20 days, extendable by 20-day periods; Penal Code 25.07(a): an offense only once served.
            [TemporaryExParte] = new(null, 20, "Family Code 83.002(a)", null, null,
                "Not served: violating a temporary ex parte order is an offense only once it has been served (Penal Code 25.07(a))."),
            // Family Code 85.025(a): at most two years unless (a-1); two years when no period is stated; (a-2) to (a-4), (c).
            [ProtectiveOrder] = new(null, 730, "Family Code 85.025(a), unless the court found a ground in 85.025(a-1)",
                "When the order states no period, Family Code 85.025(a)(2) gives the second anniversary of its issue date, unless 85.025(a-2) to (a-4) apply.",
                Title4ExpiryMoves, null),
            // Family Code 6.504: rendered "as provided by Subtitle B, Title 4", so 85.025 applies.
            [DivorceSuit] = new(null, 730, "Family Code 85.025(a), unless the court found a ground in 85.025(a-1)",
                "When the order states no period, Family Code 85.025(a)(2) gives the second anniversary of its issue date, unless 85.025(a-2) to (a-4) apply.",
                Title4ExpiryMoves, null),
            // CCP art. 7B.007(a): for life or a shorter stated period; two years when none is stated.
            [VictimProtectiveOrder] = new(null, null, null,
                "When the order states no period, Code of Criminal Procedure art. 7B.007(a) gives the second anniversary of its issue date.",
                null, null),
            // Family Code 88.004(d): inform the respondent, attempt service, allow a reasonable opportunity to comply.
            [OtherJurisdiction] = new(null, null, null, null, null,
                "Not served: an officer who finds a foreign order unenforceable because the respondent was not served informs them, " +
                "makes a reasonable effort to serve it and allows a reasonable opportunity to comply before enforcing it (Family Code 88.004(d))."),
        };

    /// <summary>The rule for a Texas type value, or null for any other value.</summary>
    public static ProtectionOrderTypeRule? RuleFor(string? typeValue) =>
        typeValue is not null && Rules.TryGetValue(typeValue, out var rule) ? rule : null;
}
