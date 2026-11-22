using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record SoftDeleteArrestCommand(Guid ArrestId) : IRequest;
