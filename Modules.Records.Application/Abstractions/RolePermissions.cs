namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The default role set: which permissions each role holds until an agency changes it (roadmap 1.3). The six
/// roles that existed before permissions keep exactly the access their role lists gave (migration step 2;
/// <c>RequestPermissionBaselineTests</c> proves it against a recorded baseline). Each agency may then change
/// any role but <see cref="RoleNames.Super"/> (migration step 4): its changes are stored per agency and applied by
/// <see cref="IAgencyRolePermissions"/>, and a role it never changed, or reset, follows this map.
/// </summary>
public static class RolePermissions
{
    private static readonly string[] Reads =
    [
        Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.NameRead,
        Permissions.LocationRead, Permissions.PropertyRead, Permissions.VehicleRead, Permissions.ProtectionOrderRead, Permissions.WarrantRead, Permissions.RecordsRead, Permissions.CaseRead, Permissions.ChargeRead,
        Permissions.PicklistRead, Permissions.ConfigRead, Permissions.RecordsPrint,
    ];

    private static readonly string[] Writes =
    [
        Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite, Permissions.NameWrite,
        Permissions.LocationWrite, Permissions.PropertyWrite, Permissions.VehicleWrite, Permissions.ProtectionOrderServe, Permissions.WarrantServe, Permissions.RecordsWrite,
    ];

    /// <summary>Supervisory acts on records and the agency set-up supervisors share with administrators.</summary>
    private static readonly string[] Supervision =
    [
        Permissions.IncidentDelete, Permissions.IncidentReopen, Permissions.IncidentArchive, Permissions.IncidentVoid,
        Permissions.IncidentApprove, Permissions.IncidentClear, Permissions.NibrsReport,
        Permissions.ArrestDelete, Permissions.ArrestApprove, Permissions.CitationDelete, Permissions.NameDelete, Permissions.LocationDelete,
        Permissions.PropertyDelete, Permissions.VehicleDelete, Permissions.VehicleSupervise, Permissions.ProtectionOrderDelete, Permissions.WarrantDelete, Permissions.RecordsDelete, Permissions.CaseSupervise, Permissions.ChargeSeed, Permissions.AdminPicklists,
        Permissions.DemoTestData,
        // Moving a record to another unit (1.3, D38): supervisory once scopes apply, so not an officer's.
        Permissions.RecordsRoute,
    ];

    /// <summary>The warrants desk (roadmap 1.16, D23): entering, closing, recalling and validating warrants.</summary>
    private static readonly string[] WarrantDesk =
    [
        Permissions.WarrantWrite, Permissions.WarrantRecall, Permissions.WarrantValidate,
    ];

    /// <summary>
    /// Running and building reports (roadmap 1.21 and 1.28, D27): every role but Dispatcher runs them; Admin, Command,
    /// Supervisor, Records and Analyst build them. Officer-level measures and public outputs are restricted access, given
    /// role by role below.
    /// </summary>
    private static readonly string[] ReportRunning = [Permissions.ReportsRun];

    private static readonly string[] ReportBuilding = [Permissions.ReportsRun, Permissions.ReportsBuild];

    private static readonly string[] Administration =
    [
        Permissions.AdminCharges, Permissions.AdminCodeTables, Permissions.AdminConfig, Permissions.AdminNameIndex,
        Permissions.AdminMaintenance, Permissions.AdminUsers, Permissions.AdminAgencies, Permissions.AdminRoles,
        Permissions.AdminOrg, Permissions.AuditRead,
        // Managing the audit log (roadmap 1.4, D20): the agency administrator only, not Command, who reads the log.
        Permissions.AuditManage,
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Super] = Set(Permissions.SuperAuditRead, Permissions.SuperAuditManage, Permissions.SuperJurisdictions),
            // Every agency permission another default role holds, but the restricted-access ones (RestrictedAccess): the
            // agency administrator gives users their roles, and may give only what they hold (D37).
            // So it sees juvenile and sensitive records only where it took part in them (D16, D27); an agency that wants its
            // administrators to see them adds the permission on its Roles page.
            [RoleNames.Admin] = Set([.. Reads, .. Writes, .. Supervision, .. Administration, Permissions.NameMerge, Permissions.CaseWork, Permissions.RecordsExport,
                Permissions.ProtectionOrderWrite, .. WarrantDesk, Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite,
                .. ReportBuilding]),
            // Command prepares and issues the outputs that leave the agency (1.21, D27 and the owner's ruling on open
            // question 2), since it already holds both restricted-record permissions they need.
            [RoleNames.Command] = Set([.. Reads, Permissions.AuditRead, Permissions.RecordsExport, Permissions.ReleaseRead,
                Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive,
                // Internal records (PR 4c): Command only by default, the narrowest role that oversees the whole agency.
                // Command changes nothing, so lifting Internal waits for a role that holds both (PR 6's default roles).
                Permissions.RestrictedInternal,
                .. ReportBuilding, Permissions.ReportsOfficer, Permissions.ReportsPublic]),
            [RoleNames.Supervisor] = Set([.. Reads, .. Writes, .. Supervision, Permissions.NameMerge, Permissions.CaseWork, Permissions.RecordsExport,
                Permissions.ProtectionOrderWrite, .. WarrantDesk, Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite,
                Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive,
                // Marking a record Sensitive or Internal is a supervisor's call (1.3 PR 4c), restricted access (D27).
                Permissions.RecordRestrict,
                .. ReportBuilding, Permissions.ReportsOfficer]),
            [RoleNames.Officer] = Set([.. Reads, .. Writes, Permissions.CaseWork, .. ReportRunning]),
            [RoleNames.Investigator] = Set([.. Reads, .. Writes, Permissions.CaseWork, Permissions.RecordsPseudonym, .. ReportRunning]),
            // Records processes vehicle releases (roadmap 1.9, D8) and records releases (roadmap 1.19).
            [RoleNames.Records] = Set([.. Reads, .. Writes, Permissions.NameMerge, Permissions.IncidentClear, Permissions.NibrsReport, Permissions.RecordsExport,
                Permissions.RecordsRoute,
                Permissions.VehicleSupervise, Permissions.ProtectionOrderWrite, Permissions.ProtectionOrderConfidential,
                .. WarrantDesk, Permissions.WarrantConfidential,
                Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite, Permissions.ReleasePrepare, Permissions.ReleaseIssue,
                Permissions.RestrictedJuvenile,
                // Court orders are the records unit's work (roadmap 1.20); nobody else holds them by default.
                Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderConfirm, Permissions.CourtOrderCarryOut,
                .. ReportBuilding]),
            // Dispatchers take a court's recall at any hour (roadmap 1.16, D23).
            [RoleNames.Dispatcher] = Set([.. Reads, Permissions.WarrantRecall]),
            [RoleNames.Analyst] = Set([.. Reads, Permissions.RecordsExport, .. ReportBuilding]),
        };

    /// <summary>
    /// Permissions a role keeps whatever the agency chooses, so the agency can always manage its users and roles:
    /// the agency administrator always holds <see cref="Permissions.AdminUsers"/> and <see cref="Permissions.AdminRoles"/>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> LockedByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set(Permissions.AdminUsers, Permissions.AdminRoles),
        };

    /// <summary>
    /// The restricted-access permissions (roadmap 1.3, D27): those that open records or details the rest of the agency may
    /// not see, and those for duties kept apart from administration (records release, for example). The agency
    /// administrator does not hold them by default, and who may give a role that holds them follows D27's separation of
    /// user administration from restricted access (<c>UserRoleAssignmentRule</c>). A track that adds such a permission
    /// adds it here.
    /// </summary>
    public static readonly IReadOnlySet<string> RestrictedAccess = Set(
        Permissions.ProtectionOrderConfidential,
        // Sealed warrants (roadmap 1.16, D21): need to know, the Records role only by default.
        Permissions.WarrantConfidential,
        // Records others may not see (roadmap 1.3, D16): juvenile, sensitive and internal records.
        Permissions.RestrictedJuvenile,
        Permissions.RestrictedSensitive,
        Permissions.RestrictedInternal,
        // Who sees a record is decided by those who may see it (1.3 PR 4c, D37): marking records and their access lists
        // is kept apart from administration.
        Permissions.RecordRestrict,
        // A duty kept apart from administration (roadmap 1.19): preparing a public copy is the records unit's work.
        Permissions.ReleasePrepare,
        // A duty kept apart from administration (roadmap 1.19): an issued copy has left the agency and cannot be recalled.
        Permissions.ReleaseIssue,
        // Court orders (roadmap 1.20 and 3.3): the register names people a court has ordered the agency to forget or to
        // shield, so seeing it is restricted in itself, and working it is the records unit's duty, kept apart from
        // administration.
        Permissions.CourtOrderRead,
        Permissions.CourtOrderWrite,
        Permissions.CourtOrderConfirm,
        Permissions.CourtOrderCarryOut,
        // Reports (roadmap 1.21, D27): figures per officer or investigator are personnel information, and a public
        // output, once issued, has left the agency and cannot be recalled.
        Permissions.ReportsOfficer,
        Permissions.ReportsPublic);

    /// <summary>The permissions <paramref name="role"/> holds by default; none for an unknown role.</summary>
    public static IReadOnlySet<string> For(string role)
        => ByRole.TryGetValue(role, out var permissions) ? permissions : EmptySet;

    /// <summary>
    /// The scope at which <paramref name="role"/> holds <paramref name="permission"/> by default (roadmap 1.3, PR 5): agency
    /// for every default grant, so the default roles reach exactly as far as they did before scopes. The default role set
    /// (PR 6) may narrow some; <c>RequestRolesBaseline.tsv</c> names a narrower one beside the role.
    /// </summary>
    public static PermissionScope ScopeFor(string role, string permission) => PermissionScope.Agency;

    /// <summary>The permissions an agency cannot take away from <paramref name="role"/>.</summary>
    public static IReadOnlySet<string> LockedFor(string role)
        => LockedByRole.TryGetValue(role, out var permissions) ? permissions : EmptySet;

    /// <summary>True when any role the user is in (asked through <paramref name="isInRole"/>) holds <paramref name="permission"/> by default.</summary>
    public static bool IsGranted(string permission, Func<string, bool> isInRole)
        => ByRole.Any(r => r.Value.Contains(permission) && isInRole(r.Key));

    /// <summary>
    /// The roles that hold <paramref name="permission"/> by default, in <see cref="RoleNames.All"/> order: for a jurisdiction
    /// admin's power, the role that holds it without a home agency (<see cref="IsGrantedInJurisdiction"/>).
    /// </summary>
    public static IReadOnlyList<string> RolesWith(string permission)
        => RoleNames.All.Where(r => For(r).Contains(permission)
            || (JurisdictionByRole.TryGetValue(r, out var held) && held.Contains(permission))).ToArray();

    /// <summary>
    /// The jurisdiction admin's powers (roadmap 1.26): held by the Admin role of a user with no agency of their own. Only
    /// a Super user can make such a user (<c>Pages/Super/JurisdictionAdmins.razor</c>; the Users page refuses an agency
    /// admin a user without one of their agencies), so an agency's own Admin never holds them, and no agency can give them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> JurisdictionByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set(Permissions.AgencySetUp),
        };

    /// <summary>
    /// Whether a jurisdiction-level permission (<see cref="Permissions.IsJurisdictionLevel"/>) is held. It follows the
    /// user's own roles and home agency (their <c>agency</c> claim, <see cref="Guid.Empty"/> when they have none), never the
    /// agency they are working in or that agency's version of a role: the Super role's powers by the Super role, a
    /// jurisdiction admin's by an Admin with no home agency who is not a Super user (Super users get no tenant access).
    /// </summary>
    public static bool IsGrantedInJurisdiction(string permission, Guid homeAgencyId, Func<string, bool> isInRole)
    {
        if (!Permissions.IsJurisdictionLevel(permission))
            return false;
        if (For(RoleNames.Super).Contains(permission))
            return isInRole(RoleNames.Super);
        return homeAgencyId == Guid.Empty
            && !isInRole(RoleNames.Super)
            && JurisdictionByRole.Any(r => r.Value.Contains(permission) && isInRole(r.Key));
    }

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    private static IReadOnlySet<string> Set(params string[] permissions) => new HashSet<string>(permissions, StringComparer.Ordinal);
}
