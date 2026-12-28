using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo region's own settings (roadmap 3.11 PR 6): one default and one lock, so an administrator of the demo agency sees
/// "Set by the region" and "Locked by the region" on Agency Settings. Neither changes how the demo works: nobody stays signed
/// in for ten hours, and the close rule is held at what it is by default.
/// </summary>
internal static class DemoRegion
{
    internal static readonly (string Key, string Value, bool Locked)[] Settings =
    [
        // Two hours under the product's default, as a county with stricter rules than the policy's has it. An agency may set its own.
        (ConfigurationKeys.SessionAbsoluteLimitHours, "10", false),
        (ConfigurationKeys.MustCloseAllArrests, AttachmentSettingValues.Off, true),
    ];

    /// <summary>
    /// Sets what the region never had a value of; one taken away since stays away. The scope's user is the demo admin
    /// (<see cref="DemoDataset.SeedAsync"/>), who does not hold the region's permission, so the handler is called directly,
    /// outside the request pipeline, as the seeder does for the agencies' defaults. It writes the change row all the same.
    /// </summary>
    public static async Task EnsureSettingsAsync(IServiceProvider sp, Guid jurisdictionId, CancellationToken cancellationToken = default)
    {
        var held = await RegionSettingRows.LoadAsync(
            sp.GetRequiredService<IApplicationDbContext>(), jurisdictionId, [.. Settings.Select(s => s.Key)], cancellationToken);
        foreach (var (key, value, locked) in Settings.Where(s => !held.EverHeld(s.Key)))
            await sp.GetRequiredService<IRequestHandler<SetRegionSettingCommand>>()
                .Handle(new SetRegionSettingCommand(key, value, locked), cancellationToken);
    }
}
