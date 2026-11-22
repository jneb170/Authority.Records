using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.CreateNarrative;

/// <summary>Creates a narrative document and links it to an owner (Incident/Arrest/Citation).</summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record CreateNarrativeCommand(
    string OwnerType,
    Guid OwnerId,
    string Title,
    string Content) : IRequest<long>, IRateLimitedCommand;
