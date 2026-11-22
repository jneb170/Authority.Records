using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RestoreArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record RestoreArrestCommand(Guid ArrestId) : IRequest;
