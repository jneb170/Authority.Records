using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record UpdateNarrativeContentCommand(
    Guid NarrativeId,
    string Title,
    string Content,
    // 1.25 PR 5: the version of the narrative the screen read; a save over a newer one is refused. Null: not checked.
    Guid? ExpectedVersion = null) : IRequest;
