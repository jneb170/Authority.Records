namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>AddRecordOutputLog</c> migrations (1.7). From 1.7 on, printing needs <c>records.print</c>
/// (the name print and the record prints check it from 1.7 PR 4). A role
/// an agency has edited stores its full permission list (<c>AgencyRole.Permissions</c>, space-separated) and never
/// picks up a new default, so every edited role that holds <c>incident.read</c>, <c>arrest.read</c>,
/// <c>case.read</c> or <c>name.read</c> gets <c>records.print</c>: the name print needed only <c>name.read</c>
/// before, and those roles can already print the record pages they read through the browser. The record prints
/// still check the record's own read permission, so no role can print what it cannot read.
/// <c>records.export</c> is a new power and is not added: the agency's administrator grants it on the Roles page.
/// A migration may grant a new permission to stored roles only where it preserves what they can already do
/// (sprint rule book, "Rules added during the sprint"). Not reversed on Down: which roles gained it is in the
/// audit log, not in the schema.
/// </summary>
/// <remarks>
/// Every role changed gets an audit row first (<see cref="SqliteAudit"/>, <see cref="SqlServerAudit"/>), as a
/// change made on the Roles page does (<c>AgencyRolePermissionsChanged</c>), attributed to the system, so the log
/// alone still shows how each role came to hold what it holds. Run the audit statement before the grant: both
/// select the same rows, and after the grant none match.
/// </remarks>
internal static class RecordsPrintGrant
{
    private const string SqliteMatch = """
        "Permissions" IS NOT NULL
          AND (' ' || "Permissions" || ' ') NOT LIKE '% records.print %'
          AND ((' ' || "Permissions" || ' ') LIKE '% incident.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% arrest.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% case.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% name.read %')
        """;

    private const string SqlServerMatch = """
        [Permissions] IS NOT NULL
          AND (N' ' + [Permissions] + N' ') NOT LIKE N'% records.print %'
          AND ((N' ' + [Permissions] + N' ') LIKE N'% incident.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% arrest.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% case.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% name.read %')
        """;

    private const string Message =
        "' changed: added records.print. Printing needs this permission from 1.7; added by the upgrade to every edited role that reads records.'";

    // EF Core stores a Guid in SQLite as upper-case text; build one from 16 random bytes in that form.
    private const string SqliteNewGuid = """
        (SELECT upper(substr(h, 1, 8) || '-' || substr(h, 9, 4) || '-' || substr(h, 13, 4) || '-' || substr(h, 17, 4) || '-' || substr(h, 21, 12))
         FROM (SELECT hex(randomblob(16)) AS h))
        """;

    public const string SqliteAudit = $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload")
        SELECT {{SqliteNewGuid}}, {{SqliteNewGuid}}, 'AgencyRolePermissionsChanged', 'Warning',
               strftime('%Y-%m-%d %H:%M:%f', 'now'), "JurisdictionId", "AgencyId", "Id",
               "Version", 'Role', 'PermissionsChanged', NULL, 'System',
               'Role ' || "RoleName" || {{Message}},
               '{"RoleName":"' || "RoleName" || '","Added":["records.print"],"Removed":[],"Source":"AddRecordOutputLog migration"}'
        FROM "AgencyRoles"
        WHERE {{SqliteMatch}};
        """;

    public const string Sqlite = $$"""
        UPDATE "AgencyRoles"
        SET "Permissions" = "Permissions" || ' records.print'
        WHERE {{SqliteMatch}};
        """;

    public const string SqlServerAudit = $$"""
        INSERT INTO [AuditTrailEntries]
            ([Id], [EventId], [EventType], [Severity], [OccurredOnUtc], [JurisdictionId], [AgencyId], [AggregateId],
             [AggregateVersion], [RecordType], [ActionType], [UserId], [UserDisplayName], [Message], [Payload])
        SELECT NEWID(), NEWID(), N'AgencyRolePermissionsChanged', N'Warning',
               SYSUTCDATETIME(), [JurisdictionId], [AgencyId], [Id],
               [Version], N'Role', N'PermissionsChanged', NULL, N'System',
               N'Role ' + [RoleName] + N{{Message}},
               N'{"RoleName":"' + [RoleName] + N'","Added":["records.print"],"Removed":[],"Source":"AddRecordOutputLog migration"}'
        FROM [AgencyRoles]
        WHERE {{SqlServerMatch}};
        """;

    public const string SqlServer = $$"""
        UPDATE [AgencyRoles]
        SET [Permissions] = [Permissions] + N' records.print'
        WHERE {{SqlServerMatch}};
        """;
}
