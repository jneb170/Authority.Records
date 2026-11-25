using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToArrest;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record LinkChargeToArrestCommand(Guid ArrestId, Guid ChargeId) : IRequest;
