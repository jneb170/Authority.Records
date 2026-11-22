using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ArchiveArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ArchiveArrestCommand(Guid ArrestId) : IRequest;
