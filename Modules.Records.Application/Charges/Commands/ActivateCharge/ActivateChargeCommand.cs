using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.ActivateCharge;

[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.Charge, SubjectKey = nameof(ChargeId))]
public sealed record ActivateChargeCommand(Guid ChargeId) : IRequest;
