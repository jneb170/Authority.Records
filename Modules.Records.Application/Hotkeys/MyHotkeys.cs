using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Hotkeys;

/// <summary>
/// The keys the signed-in person presses (roadmap 5.3; 3.11, D25): their own, unless a lock or another action's keys put one
/// aside, over their agency's. They see and change their own among their other settings (<c>Configurations/Mine</c>).
/// </summary>
internal static class MyHotkeys
{
    /// <param name="settings">Their agency's settings, which the caller has read already.</param>
    public static async Task<ClientHotkeysDto> InUseAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, AgencySettings settings,
        CancellationToken cancellationToken)
    {
        var mine = await MySettings.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken, settings);
        return new ClientHotkeysDto(
            mine.Effective(ConfigurationKeys.HotkeyNew)!, mine.Effective(ConfigurationKeys.HotkeyModify)!,
            mine.Effective(ConfigurationKeys.HotkeySave)!, mine.Effective(ConfigurationKeys.HotkeyRelease)!);
    }
}
