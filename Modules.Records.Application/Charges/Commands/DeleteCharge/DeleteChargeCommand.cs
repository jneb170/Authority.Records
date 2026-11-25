using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeleteCharge;

[RequiresPermission(Permissions.AdminCharges)]
public sealed record DeleteChargeCommand(Guid ChargeId) : IRequest;
