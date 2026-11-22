using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeactivateCharge;

[RequiresRole(RoleNames.Admin)]
public sealed record DeactivateChargeCommand(Guid ChargeId) : IRequest;
