using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SoftDeleteNarrativeCommand(Guid NarrativeId) : IRequest;
