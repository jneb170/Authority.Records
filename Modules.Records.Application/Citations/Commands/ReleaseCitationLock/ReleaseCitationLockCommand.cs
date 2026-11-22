using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.ReleaseCitationLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ReleaseCitationLockCommand(Guid CitationId) : IRequest;
