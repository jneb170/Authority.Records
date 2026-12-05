namespace Shared.Infrastructure.Persistence.Migrations;

/// <summary>
/// The data step of the <c>SwitchOffRetiredVehicleRoles</c> migration (roadmap 1.9, D24; queued fix Q3 of
/// <c>Documents/core-wrapup-2026-12.md</c>, from the owner's decisions of 4 December 2026). Since 1.9 PR 4 (#490) a
/// stolen or recovered vehicle is recorded once, as property naming the vehicle: Stolen and Recovered left the
/// <c>VehicleInvolvementRole</c> defaults, and the server refuses either value as a vehicle role
/// (<c>VehicleInvolvementRoles</c>), whatever the item's label. The items an agency was seeded before that stayed
/// switched on, so its users were offered two roles the server refuses. This step switches them off, once.
/// <para>
/// An item is switched off when all of these hold:
/// <list type="bullet">
/// <item>it is in the <c>VehicleInvolvementRole</c> picklist, switched on and not deleted (an item the agency already
/// switched off is left as it is, and gets no audit row);</item>
/// <item>its value is one the server refuses: <c>Stolen</c> or <c>Recovered</c>, in any letter case and with surrounding
/// white space, so an item an administrator added by hand with that value is included;</item>
/// <item>its label is still the role's own name: the same word as the value, in any letter case and with surrounding
/// white space, as the defaults seeded it ("Stolen", "Recovered").</item>
/// </list>
/// An item whose label was changed is taken as renamed for the agency's own use and left on. The value of an item is
/// fixed, so a new label is the only change an agency can make that says what it uses the item for (its order and
/// whether it is on say nothing of that):
/// no record can tell, since the server refuses both values on every vehicle whatever the label, and no vehicle
/// involvement existed before #490. A new label that still mentions the loss ("Stolen Vehicle") is left on too: it may
/// mean something else ("Stolen Plates"), and a label cannot be read for its meaning. Such an item stays refused
/// whenever it is chosen, with the message that points to property, and the agency can switch it off on the Picklists
/// page.
/// </para>
/// <para>
/// Only switched off, never deleted: <c>IsActive</c> becomes false, and the item keeps its value, label and order, so
/// the agency can see it and switch it back on. The step moves the item's <c>Version</c> and concurrency token as a
/// change on the Picklists page does; <c>ModifiedAt</c> and <c>ModifiedBy</c> are left as they are (the audit row records
/// this change, as <c>PrintSectionsAsExclusionsStep</c> leaves them). Not reversed on Down: which items were switched
/// off is in the audit log, and a rollback restores the database snapshot taken before the deploy. The previous image,
/// still able to run after this migration, refuses both values too and reads an inactive item as the Picklists page
/// leaves it.
/// </para>
/// </summary>
/// <remarks>
/// Every item switched off gets an audit row first (<see cref="Audit"/>), shaped as a change made on the Picklists page
/// is (<c>PicklistItemDeactivated</c>, the item's next version, the page's message), attributed to the system, in the
/// item's agency, so the log alone shows how each item came to be off. Both statements select the same rows, and after
/// <see cref="SwitchOff"/> none match, so running the pair again changes nothing. A fresh database has no stored items
/// when migrations run (the seeder adds the defaults afterwards, and they no longer hold either role), so neither
/// statement writes a row there.
/// <para>
/// The SQL matches a value as <c>VehicleInvolvementRoles.IsPropertyLoss</c> does, except that it trims ASCII white space
/// only and folds ASCII letters only (<c>lower</c> under the "C" collation), where .NET's <c>Trim</c> and
/// <c>OrdinalIgnoreCase</c> also take other Unicode characters. So an item the SQL switches off is one the server
/// refuses; one spelt with other characters, if any exists, stays on and stays refused. The picklist type and values are
/// written out: a migration does not follow a later rename (<c>RetiredVehicleRolesOffTests</c> ties them to the code
/// today). PostgreSQL only, as the migration set is since the 1.6D cutover.
/// </para>
/// </remarks>
internal static class RetiredVehicleRolesOff
{
    /// <summary>The picklist, as <c>PicklistTypes.VehicleInvolvementRole</c> names it.</summary>
    public const string PicklistType = "VehicleInvolvementRole";

    /// <summary>The retired roles, lower case, as <c>VehicleInvolvementRoles.PropertyLossRoles</c> holds them.</summary>
    public static readonly IReadOnlyList<string> Values = ["stolen", "recovered"];

    // ASCII white space: space, tab, line feed, vertical tab, form feed, carriage return.
    private const string Space = @"E' \t\n\x0B\f\r'";

    private const string Match = $$"""
        "PicklistType" = 'VehicleInvolvementRole'
          AND "IsDeleted" = false
          AND "IsActive" = true
          AND lower(btrim("Value", {{Space}}) COLLATE "C") IN ('stolen', 'recovered')
          -- Still named as seeded: a label changed to anything else is the agency's own, and is left on.
          AND lower(btrim("Label", {{Space}}) COLLATE "C") = lower(btrim("Value", {{Space}}) COLLATE "C")
        """;

    /// <summary>One audit row per item switched off, written before <see cref="SwitchOff"/>.</summary>
    public const string Audit = $$"""
        INSERT INTO "AuditTrailEntries"
            ("Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateId",
             "AggregateVersion", "RecordType", "ActionType", "UserId", "UserDisplayName", "Message", "Payload",
             "Category", "Outcome", "Source")
        SELECT gen_random_uuid(), gen_random_uuid(), 'PicklistItemDeactivated', 'Warning',
               now(), i."JurisdictionId", i."AgencyId", i."Id",
               i."Version" + 1, 'Picklist', 'Deactivated', NULL, 'System',
               -- As the Picklists page words it, then why. The longest value (100) and label (200) the columns hold make it
               -- 509 characters, within the column (512), so it is never cut.
               i.message,
               json_build_object(
                   'PicklistItemId', i."Id", 'PicklistType', i."PicklistType", 'Value', i."Value", 'Label', i."Label",
                   'Source', 'SwitchOffRetiredVehicleRoles migration',
                   'Reason', 'Switched off by the upgrade: a stolen or recovered vehicle is recorded as property naming the vehicle '
                       || '(roadmap 1.9, D24), and a vehicle role with this value is refused.')::text,
               'Change', 'Succeeded', 'System'
        FROM (
            SELECT p.*,
                   'Picklist ' || p."PicklistType" || ': item "' || p."Value" || '" ("' || p."Label" || '") switched off. '
                       || 'Switched off by the upgrade: a stolen or recovered vehicle is recorded as property naming the vehicle, '
                       || 'and a vehicle role with this value is refused.' AS message
            FROM "PicklistItems" AS p
            WHERE {{Match}}
        ) AS i;
        """;

    /// <summary>Switches the items off, moving their version and concurrency token as a save does.</summary>
    public const string SwitchOff = $$"""
        UPDATE "PicklistItems"
        SET "IsActive" = false, "Version" = "Version" + 1, "RowVersion" = uuid_send(gen_random_uuid())
        WHERE {{Match}};
        """;
}
