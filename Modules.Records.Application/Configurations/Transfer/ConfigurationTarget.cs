using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>One stored picklist item, as an import compares it.</summary>
internal sealed record StoredPicklistItem(string Type, string Value, string Label, int SortOrder, bool IsActive, bool CannotBeSwitchedOff);

/// <summary>
/// Everything of an agency's configuration an import compares and may change (roadmap 1.26): its settings, its picklist
/// items and required flags, and the roles it changed from their defaults. Read once, so the preview and the import see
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
    IReadOnlySet<string>? RegionLockedPicklists = null)
{
    /// <summary>The picklists the agency's region has locked (roadmap 3.11, D31): an import changes none of their items.</summary>
    public IReadOnlySet<string> LockedPicklists { get; } = RegionLockedPicklists ?? new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The default roles the agency retired (roadmap 1.3R, R5): an import leaves them as they are, since a retired role grants
    /// nothing and keeps its grants until reinstated, and reinstating it is held to D37 and R10 for whoever holds it.
    /// </summary>
    public IReadOnlySet<string> Retired { get; } = RetiredRoles ?? new HashSet<string>(StringComparer.Ordinal);

    public static async Task<ConfigurationTarget> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var items = await db.PicklistItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var required = await db.PicklistSettings.AsNoTracking()
            .Where(s => s.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        // A role with a list of its own, and one kept on its legacy basis (1.3 PR 6, D26), which holds more than its default
        // and so counts as changed: exported with what it holds, and reset by an import that leaves it out.
        var rows = await db.AgencyRoles.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && (r.Permissions != null || r.Basis != null || r.RetiredAtUtc != null))
            .ToListAsync(cancellationToken);
        // Only the roles an agency can configure; a stored row for any other name (a custom role's among them, until 1.3R
        // PR 3b carries them in the file) means nothing to the import.
        rows = rows.Where(r => RoleNames.Agency.Contains(r.RoleName)).ToList();
        var roles = rows.Where(r => r.IsCustomized || r.IsLegacy).ToList();
        var retired = rows.Where(r => r.IsRetired).Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal);

        return new ConfigurationTarget(
            settings,
            items.Select(i => new StoredPicklistItem(i.PicklistType, i.Value, i.Label, i.SortOrder, i.IsActive, i.CannotBeSwitchedOff))
                .OrderBy(i => i.Type, StringComparer.Ordinal).ThenBy(i => i.SortOrder).ThenBy(i => i.Value, StringComparer.Ordinal)
                .ToList(),
            required.GroupBy(s => s.PicklistType, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().IsRequired, StringComparer.Ordinal),
            // As the role cache reads them (RoleGrants.Held): agency permissions only, and the ones the role can never lose, each
            // as stored with its scope (roadmap 1.3, PR 5: a permission alone at agency scope, permission@scope otherwise).
            roles.ToDictionary(r => r.RoleName, r => Roles.RoleGrants.Stored(Roles.RoleGrants.Held(r)), StringComparer.Ordinal),
            // Roadmap 1.15, D8: NibrsReportsCargoTheft can no longer be set to No once a sent file reported cargo theft.
            await Nibrs.Submissions.NibrsSubmissionFacts.CargoTheftLockedAsync(db, agencyId, cancellationToken),
            retired,
            // Roadmap 1.11, D27: changing the state then needs evidence.manage.
            await Evidence.EvidenceStateChange.HoldsEvidenceAsync(db, agencyId, cancellationToken),
            await RegionPicklists.LockedTypesAsync(db, cancellationToken));
    }

    /// <summary>
    /// The role's grants now, as stored (a permission alone at agency scope, <c>permission@scope</c> otherwise): the agency's
    /// own list, the default with the legacy set on the legacy basis, or the default.
    /// </summary>
    public IReadOnlySet<string> PermissionsOf(string role) =>
        CustomizedRoles.TryGetValue(role, out var permissions) ? permissions : Roles.RoleGrants.StoredDefaults(role);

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
            Part("role", role.Role, string.Join(' ', (role.Permissions ?? []).Order(StringComparer.Ordinal)));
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
