using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateInvolvement;

/// <summary>
/// Changes an involvement's role or date, for any index. A new role gets the next sequence
/// number for that role on the report.
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UpdateInvolvementCommand(
    string IndexType,
    Guid InvolvementId,
    Guid RoleId,
    DateTime? InvolvedOn) : IRequest;
