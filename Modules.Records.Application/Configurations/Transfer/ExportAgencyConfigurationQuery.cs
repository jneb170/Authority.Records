using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// The caller's agency's configuration as a document (roadmap 1.26) to import into another agency: every setting it
/// stored, and the required ones always, at their effective value. An optional setting left at its default is absent, so
/// the other agency follows the default too. Holds nothing sensitive: no ids, users, records, System settings,
/// jurisdiction settings (the map key is a secret) or keys that are not settings; nor the settings that identify the agency
/// (<see cref="SettingDefinition.IdentifiesAgency"/>: its ORI, its report heading).
/// </summary>
/// <remarks>
/// A stored value the rules now refuse (shown as Refused on the settings page) is left out, so the file holds only
/// values an import accepts; the other agency gets the default instead. Audited as an administrative read (roadmap 1.4):
/// always recorded, and refused when its row cannot be written.
/// </remarks>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record ExportAgencyConfigurationQuery : IRequest<AgencyConfigurationDocument>;

public sealed class ExportAgencyConfigurationHandler : IRequestHandler<ExportAgencyConfigurationQuery, AgencyConfigurationDocument>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly IAgencyNameLookup _agencyNames;
    private readonly TimeProvider _clock;

    public ExportAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        IAgencyNameLookup agencyNames, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _agencyNames = agencyNames;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AgencyConfigurationDocument> Handle(ExportAgencyConfigurationQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var context = new SettingContext(settings.State, agencyId, _agencyRoles);

        var exported = new List<ExportedSetting>();
        foreach (var definition in SettingsCatalog.All.Where(d => d.Scope == SettingScope.Agency && !d.IdentifiesAgency))
        {
            var stored = settings.StoredValue(definition.Key);
            if (definition.Required)
            {
                if (settings.Effective(definition.Key) is { } effective)
                    exported.Add(new ExportedSetting(definition.Key, effective));
            }
            else if (stored is not null && definition.Validate(stored, context) is null)
            {
                exported.Add(new ExportedSetting(definition.Key, definition.Canonical(stored)));
            }
        }

        return new AgencyConfigurationDocument(
            AgencyConfigurationDocument.FormatName,
            AgencyConfigurationDocument.CurrentVersion,
            _clock.GetUtcNow().UtcDateTime,
            new ConfigurationSource(await _agencyNames.GetNameAsync(agencyId, cancellationToken), settings.State.Code),
            [ConfigurationSections.Settings],
            exported);
    }
}
