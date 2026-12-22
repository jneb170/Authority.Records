using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;

/// <summary>Creates or updates a configuration entry for the current agency.</summary>
/// <param name="Locked">
/// Whether the value stops the agency's roles and people from having their own (roadmap 3.11, D20), for a setting one of them may
/// hold; null leaves the lock as it is.
/// </param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyConfigurationCommand(string Key, string Value, bool? Locked = null) : IRequest<Guid>;
