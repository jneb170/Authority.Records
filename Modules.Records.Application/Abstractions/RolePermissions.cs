namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Which permissions each of today's roles holds (roadmap 1.3, migration step 2). This reproduces exactly the
/// access the role lists on each request gave before permissions existed; <c>RequestPermissionBaselineTests</c>
/// proves it against a recorded baseline. A later step stores these bundles per agency as editable data
/// seeded from this map, so this is also the default role set.
/// </summary>
public static class RolePermissions
{
    private static readonly string[] Reads =
    [
        Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.NameRead,
        Permissions.LocationRead, Permissions.RecordsRead, Permissions.CaseRead, Permissions.ChargeRead,
        Permissions.PicklistRead, Permissions.ConfigRead,
    ];

    private static readonly string[] Writes =
    [
        Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite, Permissions.NameWrite,
        Permissions.LocationWrite, Permissions.RecordsWrite,
    ];

    /// <summary>Supervisory acts on records and the agency set-up supervisors share with administrators.</summary>
    private static readonly string[] Supervision =
    [
        Permissions.IncidentDelete, Permissions.IncidentReopen, Permissions.IncidentArchive, Permissions.IncidentVoid,
        Permissions.ArrestDelete, Permissions.CitationDelete, Permissions.NameDelete, Permissions.LocationDelete,
        Permissions.RecordsDelete, Permissions.CaseSupervise, Permissions.ChargeSeed, Permissions.AdminPicklists,
        Permissions.DemoTestData,
    ];

    private static readonly string[] Administration =
    [
        Permissions.AdminCharges, Permissions.AdminCodeTables, Permissions.AdminConfig, Permissions.AdminNameIndex,
        Permissions.AdminMaintenance, Permissions.AdminUsers, Permissions.AdminAgencies, Permissions.AuditRead,
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Super] = Set(Permissions.SuperAuditRead, Permissions.SuperJurisdictions),
            [RoleNames.Admin] = Set([.. Reads, .. Writes, .. Supervision, .. Administration, Permissions.NameMerge, Permissions.CaseWork]),
            [RoleNames.Supervisor] = Set([.. Reads, .. Writes, .. Supervision, Permissions.NameMerge, Permissions.CaseWork]),
            [RoleNames.Officer] = Set([.. Reads, .. Writes, Permissions.CaseWork]),
            [RoleNames.Investigator] = Set([.. Reads, .. Writes, Permissions.CaseWork]),
            [RoleNames.Records] = Set([.. Reads, .. Writes, Permissions.NameMerge]),
            [RoleNames.Dispatcher] = Set(Reads),
        };

    /// <summary>The permissions <paramref name="role"/> holds; none for an unknown role.</summary>
    public static IReadOnlySet<string> For(string role)
        => ByRole.TryGetValue(role, out var permissions) ? permissions : EmptySet;

    /// <summary>True when any role the user is in (asked through <paramref name="isInRole"/>) holds <paramref name="permission"/>.</summary>
    public static bool IsGranted(string permission, Func<string, bool> isInRole)
        => ByRole.Any(r => r.Value.Contains(permission) && isInRole(r.Key));

    /// <summary>The roles that hold <paramref name="permission"/>, in <see cref="RoleNames.All"/> order.</summary>
    public static IReadOnlyList<string> RolesWith(string permission)
        => RoleNames.All.Where(r => For(r).Contains(permission)).ToArray();

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    private static IReadOnlySet<string> Set(params string[] permissions) => new HashSet<string>(permissions, StringComparer.Ordinal);
}
