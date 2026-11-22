using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.ActivateCharge;

[RequiresRole(RoleNames.Admin)]
public sealed record ActivateChargeCommand(Guid ChargeId) : IRequest;
