using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

[RequiresPermission(Permissions.RecordsDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record SoftDeleteNarrativeCommand(Guid NarrativeId) : IRequest;
