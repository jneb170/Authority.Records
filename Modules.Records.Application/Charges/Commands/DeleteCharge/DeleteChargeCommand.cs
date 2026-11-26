using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeleteCharge;

[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.Charge, SubjectKey = nameof(ChargeId))]
public sealed record DeleteChargeCommand(Guid ChargeId) : IRequest;
