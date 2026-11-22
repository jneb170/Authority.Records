using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CloseArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record CloseArrestCommand(Guid ArrestId, bool Force = false) : IRequest;
