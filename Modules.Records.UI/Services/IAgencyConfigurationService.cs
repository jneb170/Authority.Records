using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface IAgencyConfigurationService
{
    Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync();
    Task<AgencyConfigurationDto?> GetAsync(string key);

    /// <param name="confirmRestrictedAccess">The person confirmed what the change opens (roadmap 1.3R, R10); the server asks when it is needed.</param>
    Task SetAsync(string key, string value, bool confirmRestrictedAccess = false);
    Task DeleteAsync(string key);

    /// <summary>Every setting by area with its default and the agency's value (roadmap 1.26).</summary>
    Task<AgencySettingsView> GetSettingsAsync();

    /// <summary>Returns a setting to its recommended default; a required setting cannot be reset.</summary>
    /// <param name="confirmRestrictedAccess">As on <see cref="SetAsync"/>.</param>
    Task ResetAsync(string key, bool confirmRestrictedAccess = false);

    /// <summary>The agency's configuration as a file to import into another agency (roadmap 1.26).</summary>
    Task<AgencyConfigurationDocument> ExportAsync();

    /// <summary>What importing a configuration file would change in the agency, without changing it (roadmap 1.26).</summary>
    Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone);

    /// <summary>Applies a configuration file as its preview showed, all or nothing.</summary>
    Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone);
}

