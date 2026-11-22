using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CloseArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record CloseArrestCommand(Guid ArrestId, bool Force = false) : IRequest;
