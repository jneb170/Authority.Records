using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ArchiveArrest;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record ArchiveArrestCommand(Guid ArrestId) : IRequest;
