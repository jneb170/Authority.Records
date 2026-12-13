namespace Modules.Records.Application.Abstractions;

public static partial class RolePermissions
{
    // Frozen (roadmap 1.3R PR 3a, R9): each default role's grants exactly as the release that made roles data shipped them,
    // as stored (a permission at agency scope, `permission@scope` narrower). A role row saved before that release records no
    // `DefaultsSeen`, so it is read against these: what its default has gained since is what it has not seen. Never edited:
    // written out here rather than built from the arrays in RolePermissions.cs, which keep changing, as `Legacy` is.
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> AsOfRoleEditorByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set(
                "admin.agencies", "admin.charges", "admin.code-tables", "admin.config", "admin.maintenance",
                "admin.name-index", "admin.org", "admin.picklists", "admin.roles", "admin.users", "arrest.approve",
                "arrest.delete", "arrest.read", "arrest.write", "audit.manage", "audit.read", "case.read",
                "case.supervise", "case.work", "charge.read", "charge.seed", "citation.delete", "citation.read",
                "citation.write", "config.read", "evidence.audit", "evidence.intake", "evidence.manage",
                "evidence.read", "incident.approve", "incident.archive", "incident.clear", "incident.delete",
                "incident.read", "incident.reopen", "incident.void", "incident.write", "location.delete",
                "location.read", "location.write", "name.delete", "name.merge", "name.read", "name.write",
                "nibrs.report", "picklist.read", "property.delete", "property.read", "property.write",
                "protection-order.delete", "protection-order.read", "protection-order.serve", "protection-order.write",
                "records.delete", "records.export", "records.print", "records.pseudonym", "records.read",
                "records.route", "records.write", "release.read", "release.write", "reports.build", "reports.run",
                "vehicle.delete", "vehicle.read", "vehicle.supervise", "vehicle.write", "warrant.delete",
                "warrant.read", "warrant.recall", "warrant.serve", "warrant.validate", "warrant.write"),
            [RoleNames.Command] = Set(
                "arrest.read", "audit.read", "case.read", "charge.read", "citation.read", "config.read",
                "evidence.approve-disposition", "evidence.audit", "evidence.hold", "evidence.read", "incident.read",
                "location.read", "name.read", "picklist.read", "property.read", "protection-order.read",
                "records.export", "records.print", "records.read", "release.read", "reports.build", "reports.officer",
                "reports.public", "reports.run", "restricted.internal", "restricted.juvenile", "restricted.sensitive",
                "vehicle.read", "warrant.read"),
            [RoleNames.Supervisor] = Set(
                "admin.picklists", "arrest.approve@unit", "arrest.delete@unit", "arrest.read", "arrest.write@unit",
                "case.read", "case.work@assigned", "charge.read", "charge.seed", "citation.delete@unit",
                "citation.read", "citation.write@unit", "config.read", "evidence.approve-disposition", "evidence.hold",
                "evidence.intake", "evidence.read", "incident.approve@unit", "incident.archive@unit",
                "incident.clear@unit", "incident.delete@unit", "incident.read", "incident.reopen@unit",
                "incident.void@unit", "incident.write@unit", "location.delete", "location.read", "location.write",
                "name.delete", "name.merge", "name.read", "name.write", "nibrs.report", "picklist.read",
                "property.delete", "property.read", "property.write", "protection-order.delete",
                "protection-order.read", "protection-order.serve", "protection-order.write", "record.restrict@unit",
                "records.delete@unit", "records.export", "records.print", "records.pseudonym", "records.read",
                "records.route@unit", "records.write", "release.read", "release.write", "reports.build",
                "reports.officer", "reports.run", "restricted.juvenile@unit", "restricted.sensitive@unit",
                "vehicle.delete", "vehicle.read", "vehicle.supervise", "vehicle.write", "warrant.delete",
                "warrant.read", "warrant.recall", "warrant.serve", "warrant.validate", "warrant.write"),
            [RoleNames.Officer] = Set(
                "arrest.read", "arrest.write@own", "case.read", "case.work@assigned", "charge.read", "citation.read",
                "citation.write@own", "config.read", "evidence.intake", "evidence.read@own", "incident.read",
                "incident.write@own", "location.read", "location.write", "name.read", "name.write", "picklist.read",
                "property.read", "property.write", "protection-order.read", "protection-order.serve", "records.print",
                "records.read", "records.write", "reports.run", "vehicle.read", "vehicle.write", "warrant.read",
                "warrant.serve"),
            [RoleNames.Investigator] = Set(
                "arrest.read", "arrest.write@assigned", "case.read", "case.work@assigned", "charge.read",
                "citation.read", "citation.write@assigned", "config.read", "evidence.intake", "evidence.read",
                "incident.read", "incident.write@assigned", "location.read", "location.write", "name.read",
                "name.write", "picklist.read", "property.read", "property.write", "protection-order.read",
                "protection-order.serve", "records.print", "records.pseudonym", "records.read", "records.write",
                "reports.run", "vehicle.read", "vehicle.write", "warrant.read", "warrant.serve"),
            [RoleNames.InvestigationsSupervisor] = Set(
                "arrest.read", "case.read", "case.supervise@unit", "case.work@unit", "charge.read", "citation.read",
                "config.read", "evidence.intake", "evidence.read", "incident.read", "location.read", "location.write",
                "name.read", "name.write", "picklist.read", "property.read", "property.write", "protection-order.read",
                "protection-order.serve", "records.print", "records.pseudonym", "records.read", "records.write",
                "reports.run", "restricted.juvenile@unit", "vehicle.read", "vehicle.write", "warrant.read",
                "warrant.serve"),
            [RoleNames.Dispatcher] = Set(
                "charge.read", "config.read", "location.read", "name.read", "picklist.read", "property.read",
                "protection-order.read", "records.print", "records.read", "vehicle.read", "warrant.read",
                "warrant.recall"),
            [RoleNames.Records] = Set(
                "arrest.read", "arrest.write", "case.read", "charge.read", "citation.read", "citation.write",
                "config.read", "court-order.carry-out", "court-order.confirm", "court-order.read", "court-order.write",
                "evidence.intake", "evidence.read", "incident.clear", "incident.read", "incident.write",
                "location.read", "location.write", "name.merge", "name.read", "name.write", "nibrs.report",
                "nibrs.submit", "picklist.read", "property.read", "property.write", "protection-order.confidential",
                "protection-order.read", "protection-order.serve", "protection-order.write", "records.export",
                "records.print", "records.pseudonym", "records.read", "records.route", "records.write", "release.issue",
                "release.prepare", "release.read", "release.write", "reports.build", "reports.run",
                "restricted.juvenile", "vehicle.read", "vehicle.supervise", "vehicle.write", "warrant.confidential",
                "warrant.read", "warrant.recall", "warrant.serve", "warrant.validate", "warrant.write"),
            [RoleNames.RecordsSupervisor] = Set(
                "arrest.delete", "arrest.read", "arrest.write", "case.read", "charge.read", "citation.delete",
                "citation.read", "citation.write", "config.read", "court-order.carry-out", "court-order.confirm",
                "court-order.read", "court-order.write", "evidence.approve-disposition", "evidence.hold",
                "evidence.intake", "evidence.read", "incident.clear", "incident.delete", "incident.read",
                "incident.write", "location.read", "location.write", "name.merge", "name.read", "name.write",
                "nibrs.report", "nibrs.submit", "picklist.read", "property.read", "property.write",
                "protection-order.confidential", "protection-order.read", "protection-order.serve",
                "protection-order.write", "records.export", "records.print", "records.pseudonym", "records.read",
                "records.route", "records.write", "release.issue", "release.prepare", "release.read", "release.write",
                "reports.build", "reports.run", "restricted.internal", "restricted.juvenile", "restricted.sensitive",
                "vehicle.read", "vehicle.supervise", "vehicle.write", "warrant.confidential", "warrant.read",
                "warrant.recall", "warrant.serve", "warrant.validate", "warrant.write"),
            [RoleNames.EvidenceTechnician] = Set(
                "arrest.read", "case.read", "charge.read", "citation.read", "config.read", "evidence.custody",
                "evidence.intake", "evidence.manage", "evidence.read", "incident.read", "location.read", "name.read",
                "picklist.read", "property.read", "protection-order.read", "records.print", "records.read",
                "reports.run", "vehicle.read", "warrant.read"),
            [RoleNames.InternalAffairs] = Set(
                "arrest.read", "case.read", "charge.read", "citation.read", "config.read", "incident.read",
                "incident.write@own", "location.read", "name.read", "picklist.read", "property.read",
                "protection-order.read", "record.restrict", "records.print", "records.read", "records.write",
                "reports.run", "restricted.internal", "restricted.sensitive", "vehicle.read", "warrant.read"),
            [RoleNames.Analyst] = Set(
                "arrest.read", "case.read", "charge.read", "citation.read", "config.read", "incident.read",
                "location.read", "name.read", "picklist.read", "property.read", "protection-order.read",
                "records.export", "records.print", "records.read", "reports.build", "reports.run", "vehicle.read",
                "warrant.read"),
            [RoleNames.Auditor] = Set(
                "audit.read", "config.read", "evidence.audit", "evidence.read", "picklist.read"),
        };

    /// <summary>
    /// The grants <paramref name="role"/> held by default when roles became data (roadmap 1.3R PR 3a, R9), as stored: what a
    /// row saved before then, which records no <c>DefaultsSeen</c>, was saved against. Empty for a key that was not a default
    /// role then.
    /// </summary>
    public static IReadOnlySet<string> AsOfRoleEditor(string role)
        => AsOfRoleEditorByRole.TryGetValue(role, out var grants) ? grants : EmptySet;
}
