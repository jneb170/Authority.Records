using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RestoreNarrative;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record RestoreNarrativeCommand(Guid NarrativeId) : IRequest;
