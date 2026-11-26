using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByArrest;

[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetChargesByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<RecordChargeDto>>;
