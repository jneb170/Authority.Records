using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.SeedCharges;

[RequiresPermission(Permissions.ChargeSeed)]
[Audited(AuditKind.Admin)]
public sealed record SeedChargesCommand(string JsonContent) : IRequest<ChargeSeedResult>;
