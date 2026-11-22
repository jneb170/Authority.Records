using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ArchiveArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ArchiveArrestCommand(Guid ArrestId) : IRequest;
