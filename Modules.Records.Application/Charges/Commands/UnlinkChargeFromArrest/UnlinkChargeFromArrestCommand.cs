using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromArrest;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record UnlinkChargeFromArrestCommand(Guid ArrestId, Guid ChargeId) : IRequest;
