namespace Modules.Records.Domain.Common;

/// <summary>
/// The identifier types of an organization (roadmap 1.13, D8): four <see cref="PicklistTypes.NameIdentifierType"/> defaults,
/// two numbers a whole company holds (a federal employer identification number, a state taxpayer number) and two each place
/// of business holds (a sales tax permit, a business, alcohol or other license or permit), the issuing authority saying which
/// state or licensing body. State-neutral, so no state's list is needed.
/// <para>
/// On an organization the NCIC person identifier values of the defaults (<see cref="PersonValues"/>) are refused, on a person
/// these four; a value an agency added itself is allowed on either. The rule applies when a row is added or changed, so rows
/// held before it are kept. Values are matched without regard to case, as an agency's item may hold them.
/// </para>
/// </summary>
public static class OrganizationIdentifierTypes
{
    /// <summary>Federal employer identification number: one per company.</summary>
    public const string Fein = "FEIN";

    /// <summary>State taxpayer number: one per company.</summary>
    public const string StateTaxpayerId = "StateTaxpayerId";

    /// <summary>Sales tax permit number: one per place of business.</summary>
    public const string SalesTaxPermit = "SalesTaxPermit";

    /// <summary>A business, alcohol or other license or permit number: one per place of business.</summary>
    public const string BusinessLicence = "BusinessLicence";

    /// <summary>The numbers a whole company holds, which every one of its places shares.</summary>
    public static readonly IReadOnlySet<string> CompanyWide =
        new HashSet<string>([Fein, StateTaxpayerId], StringComparer.OrdinalIgnoreCase);

    /// <summary>The numbers each place of business holds.</summary>
    public static readonly IReadOnlySet<string> PerPlace =
        new HashSet<string>([SalesTaxPermit, BusinessLicence], StringComparer.OrdinalIgnoreCase);

    /// <summary>The four, in the order the defaults list them.</summary>
    public static readonly IReadOnlyList<string> All = [Fein, StateTaxpayerId, SalesTaxPermit, BusinessLicence];

    private static readonly IReadOnlySet<string> AllSet = new HashSet<string>(All, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The person identifier values of the defaults: the NCIC person identifier fields and miscellaneous-number prefixes
    /// (an operator's license, a state identification number, a passport, a military serial number), which an organization
    /// never holds.
    /// </summary>
    public static readonly IReadOnlySet<string> PersonValues = new HashSet<string>(
        PicklistDefaults.For(PicklistTypes.NameIdentifierType).Select(d => d.Value).Where(v => !AllSet.Contains(v)),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The type's value as <see cref="All"/> spells it, for a value an item holds in any letter case; null for any other
    /// value. Match keys and the matcher compare by it (D9, D10).
    /// </summary>
    public static string? Canonical(string? value) =>
        value is null ? null : All.FirstOrDefault(v => string.Equals(v, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>True for an identifier type value that is an organization's.</summary>
    public static bool IsOrganizationValue(string? value) => value is not null && AllSet.Contains(value.Trim());

    /// <summary>True for an identifier type value that is one of the defaults' person values.</summary>
    public static bool IsPersonValue(string? value) => value is not null && PersonValues.Contains(value.Trim());
}
