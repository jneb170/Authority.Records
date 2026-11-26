using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SoftDeleteCitation;

[RequiresPermission(Permissions.CitationDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record SoftDeleteCitationCommand(Guid CitationId) : IRequest;
