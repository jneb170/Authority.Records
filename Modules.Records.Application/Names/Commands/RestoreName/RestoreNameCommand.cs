using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.RestoreName;

[RequiresPermission(Permissions.NameDelete)]
public sealed record RestoreNameCommand(Guid NameId) : IRequest;
