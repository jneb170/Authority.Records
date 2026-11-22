using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.AcquireCitationLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record AcquireCitationLockCommand(Guid CitationId) : IRequest;
