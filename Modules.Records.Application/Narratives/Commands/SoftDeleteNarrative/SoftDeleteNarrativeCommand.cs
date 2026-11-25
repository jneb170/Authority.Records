using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

[RequiresPermission(Permissions.RecordsDelete)]
public sealed record SoftDeleteNarrativeCommand(Guid NarrativeId) : IRequest;
