namespace Modules.Records.Application.Abstractions;

public static partial class RolePermissions
{
    // Frozen (1.3 PR 6, D26): the eight roles' defaults exactly as they stood just before the default role set, every grant
    // agency-wide (no default was narrower before PR 6), including 1.3 PR 4's interim restricted permissions and what other
    // tracks had added by then. Never edited: a permission later added to a default reaches a legacy role through that
    // default, which a legacy role holds as well. Written out here rather than built from the arrays above, which keep
    // changing.
    private static readonly string[] LegacyReads =
    [
        "incident.read", "arrest.read", "citation.read", "name.read", "location.read", "property.read", "vehicle.read",
        "protection-order.read", "warrant.read", "records.read", "case.read", "charge.read", "picklist.read", "config.read",
        "records.print",
    ];

    private static readonly string[] LegacyWrites =
    [
        "incident.write", "arrest.write", "citation.write", "name.write", "location.write", "property.write", "vehicle.write",
        "protection-order.serve", "warrant.serve", "records.write",
    ];

    private static readonly string[] LegacySupervision =
    [
        "incident.delete", "incident.reopen", "incident.archive", "incident.void", "incident.approve", "incident.clear",
        "nibrs.report", "arrest.delete", "arrest.approve", "citation.delete", "name.delete", "location.delete", "property.delete",
        "vehicle.delete", "vehicle.supervise", "protection-order.delete", "warrant.delete", "records.delete", "case.supervise",
        "charge.seed", "admin.picklists", "demo.test-data", "records.route",
    ];

    private static readonly string[] LegacyWarrantDesk = ["warrant.write", "warrant.recall", "warrant.validate"];

    private static readonly string[] LegacyReportBuilding = ["reports.run", "reports.build"];

    private static readonly string[] LegacyAdministration =
    [
        "admin.charges", "admin.code-tables", "admin.config", "admin.name-index", "admin.maintenance", "admin.users",
        "admin.agencies", "admin.roles", "admin.org", "audit.read", "audit.manage",
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> LegacyByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set([.. LegacyReads, .. LegacyWrites, .. LegacySupervision, .. LegacyAdministration, "name.merge", "case.work",
                "records.export", "protection-order.write", .. LegacyWarrantDesk, "records.pseudonym", "release.read", "release.write",
                .. LegacyReportBuilding]),
            [RoleNames.Command] = Set([.. LegacyReads, "audit.read", "records.export", "release.read", "restricted.juvenile",
                "restricted.sensitive", "restricted.internal", .. LegacyReportBuilding, "reports.officer", "reports.public"]),
            [RoleNames.Supervisor] = Set([.. LegacyReads, .. LegacyWrites, .. LegacySupervision, "name.merge", "case.work", "records.export",
                "protection-order.write", .. LegacyWarrantDesk, "records.pseudonym", "release.read", "release.write",
                "restricted.juvenile", "restricted.sensitive", "record.restrict", .. LegacyReportBuilding, "reports.officer"]),
            [RoleNames.Officer] = Set([.. LegacyReads, .. LegacyWrites, "case.work", "reports.run"]),
            [RoleNames.Investigator] = Set([.. LegacyReads, .. LegacyWrites, "case.work", "records.pseudonym", "reports.run"]),
            [RoleNames.Records] = Set([.. LegacyReads, .. LegacyWrites, "name.merge", "incident.clear", "nibrs.report", "records.export",
                "records.route", "vehicle.supervise", "protection-order.write", "protection-order.confidential", .. LegacyWarrantDesk,
                "warrant.confidential", "records.pseudonym", "release.read", "release.write", "release.prepare", "release.issue",
                "restricted.juvenile", "court-order.read", "court-order.write", "court-order.confirm", "court-order.carry-out",
                .. LegacyReportBuilding]),
            [RoleNames.Dispatcher] = Set([.. LegacyReads, "warrant.recall"]),
            [RoleNames.Analyst] = Set([.. LegacyReads, "records.export", .. LegacyReportBuilding]),
        };

    /// <summary>The frozen sets above less the permissions retired since (<see cref="Permissions.Retired"/>), which nobody holds.</summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> LegacyHeld =
        LegacyByRole.ToDictionary(
            r => r.Key,
            r => (IReadOnlySet<string>)r.Value.Where(p => !Permissions.Retired.Contains(p)).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>
    /// What <paramref name="role"/> held by default just before the default role set (roadmap 1.3 PR 6, D26), every grant
    /// agency-wide: a role an agency with data kept on its legacy basis holds this together with its current default, so
    /// nobody's access in an existing agency shrinks. Empty for a role that did not exist then (<see cref="RoleNames.BeforeDefaultRoleSet"/>).
    /// A permission retired since (<see cref="Permissions.Retired"/>: <c>demo.test-data</c>, classic A3b) is left out, so a
    /// legacy role saved as it stands keeps its basis rather than recording the removal of a permission nobody holds.
    /// </summary>
    public static IReadOnlySet<string> Legacy(string role)
        => LegacyHeld.TryGetValue(role, out var permissions) ? permissions : EmptySet;
}
