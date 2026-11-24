using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

/// <summary>
/// The active agency's state settings (<see cref="ConfigurationKeys.AgencyState"/> and the settings that
/// default from it), loaded once per circuit. Pages use it to show a state's forms and wording only to
/// agencies in that state.
/// </summary>
public interface IAgencyStateService
{
    /// <summary>The loaded settings; the defaults until <see cref="GetAsync"/> has completed.</summary>
    AgencyStateSettings Current { get; }

    /// <summary>Loads the settings (no-op once loaded). Never throws: falls back to the defaults.</summary>
    Task<AgencyStateSettings> GetAsync();

    /// <summary>Forgets the loaded settings, e.g. after they change or the active agency changes.</summary>
    void Reset();
}

public sealed class AgencyStateService(IAgencyConfigurationService configService, ILogger<AgencyStateService> logger) : IAgencyStateService
{
    private Task<AgencyStateSettings>? _loading;

    public AgencyStateSettings Current { get; private set; } = AgencyStateSettings.From(null, null, null);

    public Task<AgencyStateSettings> GetAsync() => _loading ??= LoadAsync();

    public void Reset() => _loading = null;

    private async Task<AgencyStateSettings> LoadAsync()
    {
        try
        {
            var state = await configService.GetAsync(ConfigurationKeys.AgencyState);
            var age = await configService.GetAsync(ConfigurationKeys.AdultCriminalAge);
            var law = await configService.GetAsync(ConfigurationKeys.CaseFilingDisclosureLaw);
            Current = AgencyStateSettings.From(state?.Value, age?.Value, law?.Value);
        }
        catch (Exception ex)
        {
            // Super users have no agency, and a failed lookup must never break rendering.
            logger.LogDebug(ex, "Could not load the agency state settings; using the defaults.");
            Current = AgencyStateSettings.From(null, null, null);
        }

        return Current;
    }
}
