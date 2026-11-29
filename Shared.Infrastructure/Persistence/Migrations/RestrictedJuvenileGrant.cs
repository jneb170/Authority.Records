namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>AddRecordRestrictions</c> migration (roadmap 1.3, PR 4b). From this migration on, a record
/// with a juvenile subject is seen only by a holder of <c>restricted.juvenile</c> or by someone who took part in it. The
/// default Command, Supervisor and Records roles hold the permission. A role an agency has edited stores its full
/// permission list (<c>AgencyRole.Permissions</c>, space-separated) and never picks up a new default, so an edited
/// Command, Supervisor or Records role would lose sight of juvenile records, and nobody in that agency could give it
/// back: the administrator does not hold the permission, and nobody grants what they do not hold (D37). So each such
/// role that already reads incidents, arrests or citations gets it, as its default does.
/// <para>
/// Nothing else is granted (sprint rule book, "A new permission and roles an agency has edited": only where it keeps what
/// a role can already do). Not to any other edited role: officers, investigators, dispatchers and analysts lose sight
/// of juvenile records they took no part in, which is the law (Texas Family Code 58.008), and a role edited to read no
/// record type had none to lose. Not <c>restricted.sensitive</c>: no record is Sensitive before PR 4c, so it keeps
/// nothing. A role reset to its default (<c>Permissions</c> null) follows the default already.
/// </para>
/// <para>
/// A migration that changes stored roles is the owner's to approve: asked through the run's conductor on 2026-11-29, who
/// relayed the owner's yes. Not reversed on Down: which roles gained it is in the audit log, not in the schema.
/// </para>
/// </summary>
/// <remarks>
/// Every role changed gets an audit row first (<see cref="Audit"/>), shaped as a change made on the Roles page is
/// (<c>AgencyRolePermissionsChanged</c>), attributed to the system, so the log alone still shows how each role came to
/// hold what it holds. Run the audit statement before the grant: both select the same rows, and after the grant none
/// match, so running the pair again changes nothing. A fresh database has no stored roles, so neither statement writes
/// a row there. PostgreSQL only, as the migration set is since the 1.6D cutover.
/// </remarks>
internal static class RestrictedJuvenileGrant
{
    /// <summary>The permission, as <c>Permissions.RestrictedJuvenile</c> names it. A migration does not follow a later rename.</summary>
    public const string Permission = "restricted.juvenile";

    // A permission name is matched whole: the list is padded with the separator on both sides. Twenty characters and
    // the separator must still fit the column (4000).
    private const string Match = """
        "IsDeleted" = false
          AND "RoleName" IN ('Command', 'Supervisor', 'Records')
          AND "Permissions" IS NOT NULL
          AND length("Permissions") <= 3979
          AND (' ' || "Permissions" || ' ') NOT LIKE '% restricted.juvenile %'
          AND ((' ' || "Permissions" || ' ') LIKE '% incident.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% arrest.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% citation.read %')
        """;

    public const string Audit = $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload",
             "Category", "Outcome", "Source")
        SELECT gen_random_uuid(), gen_random_uuid(), 'AgencyRolePermissionsChanged', 'Warning',
               now(), "JurisdictionId", "AgencyId", "Id",
               "Version", 'Role', 'PermissionsChanged', NULL, 'System',
               'Role ' || "RoleName" || ' changed: added restricted.juvenile. Juvenile records are restricted from this upgrade; '
                   || 'added to an edited Command, Supervisor or Records role that reads records, as their defaults hold it.',
               '{"RoleName":"' || "RoleName" || '","Added":["restricted.juvenile"],"Removed":[],"Source":"AddRecordRestrictions migration"}',
               'Change', 'Succeeded', 'System'
        FROM "AgencyRoles"
        WHERE {{Match}};
        """;

    public const string Grant = $$"""
        UPDATE "AgencyRoles"
        SET "Permissions" = "Permissions" || ' restricted.juvenile'
        WHERE {{Match}};
        """;
}
