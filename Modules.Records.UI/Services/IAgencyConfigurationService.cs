using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

public interface IAgencyConfigurationService
{
    Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync();
    Task<AgencyConfigurationDto?> GetAsync(string key);

    /// <summary>
    /// The settings a client behaves by, each resolved through <c>AgencySettings</c> as the settings catalog reads it
    /// (the same values <c>GET /api/v1/agency/settings</c> gives the React screens).
    /// </summary>
    Task<Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientSettingsDto> GetClientSettingsAsync();
    Task SetAsync(string key, string value);
    Task DeleteAsync(string key);

    /// <summary>Every setting by area with its default and the agency's value (roadmap 1.26).</summary>
    Task<AgencySettingsView> GetSettingsAsync();

    /// <summary>Returns a setting to its recommended default; a required setting cannot be reset.</summary>
    Task ResetAsync(string key);

    /// <summary>The agency's configuration as a file to import into another agency (roadmap 1.26).</summary>
    Task<AgencyConfigurationDocument> ExportAsync();

    /// <summary>What importing a configuration file would change in the agency, without changing it (roadmap 1.26).</summary>
    Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone);

    /// <summary>Applies a configuration file as its preview showed, all or nothing.</summary>
    Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone);

    /// <summary>
    /// Atomically reserves and returns the next formatted IncidentNum for the current agency.
    /// </summary>
    Task<string> GenerateIncidentNumAsync();

    /// <summary>
    /// Atomically reserves and returns the next formatted ArrestNum for the current agency.
    /// </summary>
    Task<string> GenerateArrestNumAsync();

    /// <summary>
    /// Atomically reserves and returns the next formatted CitationNum for the current agency.
    /// </summary>
    Task<string> GenerateCitationNumAsync();
}

