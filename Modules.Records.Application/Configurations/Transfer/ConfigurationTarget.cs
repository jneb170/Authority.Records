using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>One stored picklist item, as an import compares it.</summary>
internal sealed record StoredPicklistItem(string Type, string Value, string Label, int SortOrder, bool IsActive, bool CannotBeSwitchedOff);

/// <summary>An agency's own wording of one kind of letter to a records requester (roadmap 3.4), as an import compares it.</summary>
internal sealed record StoredLetterWording(string Kind, string? Opening, string? Closing);

/// <summary>
/// Everything of an agency's configuration an import compares and may change (roadmap 1.26): its settings, its picklist
/// items and required flags, the default roles it changed and the roles it made for itself. Read once, so the preview and the import see
/// the same thing, and hashed into the fingerprint that tells the import whether anything moved since the preview.
/// </summary>
internal sealed record ConfigurationTarget(
    AgencySettings Settings,
    IReadOnlyList<StoredPicklistItem> PicklistItems,
    IReadOnlyDictionary<string, bool> PicklistRequired,
    IReadOnlyDictionary<string, IReadOnlySet<string>> CustomizedRoles,
    bool NibrsCargoTheftLocked = false,
    IReadOnlySet<string>? RetiredRoles = null,
    bool HoldsEvidence = false,
    IReadOnlySet<string>? RegionLockedPicklists = null,
    IReadOnlyList<AgencyRole>? StoredRoles = null,
    IReadOnlySet<string>? UsedRoleKeys = null,
    IReadOnlyList<ChargeSearchEntry>? ChargeSearchEntries = null,
    ConfigurationEntryTypes? StoredEntryTypes = null,
    IReadOnlyList<StoredLetterWording>? StoredLetterWordings = null)
{
    /// <summary>The agency's shorthand lines, by their words.</summary>
    public IReadOnlyList<ChargeSearchEntry> Shorthands { get; } =
        (ChargeSearchEntries ?? []).Where(e => e.Kind == ChargeSearchEntryKind.Shorthand).OrderBy(e => e.Key, StringComparer.Ordinal).ToList();

    /// <summary>The charges the agency moved up, first place first.</summary>
    public IReadOnlyList<ChargeSearchEntry> MovedUp { get; } =
        (ChargeSearchEntries ?? []).Where(e => e.Kind == ChargeSearchEntryKind.MovedUp).OrderBy(e => e.Place).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();

    /// <summary>The agency's "What happened?" list, and the catalog charges it and the file name (roadmap 4.13, entry by type, E6).</summary>
    public ConfigurationEntryTypes EntryTypes { get; } = StoredEntryTypes ?? ConfigurationEntryTypes.None;

    /// <summary>The kinds of letter the agency wrote its own opening or closing for (roadmap 3.4), in the order of the kinds.</summary>
    public IReadOnlyList<StoredLetterWording> LetterWordings { get; } =
        (StoredLetterWordings ?? []).Where(w => w.Opening is not null || w.Closing is not null)
            .OrderBy(w => ReleaseLetters.Kinds.ToList().IndexOf(w.Kind)).ThenBy(w => w.Kind, StringComparer.Ordinal).ToList();

    /// <summary>The agency's stored roles, default and its own, retired ones included: what a role's name is checked against (roadmap 1.3R, R4).</summary>
    public IReadOnlyList<AgencyRole> RoleRows { get; } = StoredRoles ?? [];

    /// <summary>The roles the agency made for itself (roadmap 1.3R, R17), retired ones included, by name.</summary>
    public IReadOnlyList<AgencyRole> CustomRoles { get; } =
        (StoredRoles ?? []).Where(r => r.IsCustom && AgencyRoleNames.Counts(r))
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.RoleName, StringComparer.Ordinal).ToList();

    /// <summary>The agency's own role called <paramref name="name"/>, case ignored (R17); null when it has none.</summary>
    public AgencyRole? CustomRoleCalled(string? name) =>
        CustomRoles.FirstOrDefault(r => string.Equals(r.DisplayName, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>What the agency calls the role.</summary>
    public string NameOf(string role) => AgencyRoleNames.NameShown(role, RoleRows.FirstOrDefault(r => r.RoleName == role));

    /// <summary>Whether the agency has used the key, for a role deleted since included, and one an assignment still names: a key is never used again (R1).</summary>
    public bool HasUsedKey(string key) => UsedRoleKeys?.Contains(key) == true || RoleRows.Any(r => r.RoleName == key);

    /// <summary>The picklists the agency's region has locked (roadmap 3.11, D31): an import changes none of their items.</summary>
    public IReadOnlySet<string> LockedPicklists { get; } = RegionLockedPicklists ?? new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The default roles the agency retired (roadmap 1.3R, R5): an import leaves them as they are, since a retired role grants
    /// nothing and keeps its grants until reinstated, and reinstating it is held to D37 and R10 for whoever holds it.
    /// </summary>
    public IReadOnlySet<string> Retired { get; } = RetiredRoles ?? new HashSet<string>(StringComparer.Ordinal);

    /// <param name="assignments">The agency's dated role assignments, whose keys count as used (<see cref="HasUsedKey"/>): given by an
    /// import and its preview, which may make roles; null for an export, which makes none.</param>
    /// <param name="file">The file an import or its preview compares, whose entry types name charges to find in the agency's catalog.</param>
    /// <param name="clock">Says which day it is: a type is given only charges in effect.</param>
    public static async Task<ConfigurationTarget> ReadAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken, IRoleAssignments? assignments = null,
        AgencyConfigurationDocument? file = null, TimeProvider? clock = null)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var items = await db.PicklistItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var required = await db.PicklistSettings.AsNoTracking()
            .Where(s => s.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        // Every row, a deleted role's too, whose key is never used again (1.3R, R1).
        var stored = await db.AgencyRoles.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(r => r.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        // Only the agency's roles: a stored row for any other name means nothing to the import.
        var rows = stored.Where(r => !r.IsDeleted && AgencyRoleNames.Counts(r)).ToList();
        // A default role with a list of its own, and one kept on its legacy basis (1.3 PR 6, D26), which holds more than its
        // default and so counts as changed: exported with what it holds, and reset by an import that leaves it out. A role the
        // agency made always has a list of its own and is never reset (1.3R, R17): CustomRoles.
        var defaults = rows.Where(r => AgencyRoleNames.IsDefaultKey(r.RoleName)).ToList();
        var roles = defaults.Where(r => r.IsCustomized || r.IsLegacy).ToList();
        var retired = defaults.Where(r => r.IsRetired).Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal);

        var usedKeys = stored.Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal);
        if (assignments is not null)
            usedKeys.UnionWith(await assignments.KeysNamedAsync(agencyId, cancellationToken));

        return new ConfigurationTarget(
            settings,
            items.Select(i => new StoredPicklistItem(i.PicklistType, i.Value, i.Label, i.SortOrder, i.IsActive, i.CannotBeSwitchedOff))
                .OrderBy(i => i.Type, StringComparer.Ordinal).ThenBy(i => i.SortOrder).ThenBy(i => i.Value, StringComparer.Ordinal)
                .ToList(),
            required.GroupBy(s => s.PicklistType, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().IsRequired, StringComparer.Ordinal),
            // As the role cache reads them (RoleGrants.Held): agency permissions only, and the ones the role can never lose, each
            // as stored with its scope (roadmap 1.3, PR 5: a permission alone at agency scope, permission@scope otherwise).
            roles.ToDictionary(r => r.RoleName, r => RoleGrants.Stored(RoleGrants.Held(r)), StringComparer.Ordinal),
            // Roadmap 1.15, D8: NibrsReportsCargoTheft can no longer be set to No once a sent file reported cargo theft.
            await Nibrs.Submissions.NibrsSubmissionFacts.CargoTheftLockedAsync(db, agencyId, cancellationToken),
            retired,
            // Roadmap 1.11, D27: changing the state then needs evidence.manage.
            await Evidence.EvidenceStateChange.HoldsEvidenceAsync(db, agencyId, cancellationToken),
            await RegionPicklists.LockedTypesAsync(db, cancellationToken),
            rows,
            usedKeys,
            await db.ChargeSearchEntries.AsNoTracking().Where(e => e.AgencyId == agencyId).ToListAsync(cancellationToken),
            await ConfigurationEntryTypes.ReadAsync(db, agencyId, file, EntryTypeCharges.Today(settings, clock), cancellationToken),
            await db.ReleaseLetterWordings.AsNoTracking().Where(w => w.AgencyId == agencyId)
                .Select(w => new StoredLetterWording(w.Kind, w.Opening, w.Closing)).ToListAsync(cancellationToken));
    }

    /// <summary>
    /// The role's grants now, as stored (a permission alone at agency scope, <c>permission@scope</c> otherwise): the agency's
    /// own list, the default with the legacy set on the legacy basis, or the default. For a role the agency made, what it holds;
    /// nothing for one it does not have.
    /// </summary>
    public IReadOnlySet<string> PermissionsOf(string role) =>
        CustomizedRoles.TryGetValue(role, out var permissions) ? permissions
        : CustomRoles.FirstOrDefault(r => r.RoleName == role) is { } custom ? RoleGrants.Stored(RoleGrants.Held(custom))
        : RoleGrants.StoredDefaults(role);

    /// <summary>
    /// A hash of the agency's configuration (System settings aside, which the application changes on its own), of the region's
    /// values and locks the plan judges it by, and of what the import was asked to do with it: the file, the sections chosen and the choice of state and time zone.
    /// </summary>
    /// <param name="importer">What the plan took from the importer: the agency permissions they hold, which decide the sections they may change and the roles they may grant.</param>
    public string Fingerprint(AgencyConfigurationDocument? document, IReadOnlyCollection<string> sections, bool changeStateAndTimeZone, string? importer = null)
    {
        var text = new StringBuilder();
        void Part(params object?[] values)
        {
            foreach (var value in values)
            {
                var s = value?.ToString() ?? "\u0000";
                text.Append(s.Length).Append(':').Append(s);
            }
            text.Append('\n');
        }

        foreach (var row in Settings.StoredRows
                     .Where(s => SettingsCatalog.Find(s.Key)?.Scope is not (SettingScope.System or SettingScope.Audit))
                     .OrderBy(s => s.Key, StringComparer.Ordinal))
            Part("setting", row.Key, row.Value, row.Locked);
        // The changes that wait (roadmap 1.11, D27) decide what a row does, so one made or withdrawn since asks for a new preview.
        foreach (var setting in SettingWaits.Delayed)
            if (Settings.Waiting(setting.Key) is { } waiting)
                Part("waiting", setting.Key, waiting);
        // What decides beside the agency's own rows which values are written (a lock, two shortcuts with the same keys) and what
        // the agency has where it stores none: a region's change since the preview is one the importer has not seen.
        foreach (var setting in SettingsCatalog.All.Where(d => d.Layers.HasFlag(SettingLayers.Region)))
            if (Settings.Region(setting) is { } region)
                Part("region", region.Key, region.Value, region.Locked);
        foreach (var type in LockedPicklists.Order(StringComparer.Ordinal))
            Part("region-picklist", type);
        foreach (var item in PicklistItems)
            Part("item", item.Type, item.Value, item.Label, item.SortOrder, item.IsActive);
        foreach (var (type, isRequired) in PicklistRequired.OrderBy(p => p.Key, StringComparer.Ordinal))
            Part("required", type, isRequired);
        foreach (var (role, permissions) in CustomizedRoles.OrderBy(r => r.Key, StringComparer.Ordinal))
            Part("role", role, string.Join(' ', permissions.Order(StringComparer.Ordinal)));
        foreach (var role in Retired.Order(StringComparer.Ordinal))
            Part("retired", role);
        // The agency's own roles, which the file's are matched with by name, and the names it gave the defaults, which no other role
        // may have (roadmap 1.3R, R4 and R17).
        foreach (var role in RoleRows.Where(r => !r.IsCustom && r.DisplayName is not null).OrderBy(r => r.RoleName, StringComparer.Ordinal))
            Part("role-name", role.RoleName, role.DisplayName);
        foreach (var role in CustomRoles.OrderBy(r => r.RoleName, StringComparer.Ordinal))
            Part("own-role", role.RoleName, role.DisplayName, role.Description, role.IsRetired,
                string.Join(' ', PermissionsOf(role.RoleName).Order(StringComparer.Ordinal)));
        foreach (var wording in LetterWordings)
            Part("letter", wording.Kind, wording.Opening, wording.Closing);

        foreach (var line in Shorthands)
            Part("shorthand", line.Key, line.Words, line.Finds, line.IsEnabled);
        foreach (var charge in MovedUp)
            Part("moved-up", charge.Key, charge.Place);
        foreach (var part in EntryTypes.FingerprintParts())
            Part(part);

        Part("file");
        foreach (var section in sections.Order(StringComparer.Ordinal))
            Part("section", section);
        foreach (var setting in (document?.Settings ?? []).OrderBy(s => s.Key, StringComparer.Ordinal))
            Part("setting", setting.Key, setting.Value, setting.Locked);
        // A file that says its agency had nothing from its region is not one that does not say; what it had then is its state's default.
        if (document?.Inherited is not null)
            Part("inherited", document.Source?.State);
        foreach (var setting in (document?.Inherited ?? []).OrderBy(s => s.Key, StringComparer.Ordinal))
            Part("inherited", setting.Key, setting.Value, setting.Locked);
        foreach (var picklist in (document?.Picklists ?? []).OrderBy(p => p.Type, StringComparer.Ordinal))
        {
            Part("picklist", picklist.Type, picklist.Required, picklist.Official);
            foreach (var item in picklist.Items ?? [])
                Part("item", item.Value, item.Label, item.SortOrder, item.IsActive);
        }
        foreach (var role in (document?.Roles ?? []).OrderBy(r => r.Role, StringComparer.Ordinal))
            Part("role", role.Role, string.Join(' ', (role.Permissions ?? []).Order(StringComparer.Ordinal)),
                role.Name, role.Description, role.BasedOn, role.Retired);
        if (document?.ChargeSearch is { } chargeSearch)
        {
            Part("charge-search");
            foreach (var line in chargeSearch.Shorthands ?? [])
                Part("shorthand", line?.Words, string.Join('\n', line?.Finds ?? []), line?.Enabled);
            foreach (var charge in chargeSearch.MovedUp ?? [])
                Part("moved-up", charge?.StateCode, charge?.StatuteCode, charge?.StatuteCitation, charge?.OffenseName);
        }
        foreach (var part in ConfigurationEntryTypes.FingerprintParts(document?.EntryTypes))
            Part(part);
        foreach (var letter in (document?.Letters ?? []).OrderBy(l => l.Kind, StringComparer.Ordinal))
            Part("letter", letter.Kind, letter.Opening, letter.Closing);
        Part(changeStateAndTimeZone ? "state:take" : "state:keep");
        Part("importer", importer);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}

/// <summary>
/// The picklists that hold official codes: the NCIC code tables and the NIBRS data elements whose values the state and
/// FBI read. Configuration never changes them (roadmap 1.26, "Official codes stay official"); they have their own
/// permission (<see cref="Permissions.AdminCodeTables"/>) and import.
/// </summary>
public static class OfficialPicklists
{
    public static readonly IReadOnlySet<string> Types = NcicCodeTables.All.Select(t => t.PicklistType)
        .Concat([PicklistTypes.PropertyLossType, PicklistTypes.PropertyDescription, PicklistTypes.DrugType,
                 PicklistTypes.DrugMeasurement, PicklistTypes.PremiseType,
                 // NCIC codes loaded from the NCIC Code Manual rather than a bundled table.
                 PicklistTypes.ScarMarkTattooType, PicklistTypes.ScarMarkTattooLocation, PicklistTypes.NameIdentifierType])
        .ToHashSet(StringComparer.Ordinal);

    public static bool Contains(string type) => Types.Contains(type);
}
