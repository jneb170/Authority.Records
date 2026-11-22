using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RestoreArrest;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreArrestCommand(Guid ArrestId) : IRequest;
