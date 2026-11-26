using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByCitation;

[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetChargesByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<RecordChargeDto>>;
