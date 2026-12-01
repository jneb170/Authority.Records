namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>GrantNewPermissionsToEditedRoles</c> migration (roadmap 1.21, PR 4; the owner's approval of
/// 1 December 2026, <c>Documents/demo-prep-2026-12.md</c>, Brief R, "PR 4 only"). A role an agency has edited stores its
/// full permission list (<c>AgencyRole.Permissions</c>, space-separated) and never picks up a permission later added to
/// its default. Nobody gives a role, or resets the sign-in of a user who holds one, unless they hold every permission the
/// role grants (1.3 D37, restricted-access permissions excepted), and nobody adds to a role a permission they do not
/// hold. So once a default role gained a permission that an edited Admin role lacks (<c>reports.run</c> from 1.21 PR 2,
/// and every permission added to the defaults since roles became editable), that agency's administrator could no longer
/// give that role, reset the sign-in of its users, or add the permission to their own role (the specification's Review,
/// "PR 2", item 9).
/// <para>
/// So, once:
/// <list type="bullet">
/// <item>an edited Admin role gets each of <see cref="AdminPermissions"/> it lacks: the permissions the Admin default
/// gained after roles became editable (#208, 25 November 2026), none of them restricted access;</item>
/// <item>an edited Command role gets <c>reports.public</c> if it lacks it: a restricted-access permission that only Command
/// holds by default, so an agency whose Command role was edited had nobody who held it or could give it.</item>
/// </list>
/// It adds only what the role's default holds and never removes a permission. A permission the agency took off the role
/// itself is not given back: one that was in the Admin default before roles became editable and is missing from an edited
/// role, and one whose removal from that role the audit trail records (its <c>AgencyRolePermissionsChanged</c> row names
/// it among <c>Removed</c>).
/// A role reset to its default (<c>Permissions</c> null) follows the default already, and a deleted role is left alone.
/// This step overrides the specification's D28 ("no data migration") for this one step, as the owner approved.
/// </para>
/// <para>Not reversed on Down: which roles gained what is in the audit log, not in the schema.</para>
/// </summary>
/// <remarks>
/// Every role changed gets an audit row first (<see cref="Audit"/>), shaped as a change made on the Roles page is
/// (<c>AgencyRolePermissionsChanged</c>, naming what was added), attributed to the system. Both statements select the
/// same roles and permissions, and after the grant none match, so running the pair again changes nothing. The list stays
/// sorted (ordinal, as the application stores it). A fresh database has no stored roles, so neither statement writes a
/// row there. PostgreSQL only, as the migration set is since the 1.6D cutover.
/// </remarks>
internal static class EditedRoleGrant
{
    /// <summary>
    /// The permissions the Admin default gained after roles became editable, as <c>Permissions</c> names them. A migration
    /// does not follow a later rename, and a permission added to the default after this step needs a step of its own.
    /// </summary>
    public static readonly IReadOnlyList<string> AdminPermissions =
    [
        "admin.org", "incident.approve", "incident.clear", "nibrs.report", "property.delete", "property.read", "property.write",
        "protection-order.delete", "protection-order.read", "protection-order.serve", "protection-order.write", "records.export",
        "records.print", "records.pseudonym", "release.read", "release.write", "reports.build", "reports.run", "vehicle.delete",
        "vehicle.read", "vehicle.supervise", "vehicle.write", "warrant.delete", "warrant.read", "warrant.recall", "warrant.serve",
        "warrant.validate", "warrant.write",
    ];

    /// <summary>The permission an edited Command role gets, as <c>Permissions.ReportsPublic</c> names it.</summary>
    public const string CommandPermission = "reports.public";

    // The pairs of role and permission, as two arrays unnested side by side (no VALUES list: MigrationSetModelTests reads a
    // VALUES in an INSERT as rows a migration would write into a new database).
    private static IEnumerable<(string Role, string Permission)> Pairs =>
        AdminPermissions.Select(p => ("Admin", p)).Append(("Command", CommandPermission));

    private static string Roles => string.Join(", ", Pairs.Select(p => $"'{p.Role}'"));
    private static string Names => string.Join(", ", Pairs.Select(p => $"'{p.Permission}'"));

    // Each edited role with the permissions it lacks: matched whole, the stored list padded with the separator on both
    // sides. Only where the list with them still fits the column (4000).
    private static string Missing => $$"""
        (SELECT r."Id",
                string_agg(p.name, ' ' ORDER BY p.name COLLATE "C") AS added,
                string_agg('"' || p.name || '"', ',' ORDER BY p.name COLLATE "C") AS added_json
         FROM "AgencyRoles" AS r
         JOIN unnest(
                ARRAY[{{Roles}}],
                ARRAY[{{Names}}]) AS p(role, name) ON p.role = r."RoleName"
         WHERE r."IsDeleted" = false
           AND r."Permissions" IS NOT NULL
           AND (' ' || r."Permissions" || ' ') NOT LIKE ('% ' || p.name || ' %')
           -- Never one the agency took off this role on its Roles page: the change's audit row names it among "Removed".
           AND NOT EXISTS (
                SELECT 1 FROM "AuditTrailEntries" AS a
                WHERE a."AggregateId" = r."Id"
                  AND a."EventType" = 'AgencyRolePermissionsChanged'
                  AND strpos(coalesce(substring(a."Payload" from '"Removed":\[[^\]]*\]'), ''), '"' || p.name || '"') > 0)
         GROUP BY r."Id")
        """;

    private const string Fits = """length(r."Permissions") + 1 + length(m.added) <= 4000""";

    public static string Audit => $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload",
             "Category", "Outcome", "Source")
        SELECT gen_random_uuid(), gen_random_uuid(), 'AgencyRolePermissionsChanged', 'Warning',
               now(), r."JurisdictionId", r."AgencyId", r."Id",
               r."Version", 'Role', 'PermissionsChanged', NULL, 'System',
               -- As the Roles page words a change, cut to the column (512) with an ellipsis as the application cuts it; the
               -- payload holds the whole list and why.
               CASE WHEN length(m.message) <= 512 THEN m.message ELSE left(m.message, 511) || '…' END,
               '{"RoleName":"' || r."RoleName" || '","Added":[' || m.added_json || '],"Removed":[],"Source":"GrantNewPermissionsToEditedRoles migration",'
                   || '"Reason":"Added by the upgrade to an edited role whose default gained them after roles became editable, so the '
                   || 'agency can still give every role and reset its users'' sign-in."}',
               'Change', 'Succeeded', 'System'
        FROM "AgencyRoles" AS r
        JOIN (SELECT missing.*, 'Role ' || roles."RoleName" || ' changed: added ' || replace(missing.added, ' ', ', ') || '.' AS message
              FROM {{Missing}} AS missing
              JOIN "AgencyRoles" AS roles ON roles."Id" = missing."Id") AS m ON m."Id" = r."Id"
        WHERE {{Fits}};
        """;

    public static string Grant => $$"""
        UPDATE "AgencyRoles" AS r
        SET "Permissions" = array_to_string(ARRAY(
                SELECT DISTINCT n COLLATE "C" FROM unnest(string_to_array(r."Permissions" || ' ' || m.added, ' ')) AS n
                WHERE n <> ''
                ORDER BY 1), ' ')
        FROM {{Missing}} AS m
        WHERE m."Id" = r."Id" AND {{Fits}};
        """;
}
