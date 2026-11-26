using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.LinkLocationInvolvement;

/// <summary>
/// Links a Master Location Index entry to a report in a role (occurred at, arrest location, ...).
/// Returns the involvement id; linking the same location in the same role again returns the
/// existing one. Like the other report links, it does not require the report's lock.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkLocationInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid LocationId,
    Guid RoleId,
    DateTime? InvolvedOn = null) : IRequest<Guid>;
