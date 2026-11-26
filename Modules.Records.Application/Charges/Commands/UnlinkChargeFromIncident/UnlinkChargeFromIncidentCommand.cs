using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromIncident;

[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record UnlinkChargeFromIncidentCommand(Guid IncidentId, Guid ChargeId) : IRequest;
