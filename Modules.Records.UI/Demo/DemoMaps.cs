using MediatR;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's maps. The demo region's Google Maps key comes from <see cref="ApiKeyConfigKey"/> (<c>Demo__GoogleMapsApiKey</c>
/// in app.env on the demo host) and is written at every start, so a database a deploy keeps gets it as one just reset does.
/// With the setting empty nothing is written: a key already stored stays, and a region with none shows no maps.
/// <para>
/// The key is a credential, though a browser one that every map page is sent: it is never logged, and the change row says only
/// that it was set or replaced.
/// </para>
/// </summary>
internal static class DemoMaps
{
    public const string ApiKeyConfigKey = "Demo:GoogleMapsApiKey";

    /// <summary>
    /// The scope's user is the demo admin (<see cref="DemoDataset.SeedAsync"/>), who does not hold the region's permission, so
    /// the handler is called directly, outside the request pipeline, as in <see cref="DemoRegion"/>. It writes nothing when the
    /// key is the one already stored.
    /// </summary>
    public static async Task EnsureApiKeyAsync(IServiceProvider sp, CancellationToken cancellationToken = default)
    {
        var apiKey = sp.GetRequiredService<IConfiguration>()[ApiKeyConfigKey];
        if (string.IsNullOrWhiteSpace(apiKey))
            return;

        await sp.GetRequiredService<IRequestHandler<UpdateJurisdictionGoogleMapsApiKeyCommand>>()
            .Handle(new UpdateJurisdictionGoogleMapsApiKeyCommand(apiKey), cancellationToken);
    }
}
