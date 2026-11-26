using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.UpdateNameAutoLinking;

/// <summary>
/// Switches automatic linking of new names on or off for the current jurisdiction. When on, a
/// new person whose FBI number exactly matches one existing person is linked to that person
/// instead of being created again. Off by default (master indices specification, section 11).
/// </summary>
[RequiresPermission(Permissions.AdminNameIndex)]
[Audited(AuditKind.Admin)]
public sealed record UpdateNameAutoLinkingCommand(bool Enabled) : IRequest;
