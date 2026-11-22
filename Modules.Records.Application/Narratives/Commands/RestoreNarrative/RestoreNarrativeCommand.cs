using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RestoreNarrative;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreNarrativeCommand(Guid NarrativeId) : IRequest;
