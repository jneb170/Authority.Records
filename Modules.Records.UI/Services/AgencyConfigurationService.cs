using MediatR;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Queries.GetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public sealed class AgencyConfigurationService : IAgencyConfigurationService
{
    private readonly ISender _sender;

    public AgencyConfigurationService(ISender sender) => _sender = sender;

    public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() =>
        _sender.Send(new GetAgencyConfigurationsQuery());

    public Task<AgencyConfigurationDto?> GetAsync(string key) =>
        _sender.Send(new GetAgencyConfigurationQuery(key));

    /// <param name="confirmRestrictedAccess">The user confirmed the restricted access the change gives (roadmap 1.3R, R10).</param>
    public async Task SetAsync(string key, string value, bool confirmRestrictedAccess = false) =>
        await _sender.Send(new SetAgencyConfigurationCommand(key, value, ConfirmRestrictedAccess: confirmRestrictedAccess));

    public async Task DeleteAsync(string key) =>
        await _sender.Send(new DeleteAgencyConfigurationCommand(key));

    public Task<AgencySettingsView> GetSettingsAsync() =>
        _sender.Send(new GetAgencySettingsQuery());

    /// <param name="confirmRestrictedAccess">As on <see cref="SetAsync"/>.</param>
    public async Task ResetAsync(string key, bool confirmRestrictedAccess = false) =>
        await _sender.Send(new ResetAgencySettingCommand(key, confirmRestrictedAccess));

    public Task<AgencyConfigurationDocument> ExportAsync() =>
        _sender.Send(new ExportAgencyConfigurationQuery());

    public Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone) =>
        _sender.Send(new PreviewAgencyConfigurationImportQuery(document, changeStateAndTimeZone));

    public Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) =>
        _sender.Send(new ImportAgencyConfigurationCommand(document, document.Sections, baseFingerprint, changeStateAndTimeZone));
}
