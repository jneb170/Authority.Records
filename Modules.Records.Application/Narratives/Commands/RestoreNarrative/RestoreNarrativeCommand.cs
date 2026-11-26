using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RestoreNarrative;

[RequiresPermission(Permissions.RecordsDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record RestoreNarrativeCommand(Guid NarrativeId) : IRequest;
