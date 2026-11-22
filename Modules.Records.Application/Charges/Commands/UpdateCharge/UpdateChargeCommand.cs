using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UpdateCharge;

[RequiresRole(RoleNames.Admin)]
public sealed record UpdateChargeCommand(
    Guid ChargeId,
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    string ChargeLevel,
    string? StateClass,
    bool IsCitationEligible,
    bool IsActive) : IRequest;
