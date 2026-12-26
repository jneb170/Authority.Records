using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;

/// <summary>Creates or updates a configuration entry for the current agency.</summary>
/// <param name="Locked">
/// Whether the value stops the agency's roles and people from having their own (roadmap 3.11, D20), for a setting one of them may
/// hold; null leaves the lock as it is.
/// </param>
/// <param name="ConfirmRestrictedAccess">Confirms the restricted access that taking <c>OrganizationScope</c> back to the whole agency
/// gives (roadmap 1.3R, R10); without it such a change is refused (<see cref="Roles.ConfirmationRequiredException"/>). No other setting asks.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyConfigurationCommand(
    string Key, string Value, bool? Locked = null, bool ConfirmRestrictedAccess = false) : IRequest<Guid>, ISometimesPrivileged
{
    // Roadmap 1.5 PR 7b, D19. A key that is no setting, or one this command never writes, is refused whatever the password.
    bool ISometimesPrivileged.IsPrivileged => PrivilegedSettings.IsForAgency(Key);

    string? ISometimesPrivileged.HandlerAlsoRequires => SettingsCatalog.Find(Key)?.Permission;
}
