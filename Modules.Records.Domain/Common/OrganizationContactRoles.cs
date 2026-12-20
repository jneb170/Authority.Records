namespace Modules.Records.Domain.Common;

/// <summary>
/// The part a contact plays for an organization (roadmap 1.13, D11, D12): fixed codes with fixed labels, not an agency
/// picklist, because a contact is on a record every agency in the jurisdiction reads and the owner ruled the labels fixed
/// (decision 3). Every role is a part in the organization's operation or its premises; there is no member, associate,
/// student, affiliate or "other" role, since a free role is where a membership list would go (D3, D12).
/// </summary>
public static class OrganizationContactRoles
{
    public const string Owner = "Owner";
    public const string Officer = "Officer";
    public const string Manager = "Manager";
    public const string Employee = "Employee";
    public const string KeyHolder = "KeyHolder";
    public const string EmergencyContact = "EmergencyContact";
    public const string RegisteredAgent = "RegisteredAgent";
    public const string SecurityOrAlarm = "SecurityOrAlarm";

    /// <summary>The widest code, for the column.</summary>
    public const int MaxLength = 30;

    public static readonly IReadOnlyList<string> All =
        [Owner, Officer, Manager, Employee, KeyHolder, EmergencyContact, RegisteredAgent, SecurityOrAlarm];

    /// <summary>
    /// The roles about the building (who to call about the premises), the only ones a religious organization, a club or
    /// association, a school, an "other" one or one whose type is not recorded may hold (D12, owner decision 9).
    /// </summary>
    public static readonly IReadOnlyList<string> BuildingContacts = [KeyHolder, EmergencyContact, SecurityOrAlarm, RegisteredAgent];

    /// <summary>The roles a dispatcher calls about the premises after hours (D16): what "Organizations here" lists.</summary>
    public static readonly IReadOnlyList<string> AfterHours = [KeyHolder, EmergencyContact];

    /// <summary>The code as stored, matched without regard to case, or null when it is not a role.</summary>
    public static string? Find(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : All.FirstOrDefault(r => string.Equals(r, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The fixed label of a code; an unknown value is shown as it is.</summary>
    public static string Label(string role) => role switch
    {
        Owner => "Owner",
        Officer => "Officer",
        Manager => "Manager",
        Employee => "Employee",
        KeyHolder => "Key holder",
        EmergencyContact => "Emergency contact",
        RegisteredAgent => "Registered agent",
        SecurityOrAlarm => "Security or alarm contact",
        _ => role,
    };

    /// <summary>
    /// True when an organization of <paramref name="organizationType"/> (an <see cref="OrganizationTypes"/> code, or null for
    /// "type not recorded") holds building contacts only: a religious organization, a club or association, a school, an
    /// "other" one or one whose type is not recorded (D12). Its people are never listed as owners, officers, managers or
    /// employees, since any of those could be a congregation, a club's officers or a school's students and staff.
    /// </summary>
    public static bool BuildingContactsOnly(string? organizationType) =>
        OrganizationTypes.Find(organizationType) is not (OrganizationTypes.Business or OrganizationTypes.FinancialInstitution
            or OrganizationTypes.Government or OrganizationTypes.LawEnforcementAgency or OrganizationTypes.HealthCare);

    /// <summary>True when an organization of <paramref name="organizationType"/> may hold a contact in <paramref name="role"/>.</summary>
    public static bool Allows(string? organizationType, string role) =>
        !BuildingContactsOnly(organizationType) || BuildingContacts.Contains(role);

    /// <summary>The roles an organization of <paramref name="organizationType"/> may hold, in <see cref="All"/>'s order.</summary>
    public static IReadOnlyList<string> AllowedFor(string? organizationType) =>
        All.Where(r => Allows(organizationType, r)).ToList();

    /// <summary>
    /// True when the organization's page lists the people whose employer row names it (D12, D15): only the types whose
    /// staff is not a group of belief, association or learning.
    /// </summary>
    public static bool ListsEmployees(string? organizationType) => !BuildingContactsOnly(organizationType);

    /// <summary>
    /// The date a contact became due for review (D13): <paramref name="reviewMonths"/> after it was last reviewed, or after it
    /// was recorded (<paramref name="recordedOn"/>, the reading agency's date of that instant) when never reviewed; null when
    /// the agency reviews none (0 months) or it is not due by <paramref name="today"/>. Shown, never hidden: a stale key
    /// holder is still the best lead.
    /// </summary>
    public static DateOnly? DueForReviewSince(DateOnly? reviewedOn, DateOnly recordedOn, int reviewMonths, DateOnly today)
    {
        if (reviewMonths <= 0)
            return null;
        var due = (reviewedOn ?? recordedOn).AddMonths(reviewMonths);
        return due <= today ? due : null;
    }
}
