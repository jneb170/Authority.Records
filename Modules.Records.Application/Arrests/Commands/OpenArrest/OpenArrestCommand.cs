using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.OpenArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record OpenArrestCommand(Guid ArrestId) : IRequest;
