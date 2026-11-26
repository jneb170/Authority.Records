namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>AddRecordOutputLog</c> migrations (1.7). Printing now needs <c>records.print</c>. A role
/// an agency has edited stores its full permission list (<c>AgencyRole.Permissions</c>, space-separated) and never
/// picks up a new default, so every edited role that can read the records it prints today gets
/// <c>records.print</c>; the name print needed only <c>name.read</c> before, and nobody should lose it.
/// <c>records.export</c> is a new power and is not added: the agency's administrator grants it on the Roles page.
/// A migration may grant a new permission to stored roles only where it preserves what they can already do
/// (sprint conductor, 2026-11-26). Not reversed on Down: which roles gained it is not recorded.
/// </summary>
internal static class RecordsPrintGrant
{
    public const string Sqlite = """
        UPDATE "AgencyRoles"
        SET "Permissions" = "Permissions" || ' records.print'
        WHERE "Permissions" IS NOT NULL
          AND (' ' || "Permissions" || ' ') NOT LIKE '% records.print %'
          AND ((' ' || "Permissions" || ' ') LIKE '% incident.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% arrest.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% case.read %'
            OR (' ' || "Permissions" || ' ') LIKE '% name.read %');
        """;

    public const string SqlServer = """
        UPDATE [AgencyRoles]
        SET [Permissions] = [Permissions] + N' records.print'
        WHERE [Permissions] IS NOT NULL
          AND (N' ' + [Permissions] + N' ') NOT LIKE N'% records.print %'
          AND ((N' ' + [Permissions] + N' ') LIKE N'% incident.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% arrest.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% case.read %'
            OR (N' ' + [Permissions] + N' ') LIKE N'% name.read %');
        """;
}
