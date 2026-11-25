using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.ActivateCharge;

[RequiresPermission(Permissions.AdminCharges)]
public sealed record ActivateChargeCommand(Guid ChargeId) : IRequest;
