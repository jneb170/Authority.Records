using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record AcquireNarrativeLockCommand(Guid NarrativeId) : IRequest;
