using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RestoreNarrative;

[RequiresPermission(Permissions.RecordsDelete)]
public sealed record RestoreNarrativeCommand(Guid NarrativeId) : IRequest;
