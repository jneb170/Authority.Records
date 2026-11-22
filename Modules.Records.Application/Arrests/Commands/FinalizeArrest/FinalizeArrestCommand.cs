using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.FinalizeArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record FinalizeArrestCommand(Guid ArrestId) : IRequest;
