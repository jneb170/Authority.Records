using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;

/// <summary>
/// Removes an index entry from a report. The involvement is kept as history (who unlinked it
/// and when) and drops out of every involvement list.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
public sealed record UnlinkInvolvementCommand(string IndexType, Guid InvolvementId) : IRequest;
