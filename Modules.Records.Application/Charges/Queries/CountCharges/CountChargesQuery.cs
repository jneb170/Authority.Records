using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.CountCharges;

[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record CountChargesQuery(bool IncludeInactive = false) : IRequest<int>;
