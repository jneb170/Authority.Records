using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record RenewNarrativeLockCommand(Guid NarrativeId) : IRequest;
