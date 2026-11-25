using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeactivateCharge;

[RequiresPermission(Permissions.AdminCharges)]
public sealed record DeactivateChargeCommand(Guid ChargeId) : IRequest;
