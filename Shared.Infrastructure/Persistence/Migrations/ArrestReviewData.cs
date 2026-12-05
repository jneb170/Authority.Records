namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data steps of the <c>AddArrestReview</c> migration (roadmap 1.1 PR 7, "Arrests" in
/// <c>Documents/specs/1.1-report-approval.md</c>). PostgreSQL only, as the migration set is since the 1.6D cutover. Not
/// reversed on Down: the columns go, and which roles gained the permission is in the audit log.
/// </summary>
internal static class ArrestReviewData
{
    /// <summary>
    /// Every arrest past Draft was opened before arrest review existed, so it is <c>NotRequired</c> and is never re-judged;
    /// drafts keep the column's default, <c>NotSubmitted</c>, so none skips review once an agency turns it on. Arrest
    /// review is off by default, so with the default setting neither value changes anything an arrest can do.
    /// </summary>
    /// <remarks>The arrest's status is stored as its number (<c>RecordStatus.Draft</c> = 0).</remarks>
    public const string ExistingArrests = """
        UPDATE "Arrests" SET "ReviewStatus" = 'NotRequired' WHERE "Status" <> 0;
        """;

    /// <summary>The permission, as <c>Permissions.ArrestApprove</c> names it. A migration does not follow a later rename.</summary>
    public const string Permission = "arrest.approve";

    // A role an agency has edited stores its full permission list (AgencyRole.Permissions, space-separated) and never
    // picks up a permission later added to its default. The specification's "Authorization and permissions" says PR 7
    // grants arrest.approve to every edited role that holds arrest.delete, as PR 2 granted incident.approve to every edited
    // role holding incident.reopen: those are the roles whose defaults (Supervisor, Admin) gain it, and without it an
    // agency whose Admin role was edited could give it to nobody (nobody grants what they do not hold, 1.3 D37). A
    // permission name is matched whole: the list is padded with the separator on both sides, and the list with the
    // permission must still fit the column (4000).
    private const string Match = """
        "IsDeleted" = false
          AND "Permissions" IS NOT NULL
          AND length("Permissions") <= 3985
          AND (' ' || "Permissions" || ' ') LIKE '% arrest.delete %'
          AND (' ' || "Permissions" || ' ') NOT LIKE '% arrest.approve %'
        """;

    /// <summary>
    /// One audit row per role changed, shaped as a change made on the Roles page is (<c>AgencyRolePermissionsChanged</c>),
    /// attributed to the system. Run before <see cref="Grant"/>: both select the same rows, and after the grant none match,
    /// so running the pair again changes nothing. A fresh database has no stored roles, so neither writes a row there.
    /// </summary>
    public const string Audit = $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload",
             "Category", "Outcome", "Source")
        SELECT gen_random_uuid(), gen_random_uuid(), 'AgencyRolePermissionsChanged', 'Warning',
               now(), "JurisdictionId", "AgencyId", "Id",
               "Version", 'Role', 'PermissionsChanged', NULL, 'System',
               'Role ' || "RoleName" || ' changed: added arrest.approve. Arrest reports can be reviewed from this upgrade (off '
                   || 'until the agency turns it on); added to an edited role that deletes arrests, as the Supervisor and Admin defaults hold it.',
               '{"RoleName":"' || "RoleName" || '","Added":["arrest.approve"],"Removed":[],"Source":"AddArrestReview migration"}',
               'Change', 'Succeeded', 'System'
        FROM "AgencyRoles"
        WHERE {{Match}};
        """;

    /// <summary>Adds the permission, keeping the list sorted (ordinal, as the application stores it).</summary>
    public const string Grant = $$"""
        UPDATE "AgencyRoles"
        SET "Permissions" = array_to_string(ARRAY(
                SELECT DISTINCT n COLLATE "C" FROM unnest(string_to_array("Permissions" || ' arrest.approve', ' ')) AS n
                WHERE n <> ''
                ORDER BY 1), ' ')
        WHERE {{Match}};
        """;
}
