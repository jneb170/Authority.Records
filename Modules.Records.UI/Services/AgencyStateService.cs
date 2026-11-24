using MediatR;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Queries.GetAgencyStateSettings;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

/// <summary>
/// The active agency's state settings (<see cref="ConfigurationKeys.AgencyState"/> and the settings that
/// default from it), loaded once per circuit. Pages use it to show a state's forms and wording only to
/// agencies in that state. Server-side gates read the database themselves (see
/// <see cref="GetAgencyStateSettingsQuery"/>); this cache only decides what a page shows.
/// </summary>
public interface IAgencyStateService
{
    /// <summary>The loaded settings; <see cref="AgencyStateSettings.Unknown"/> until <see cref="GetAsync"/> has succeeded.</summary>
    AgencyStateSettings Current { get; }

    /// <summary>
    /// Loads the settings (no-op once loaded). Never throws: a failed load returns
    /// <see cref="AgencyStateSettings.Unknown"/>, which shows no state's features, and is retried next call.
    /// </summary>
    Task<AgencyStateSettings> GetAsync();

    /// <summary>Forgets the loaded settings, e.g. after they change or the active agency changes.</summary>
    void Reset();
}

public sealed class AgencyStateService(ISender sender, ILogger<AgencyStateService> logger) : IAgencyStateService
{
    private Task<(AgencyStateSettings Settings, bool Loaded)>? _loading;

    public AgencyStateSettings Current { get; private set; } = AgencyStateSettings.Unknown;

    public async Task<AgencyStateSettings> GetAsync()
    {
        var loading = _loading ??= LoadAsync();
        var (settings, loaded) = await loading;
        // Only a successful load is kept; a failure is tried again on the next call.
        if (!loaded && ReferenceEquals(_loading, loading))
            _loading = null;
        return settings;
    }

    public void Reset()
    {
        _loading = null;
        Current = AgencyStateSettings.Unknown;
    }

    private async Task<(AgencyStateSettings, bool)> LoadAsync()
    {
        try
        {
            Current = await sender.Send(new GetAgencyStateSettingsQuery());
            return (Current, true);
        }
        catch (Exception ex)
        {
            // Fail closed: a super user with no agency, or a failed lookup, sees no state's forms or statutes.
            logger.LogDebug(ex, "Could not load the agency state settings; showing no state-specific features.");
            Current = AgencyStateSettings.Unknown;
            return (Current, false);
        }
    }
}
