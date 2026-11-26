using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativeById;

[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Narrative, SubjectKey = nameof(Id))]
public sealed record GetNarrativeByIdQuery(Guid Id) : IRequest<NarrativeDto?>;
