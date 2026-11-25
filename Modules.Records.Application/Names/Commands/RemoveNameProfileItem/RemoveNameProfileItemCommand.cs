using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.RemoveNameProfileItem;

/// <summary>
/// Removes one row of a name's repeating detail. The row is kept with who removed it and when;
/// it stops showing as current detail.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
public sealed record RemoveNameProfileItemCommand(Guid NameId, string Kind, Guid ItemId) : IRequest;
