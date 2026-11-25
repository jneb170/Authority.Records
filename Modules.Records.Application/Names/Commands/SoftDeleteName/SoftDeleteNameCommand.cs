using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.SoftDeleteName;

[RequiresPermission(Permissions.NameDelete)]
public sealed record SoftDeleteNameCommand(Guid NameId) : IRequest;
