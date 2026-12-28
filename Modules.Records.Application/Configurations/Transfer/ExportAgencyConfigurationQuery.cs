using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// The caller's agency's configuration as a document (roadmap 1.26) to import into another agency: every setting it
/// stored, and the required ones always, at their effective value. An optional setting left at its default is absent, so
/// the other agency follows the default too. Beside them, marked as inherited, it lists each value the agency has in use from
/// its region and whether the region locked it (roadmap 3.11, D17), so the file says what the agency worked with and not only
/// what it chose. Holds nothing sensitive: no ids, users, records, System settings,
/// map key (a secret of the jurisdiction's) or keys that are not settings; nor the settings that identify the agency
/// (<see cref="SettingDefinition.IdentifiesAgency"/>: its ORI, its report heading). With <see cref="Permissions.AdminPicklists"/>
/// it holds every picklist the agency has, official code tables marked as such; with <see cref="Permissions.AdminRoles"/>,
/// the default roles the agency changed and the roles it made for itself. A section the caller may not change is left out.
/// </summary>
/// <remarks>
/// A stored value the rules now refuse (shown as Refused on the settings page) is left out, so the file holds only
/// values an import accepts; the other agency gets the default instead. Audited as an export of the agency's setup
/// (roadmap 1.4 PR 4c, #288): always recorded, naming the agency, and refused when its row cannot be written (D9).
/// </remarks>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Export)]
public sealed record ExportAgencyConfigurationQuery : IRequest<AgencyConfigurationDocument>;

public sealed class ExportAgencyConfigurationHandler : IRequestHandler<ExportAgencyConfigurationQuery, AgencyConfigurationDocument>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly IAgencyNameLookup _agencyNames;
    private readonly ICurrentUserContext? _currentUser;
    private readonly TimeProvider _clock;

    public ExportAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        IAgencyNameLookup agencyNames, ICurrentUserContext? currentUser = null, TimeProvider? clock = null)
    {
        _currentUser = currentUser;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _agencyNames = agencyNames;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AgencyConfigurationDocument> Handle(ExportAgencyConfigurationQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        // The list as the agency would be shown it: one that has no type yet is given its defaults first (E4).
        if (May(ConfigurationSections.EntryTypes))
            await EntryTypeDefaults.EnsureAsync(_dbContext, _tenantProvider, cancellationToken);
        var configuration = await ConfigurationTarget.ReadAsync(_dbContext, agencyId, cancellationToken);
        var settings = configuration.Settings;
        var context = new SettingContext(settings.State, agencyId, _agencyRoles);

        var exported = new List<ExportedSetting>();
        // The agency's own rows: a setting it may not hold is its region's (roadmap 3.11, D4).
        foreach (var definition in SettingsCatalog.All.Where(d =>
                     d.Scope == SettingScope.Agency && !d.IdentifiesAgency && SettingLayerRules.HeldByAgency(d)))
        {
            var stored = settings.StoredValue(definition.Key);
            if (definition.Required)
            {
                if (settings.Effective(definition.Key) is { } effective)
                    exported.Add(new ExportedSetting(definition.Key, effective));
            }
            else if (stored is not null && Accepted(definition, stored, context) is { } own)
            {
                exported.Add(new ExportedSetting(definition.Key, own, SettingLayerRules.AgencyMayLock(definition) ? settings.Row(definition)!.Locked : null));
            }
        }

        var layers = new AgencyLayers(settings, context);
        var inherited = SettingsCatalog.All.Where(SettingLayerRules.HeldByRegion)
            .Select(d => (Setting: d, InUse: layers.InUse(d)))
            .Where(x => x.InUse is { Source: SettingSource.Region, Value: not null })
            .Select(x => new InheritedSetting(x.Setting.Key, x.InUse.Value!, layers.LockOn(x.Setting) != RegionLock.None))
            .ToList();

        var sections = new List<string> { ConfigurationSections.Settings };
        List<ExportedPicklist>? picklists = null;
        if (May(ConfigurationSections.Picklists))
        {
            sections.Add(ConfigurationSections.Picklists);
            picklists = configuration.PicklistItems.Select(i => i.Type)
                .Concat(configuration.PicklistRequired.Keys)
                // A retired list is left out (roadmap 1.13, D4): an import skips it, so a file never carries its items.
                .Where(type => !PicklistTypes.Retired.SwitchedOff.Contains(type))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(type => new ExportedPicklist(
                    type,
                    configuration.PicklistRequired.TryGetValue(type, out var required) ? required : null,
                    OfficialPicklists.Contains(type),
                    // An official code table is named, not copied: it is never imported, and a loaded NCIC table runs to
                    // thousands of codes.
                    OfficialPicklists.Contains(type)
                        ? []
                        : configuration.PicklistItems.Where(i => i.Type == type)
                            .Select(i => new ExportedPicklistItem(i.Value, i.Label, i.SortOrder, i.IsActive)).ToList()))
                .ToList();
        }
        List<ExportedRole>? roles = null;
        if (May(ConfigurationSections.Roles))
        {
            sections.Add(ConfigurationSections.Roles);
            // Each default role the agency changed, with what it calls it, and every role it made for itself (roadmap 1.3R, R17). A
            // default role it only renamed is left out: listed, its permissions would no longer follow the default where imported.
            roles = configuration.CustomizedRoles.Keys.Order(StringComparer.Ordinal)
                .Concat(configuration.CustomRoles.Select(r => r.RoleName))
                .Select(key => Exported(key, configuration))
                .ToList();
        }

        // The agency's own wording of its letters to records requesters (roadmap 3.4), without the attorney's review mark. Only an
        // agency that wrote some has the section, so a file from one that kept the supplied wording reads as it did before, also
        // by a version that does not know the section, and leaves the wording alone where it is imported.
        List<ExportedLetterWording>? letters = null;
        var worded = configuration.LetterWordings.Where(w => w.Opening is not null || w.Closing is not null).ToList();
        if (worded.Count > 0)
        {
            sections.Add(ConfigurationSections.Letters);
            letters = [.. worded.Select(w => new ExportedLetterWording(w.Kind, w.Opening, w.Closing))];
        }

        ExportedChargeSearch? chargeSearch = null;
        if (May(ConfigurationSections.ChargeSearch))
        {
            sections.Add(ConfigurationSections.ChargeSearch);
            // Every line of the agency's own, by words and by code or statute, never by a catalog row (post-MVP item 11). No count
            // of use goes in the file: the order by use is worked out where the records are.
            chargeSearch = new ExportedChargeSearch(
                configuration.Shorthands.Select(e => new ExportedChargeShorthand(e.Words, e.FindList.Select(t => t.ToString()).ToList(), e.IsEnabled)).ToList(),
                configuration.MovedUp.Select(e => new ExportedMovedUpCharge(e.OffenseName, e.StateCode, e.StatuteCode, e.StatuteCitation)).ToList());
        }

        // The agency's "What happened?" list (roadmap 4.13, entry by type, E6), under the permission that manages it.
        IReadOnlyList<ExportedEntryType>? entryTypes = null;
        if (May(ConfigurationSections.EntryTypes))
        {
            sections.Add(ConfigurationSections.EntryTypes);
            entryTypes = configuration.EntryTypes.Exported();
        }

        return new AgencyConfigurationDocument(
            AgencyConfigurationDocument.FormatName,
            AgencyConfigurationDocument.CurrentVersion,
            _clock.GetUtcNow().UtcDateTime,
            new ConfigurationSource(await _agencyNames.GetNameAsync(agencyId, cancellationToken), settings.State.Code),
            sections,
            exported,
            picklists,
            roles,
            inherited,
            chargeSearch,
            entryTypes,
            letters)
        {
            ExportedFromAgencyId = agencyId == Guid.Empty ? null : agencyId,
        };
    }

    /// <summary>
    /// The agency's own value as an import accepts it, or null for one no rule does. One the law of its state no longer lets stand, stored
    /// before the agency came to the state, goes in as that law raises it, which is how the agency uses it: left out of the file, the rest
    /// of the value would be reset by an import.
    /// </summary>
    private static string? Accepted(SettingDefinition definition, string stored, SettingContext context)
    {
        if (definition.Validate(stored, context) is null)
            return definition.Canonical(stored);
        return definition.Loosening is not null && definition.Check(definition.Canonical(stored)) is null
               && definition.Resolve(stored, context.State) is { Length: <= ConfigurationKeys.MaxValueLength } raised
               && definition.Validate(raised, context) is null
            ? raised
            : null;
    }

    private static ExportedRole Exported(string key, ConfigurationTarget configuration)
    {
        var row = configuration.RoleRows.FirstOrDefault(r => r.RoleName == key);
        return new ExportedRole(key, configuration.PermissionsOf(key).Order(StringComparer.Ordinal).ToList(),
            row?.DisplayName, row?.Description, row?.BasedOn, row?.IsRetired == true ? true : null);
    }

    private bool May(string section) =>
        ConfigurationSections.PermissionFor(section) is not { } permission || _currentUser?.HasPermission(permission) == true;
}
