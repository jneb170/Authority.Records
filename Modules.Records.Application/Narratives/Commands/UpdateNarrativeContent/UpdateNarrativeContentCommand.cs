using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record UpdateNarrativeContentCommand(
    Guid NarrativeId,
    string Title,
    string Content) : IRequest;
