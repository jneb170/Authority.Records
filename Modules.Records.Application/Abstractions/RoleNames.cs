namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Identity role names. Authorization checks ask for a <see cref="Permissions"/> entry, not a role: each agency
/// decides which permissions its roles hold (<see cref="IAgencyRolePermissions"/>, starting from the defaults in
/// <see cref="RolePermissions"/>). Role names remain for assigning users, for settings that list roles, and for
/// the jurisdiction-level <see cref="Super"/> role.
/// </summary>
/// <remarks>
/// The keys are stored (Identity roles, <c>AgencyRoles.RoleName</c>, settings that list roles), so a key never changes once
/// released; what people read is <see cref="DisplayName"/>. Thirteen of the agency roles are 1.3's default role set (PR 6,
/// <c>Documents/specs/1.3-permissions-remaining.md</c>, "Default roles"); the custodian of records is roadmap 1.20's.
/// </remarks>
public static class RoleNames
{
    public const string Super = "Super";
    public const string Admin = "Admin";
    public const string Supervisor = "Supervisor";
    public const string Officer = "Officer";
    public const string Dispatcher = "Dispatcher";

    /// <summary>Records unit staff: index maintenance, state reporting, records release.</summary>
    public const string Records = "Records";

    /// <summary>
    /// Follow-up investigators (detectives). Hold cases, and write the incidents, arrests and citations they wrote or are
    /// assigned to through a case (1.3 PR 6 and its follow-up of 8 December 2026); otherwise an officer's record access.
    /// </summary>
    public const string Investigator = "Investigator";

    /// <summary>Command staff: view agency-wide and read the audit log; the approvals they give come with 1.1 and 1.19.</summary>
    public const string Command = "Command";

    /// <summary>Crime analysts: view agency-wide, no writes. Reports and statistics come with 1.21.</summary>
    public const string Analyst = "Analyst";

    /// <summary>Supervisors of investigations (1.3 PR 6): screen, assign and supervise cases, and work their unit's cases.</summary>
    public const string InvestigationsSupervisor = "InvestigationsSupervisor";

    /// <summary>
    /// Records unit supervisors (1.3 PR 6): a records clerk's work, plus deleting and restoring incidents, arrests and
    /// citations, and the sensitive and internal records a court order can reach (3.3 Q11).
    /// </summary>
    public const string RecordsSupervisor = "RecordsSupervisor";

    /// <summary>
    /// Property and evidence technicians (1.3 PR 6): the evidence custodian since 1.11 PR 2 (<c>evidence.read</c>, <c>intake</c>,
    /// <c>custody</c> and <c>manage</c>), with the reads.
    /// </summary>
    public const string EvidenceTechnician = "EvidenceTechnician";

    /// <summary>
    /// Internal affairs investigators (1.3 PR 6): see Internal and Sensitive records, write the reports they wrote, and hold <c>record.restrict</c>
    /// with <c>restricted.internal</c> and <c>restricted.sensitive</c>, so someone can lift Internal from a record (the owner's
    /// ruling of 6 December 2026), and lift Sensitive or mark Internal on a sensitive one (the owner's decision of 8 December).
    /// </summary>
    public const string InternalAffairs = "InternalAffairs";

    /// <summary>Auditors (1.3 PR 6): read the audit log, with no record access.</summary>
    public const string Auditor = "Auditor";

    /// <summary>
    /// Custodians of records (roadmap 1.20; 3.3 D18): the one role that opens a record a court sealed, with the court order
    /// register's work beside it. It reads no record type by itself, so its members hold a role that does, and a new agency has none.
    /// </summary>
    public const string CustodianOfRecords = "CustodianOfRecords";

    /// <summary>
    /// Roles whose members can be made primary investigator on a case. Officers are included
    /// because a sergeant can assign follow-up back to the reporting officer, and at a small
    /// agency that is the normal path; supervisors are included because they work cases too, and investigations
    /// supervisors because they work their unit's cases (1.3 PR 6).
    /// </summary>
    public static readonly IReadOnlyList<string> CaseHolders = [Investigator, Officer, Supervisor, InvestigationsSupervisor];

    /// <summary>Every role, in the order they are seeded and listed in the admin UI.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Super, Admin, Command, Supervisor, Officer, Investigator, InvestigationsSupervisor, Dispatcher, Records, RecordsSupervisor,
        EvidenceTechnician, InternalAffairs, Analyst, Auditor, CustodianOfRecords,
    ];

    /// <summary>The roles an agency assigns and tailors: every one but the jurisdiction-level <see cref="Super"/>.</summary>
    public static readonly IReadOnlyList<string> Agency = All.Where(r => r != Super).ToArray();

    /// <summary>
    /// The agency roles that existed before the default role set (1.3 PR 6): the roles an agency with data keeps on their
    /// legacy basis (D26, <see cref="RolePermissions.Legacy"/>). A role added later has no legacy.
    /// </summary>
    public static readonly IReadOnlyList<string> BeforeDefaultRoleSet =
        [Admin, Command, Supervisor, Officer, Investigator, Dispatcher, Records, Analyst];

    private static readonly IReadOnlyDictionary<string, string> DisplayNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Super] = "Platform administrator",
        [Admin] = "Agency administrator",
        [Command] = "Command staff",
        [Supervisor] = "Patrol supervisor",
        [Officer] = "Patrol officer",
        [Investigator] = "Investigator",
        [InvestigationsSupervisor] = "Investigations supervisor",
        [Dispatcher] = "Dispatcher",
        [Records] = "Records clerk",
        [RecordsSupervisor] = "Records supervisor",
        [EvidenceTechnician] = "Evidence technician",
        [InternalAffairs] = "Internal affairs investigator",
        [Analyst] = "Crime analyst",
        [Auditor] = "Auditor",
        [CustodianOfRecords] = "Custodian of records",
    };

    /// <summary>What people read for <paramref name="role"/>; the key itself for a name that is not a role.</summary>
    public static string DisplayName(string role) => DisplayNames.GetValueOrDefault(role, role);

    /// <summary>
    /// What people read for an agency's role (roadmap 1.3R, R4): the name the agency gave it (<paramref name="agencyName"/>,
    /// the row's <c>DisplayName</c>), else the code's.
    /// </summary>
    public static string DisplayName(string role, string? agencyName)
        => string.IsNullOrWhiteSpace(agencyName) ? DisplayName(role) : agencyName;
}
