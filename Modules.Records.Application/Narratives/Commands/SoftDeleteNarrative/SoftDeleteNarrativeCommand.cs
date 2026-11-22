using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record SoftDeleteNarrativeCommand(Guid NarrativeId) : IRequest;
