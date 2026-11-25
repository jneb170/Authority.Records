using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.SeedCharges;

[RequiresPermission(Permissions.ChargeSeed)]
public sealed record SeedChargesCommand(string JsonContent) : IRequest<ChargeSeedResult>;
