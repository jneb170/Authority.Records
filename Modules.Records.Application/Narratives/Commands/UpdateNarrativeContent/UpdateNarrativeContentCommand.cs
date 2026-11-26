using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record UpdateNarrativeContentCommand(
    Guid NarrativeId,
    string Title,
    string Content) : IRequest;
