namespace Modules.Records.Domain.Common;

/// <summary>
/// What kind of organization a name of type <see cref="NameTypes.Business"/> is (roadmap 1.13, D2). Fixed codes with fixed
/// labels, not an agency picklist: an organization is a name every agency in the jurisdiction reads, and rules hang on the
/// type (the NIBRS victim type suggestion, the identifier rule, the search box's group). The labels are fixed too, so no
/// agency can relabel a code into a designation the owner ruled out (D3: no gang type and no membership). A name with
/// no type is "type not recorded".
/// </summary>
public static class OrganizationTypes
{
    public const string Business = "Business";
    public const string FinancialInstitution = "FinancialInstitution";
    public const string School = "School";
    public const string Government = "Government";
    public const string LawEnforcementAgency = "LawEnforcementAgency";
    public const string Religious = "Religious";
    public const string HealthCare = "HealthCare";

    /// <summary>A club, society or association.</summary>
    public const string Nonprofit = "Nonprofit";

    public const string Other = "Other";

    /// <summary>The widest code, for the column.</summary>
    public const int MaxLength = 30;

    public static readonly IReadOnlyList<string> All =
        [Business, FinancialInstitution, School, Government, LawEnforcementAgency, Religious, HealthCare, Nonprofit, Other];

    /// <summary>The code as stored, matched without regard to case, or null when it is not a type.</summary>
    public static string? Find(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : All.FirstOrDefault(t => string.Equals(t, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The fixed label of a code; an unknown value is shown as it is.</summary>
    public static string Label(string type) => type switch
    {
        Business => "Business",
        FinancialInstitution => "Financial institution",
        School => "School",
        Government => "Government",
        LawEnforcementAgency => "Law enforcement agency",
        Religious => "Religious organization",
        HealthCare => "Health care",
        Nonprofit => "Club, society or association",
        Other => "Other",
        _ => type,
    };
}
