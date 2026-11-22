using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.SeedCharges;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SeedChargesCommand(string JsonContent) : IRequest<ChargeSeedResult>;
