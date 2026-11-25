namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Identity role names. Authorization checks ask for a <see cref="Permissions"/> entry, not a role: each agency
/// decides which permissions its roles hold (<see cref="IAgencyRolePermissions"/>, starting from the defaults in
/// <see cref="RolePermissions"/>). Role names remain for assigning users, for settings that list roles, and for
/// the jurisdiction-level <see cref="Super"/> role.
/// </summary>
public static class RoleNames
{
    public const string Super = "Super";
    public const string Admin = "Admin";
    public const string Supervisor = "Supervisor";
    public const string Officer = "Officer";
    public const string Dispatcher = "Dispatcher";

    /// <summary>Records unit staff: index maintenance, state reporting, records release.</summary>
    public const string Records = "Records";

    /// <summary>Follow-up investigators (detectives). Hold cases; otherwise the same record access as officers.</summary>
    public const string Investigator = "Investigator";

    /// <summary>Command staff: view agency-wide and read the audit log; the approvals they give come with 1.1 and 1.19.</summary>
    public const string Command = "Command";

    /// <summary>Crime analysts: view agency-wide, no writes. Reports and statistics come with 1.21.</summary>
    public const string Analyst = "Analyst";

    /// <summary>
    /// Roles whose members can be made primary investigator on a case. Officers are included
    /// because a sergeant can assign follow-up back to the reporting officer, and at a small
    /// agency that is the normal path; supervisors are included because they work cases too.
    /// </summary>
    public static readonly IReadOnlyList<string> CaseHolders = [Investigator, Officer, Supervisor];

    /// <summary>Every role, in the order they are seeded and listed in the admin UI.</summary>
    public static readonly IReadOnlyList<string> All = [Super, Admin, Command, Supervisor, Officer, Investigator, Dispatcher, Records, Analyst];

    /// <summary>The roles an agency assigns and tailors: every one but the jurisdiction-level <see cref="Super"/>.</summary>
    public static readonly IReadOnlyList<string> Agency = All.Where(r => r != Super).ToArray();
}
