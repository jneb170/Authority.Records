using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByIncident;

[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetChargesByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<RecordChargeDto>>;
