using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeleteCharge;

[RequiresRole(RoleNames.Admin)]
public sealed record DeleteChargeCommand(Guid ChargeId) : IRequest;
