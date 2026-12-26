using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;

/// <summary>Soft-deletes a configuration entry by key for the current agency.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record DeleteAgencyConfigurationCommand(string Key) : IRequest, ISometimesPrivileged
{
    // Roadmap 1.5 PR 7b, D19. See SetAgencyConfigurationCommand.
    bool ISometimesPrivileged.IsPrivileged => PrivilegedSettings.IsForAgency(Key);

    string? ISometimesPrivileged.HandlerAlsoRequires => SettingsCatalog.Find(Key)?.Permission;
}
