using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// The values agency setup asks for (roadmap 1.26). <see cref="State"/> and <see cref="TimeZoneId"/> are required; a null
/// optional value takes its default.
/// </summary>
public sealed record AgencySetupChoices(
    string State,
    string TimeZoneId,
    string? TimeDisplayFormat = null,
    string? IncidentFormat = null,
    string? ArrestFormat = null,
    string? CitationFormat = null)
{
    /// <summary>The settings setup asks for, in the order it asks.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        ConfigurationKeys.AgencyState, ConfigurationKeys.TimeZoneId, ConfigurationKeys.TimeDisplayFormat,
        ConfigurationKeys.IncidentFormat, ConfigurationKeys.ArrestFormat, ConfigurationKeys.CitationFormat,
    ];

    /// <summary>Each value by its setting's key, null where none was chosen.</summary>
    public IEnumerable<(string Key, string? Value)> Values()
    {
        yield return (ConfigurationKeys.AgencyState, State);
        yield return (ConfigurationKeys.TimeZoneId, TimeZoneId);
        yield return (ConfigurationKeys.TimeDisplayFormat, TimeDisplayFormat);
        yield return (ConfigurationKeys.IncidentFormat, IncidentFormat);
        yield return (ConfigurationKeys.ArrestFormat, ArrestFormat);
        yield return (ConfigurationKeys.CitationFormat, CitationFormat);
    }
}

/// <summary>What applying an agency's defaults wrote: nothing when everything was already there.</summary>
/// <param name="SettingsWritten">The setting keys stored.</param>
/// <param name="PicklistsSeeded">The picklists given their default items.</param>
/// <param name="EvidenceLocationsSeeded">The starter evidence storage locations created: a new agency's only (roadmap 1.11, D10).</param>
/// <param name="EntryTypesSeeded">The default "What happened?" types given to an agency that had none (roadmap 4.13, entry by type, E4).</param>
public sealed record AgencyDefaultsResult(
    Guid AgencyId, IReadOnlyList<string> SettingsWritten, IReadOnlyList<string> PicklistsSeeded, int EvidenceLocationsSeeded = 0,
    int EntryTypesSeeded = 0);

/// <summary>
/// Writes an agency's defaults (roadmap 1.26), shared by <see cref="SetUpAgencyCommand"/>,
/// <see cref="ApplyAgencyDefaultsCommand"/> and the demo's nightly reset. Writes only what is missing, a soft-deleted
/// setting counting as present (an administrator who reset it meant it), so running it again never overwrites a later
/// change:
/// <list type="bullet">
/// <item>the required settings (state and time zone), and a chosen value that differs from what the agency would have
/// without it (its region's value, its state's or the product's default: roadmap 3.11, D17); every other setting is left
/// unset, so it follows that;</item>
/// <item>the default items of each picklist that is not an official code table and has no items in the agency yet (the
/// rule the picklists already follow when first read), or its region's items where the region publishes the list (roadmap
/// 3.11, D31), so a list the agency has shaped is never added to;</item>
/// <item>for a new agency, the starter evidence storage locations (roadmap 1.11, D10); an existing agency adds them with
/// <c>evidence.manage</c> (<see cref="Evidence.Locations.SeedEvidenceDefaultsCommand"/>), as its locations are its evidence
/// custodians' to shape;</item>
/// <item>the twelve types a new report starts from (roadmap 4.13, entry by type, E4), when the agency has no type at all
/// (<see cref="Incidents.EntryTypes.EntryTypeDefaults"/>); each follows its state's usual charges, so none names a charge;</item>
/// <item>nothing for roles or units (an agency with no stored role has the default permissions, and one with no unit works without;
/// what setup is asked to change is <see cref="AgencySetupStructure"/>'s) and no charges (a Texas agency loads the DPS list from the
/// Charges screen, under its own permission).</item>
/// </list>
/// These tables have no agency query filter, so every read names the agency; only the soft-delete filter is lifted.
/// </summary>
public static class AgencyDefaults
{
    /// <summary>The choices that change nothing: the state and time zone an agency uses while they are unset.</summary>
    public static readonly AgencySetupChoices Unchanged = new(ConfigurationKeys.DefaultAgencyState, ConfigurationKeys.DefaultTimeZoneId);

    /// <summary>The refusals of <paramref name="choices"/> under the catalog's rules for the chosen state, keyed by setting.</summary>
    public static List<ValidationFailure> Check(AgencySetupChoices choices, Guid agencyId, IAgencyRolePermissions roles)
    {
        var failures = new List<ValidationFailure>();
        var stateDefinition = SettingsCatalog.Get(ConfigurationKeys.AgencyState);
        var badState = string.IsNullOrWhiteSpace(choices.State) ? "Choose the agency's state." : stateDefinition.Validate(choices.State);
        if (badState is not null)
        {
            failures.Add(new ValidationFailure(nameof(AgencySetupChoices.State), badState));
            return failures;
        }

        var context = new SettingContext(StateProfile.FromConfigValue(stateDefinition.Canonical(choices.State)), agencyId, roles);
        foreach (var (key, value) in choices.Values().Skip(1))
        {
            var field = FieldOf(key);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (key == ConfigurationKeys.TimeZoneId)
                    failures.Add(new ValidationFailure(field, "Choose the agency's time zone."));
                continue;
            }
            if (SettingsCatalog.Get(key).Validate(value, context) is { } error)
                failures.Add(new ValidationFailure(field, error));
        }
        return failures;
    }

    /// <summary>The state <paramref name="choices"/> name, which must have passed <see cref="Check"/>.</summary>
    internal static StateProfile StateOf(AgencySetupChoices choices) =>
        StateProfile.FromConfigValue(SettingsCatalog.Get(ConfigurationKeys.AgencyState).Canonical(choices.State));

    /// <summary>The request field that carries <paramref name="key"/>.</summary>
    public static string FieldOf(string key) => key == ConfigurationKeys.AgencyState ? nameof(AgencySetupChoices.State) : key;

    /// <summary>
    /// Writes the missing defaults of <paramref name="agencyId"/> and saves, raising <c>AgencySetUpDomainEvent</c> when
    /// anything was written. The choices must have passed <see cref="Check"/>.
    /// </summary>
    /// <param name="structure">What <see cref="AgencySetupStructure.Add"/> added to <paramref name="db"/> for a new agency, which this save
    /// writes too and the event names; null for an existing one, whose roles and units are its own.</param>
    public static async Task<AgencyDefaultsResult> ApplyAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, AgencySetupChoices choices, bool newAgency,
        CancellationToken cancellationToken, string? agencyName = null, string? agencyCode = null, AgencyStructureSetUp? structure = null)
    {
        var stored = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var present = stored.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);

        var chosenState = StateOf(choices);
        var written = new List<string>();
        AgencyConfiguration? stateRow = stored.FirstOrDefault(c => c.Key == ConfigurationKeys.AgencyState);
        var start = (await AgencySettings.ReadForNewAsync(db, jurisdictionId, chosenState, cancellationToken)).LayersByState();
        foreach (var (key, value) in choices.Values())
        {
            if (present.Contains(key) || string.IsNullOrWhiteSpace(value))
                continue;
            var definition = SettingsCatalog.Get(key);
            var canonical = definition.Canonical(value.Trim());
            if (!Stores(definition, canonical, start))
                continue;

            var row = new AgencyConfiguration(jurisdictionId, agencyId, key, canonical);
            db.AgencyConfigurations.Add(row);
            written.Add(key);
            if (key == ConfigurationKeys.AgencyState)
                stateRow = row;
        }

        var agencyState = stateRow is { IsDeleted: false } ? StateProfile.FromConfigValue(stateRow.Value) : chosenState;
        var seeded = await SeedPicklistsAsync(db, jurisdictionId, agencyId, agencyState, cancellationToken);
        var locations = 0;
        if (newAgency && !await db.EvidenceStorageLocations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(l => l.JurisdictionId == jurisdictionId && l.AgencyId == agencyId, cancellationToken))
        {
            foreach (var location in Evidence.Locations.EvidenceDefaults.CreateStarterTree(jurisdictionId, agencyId))
            {
                db.EvidenceStorageLocations.Add(location);
                locations++;
            }
        }
        // The twelve "What happened?" types (roadmap 4.13, entry by type, E4), for a new agency: they name no charge of their
        // own, so nothing of a state's is written here. An agency that began before types existed gets them when its list is
        // first read (EntryTypeDefaults.EnsureAsync), as a picklist's defaults reach it.
        var entryTypes = newAgency
            ? (await Incidents.EntryTypes.EntryTypeDefaults.AddMissingAsync(db, jurisdictionId, agencyId, cancellationToken)).Count
            : 0;
        if (written.Count == 0 && seeded.Count == 0 && locations == 0 && entryTypes == 0)
            return new AgencyDefaultsResult(agencyId, [], []);

        // The agency's own trail starts with what setup applied, on its first setting.
        var timeZone = stored.FirstOrDefault(c => c.Key == ConfigurationKeys.TimeZoneId && !c.IsDeleted)?.Value
            ?? SettingsCatalog.Get(ConfigurationKeys.TimeZoneId).Canonical(choices.TimeZoneId.Trim());
        stateRow!.RecordSetUp(timeZone, written, seeded, newAgency, agencyName, agencyCode,
            structure?.RolesRenamed, structure?.RolesRetired, structure?.UnitsCreated ?? 0);
        // A state already stored is unchanged in this save, and only changed rows' events are collected.
        if (!written.Contains(ConfigurationKeys.AgencyState))
            db.AgencyConfigurations.Update(stateRow);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Another request wrote one of these rows first (the unique indexes on key and on picklist value).
            throw new DomainException(ImportAgencyConfigurationCommand.ConfigurationChangedCode,
                "The agency's configuration changed while its defaults were being applied. Apply them again: only what is still missing is written.", ex);
        }
        return new AgencyDefaultsResult(agencyId, written, seeded, locations, entryTypes);
    }

    /// <summary>
    /// Whether setup stores a choice (roadmap 3.11, D17): a required setting always, an optional one only when a new agency
    /// (<paramref name="start"/>) would not have that value anyway. So the product's default, chosen where the region has
    /// another value, is stored, and the region's own value, chosen, is not.
    /// </summary>
    internal static bool Stores(SettingDefinition definition, string canonical, AgencyLayers start) =>
        definition.Required || !definition.SameValue(canonical, start.Inherited(definition).Value);

    /// <summary>The picklists setup gives their default items: every one with defaults that is not an official code table.</summary>
    public static IEnumerable<string> SeededPicklists() =>
        PicklistTypes.All.Where(t => !OfficialPicklists.Contains(t) && PicklistDefaults.For(t).Count > 0);

    private static async Task<List<string>> SeedPicklistsAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, StateProfile state, CancellationToken cancellationToken)
    {
        var regionLists = await db.JurisdictionPicklists.AsNoTracking().Include(l => l.Items)
            .Where(l => l.JurisdictionId == jurisdictionId)
            .ToDictionaryAsync(l => l.PicklistType, StringComparer.Ordinal, cancellationToken);
        var withItems = (await db.PicklistItems
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId)
                .Select(p => p.PicklistType)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var seeded = new List<string>();
        // Each list starts from the region's where it publishes one (roadmap 3.11, D31), those with no default items included.
        foreach (var type in SeededPicklists().Union(regionLists.Keys).Where(t => !withItems.Contains(t)))
            if (RegionPicklists.Start(db, jurisdictionId, agencyId, type, PicklistDefaults.For(type, state), state, regionLists.GetValueOrDefault(type)) > 0)
                seeded.Add(type);
        return seeded;
    }
}
