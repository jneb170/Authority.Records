using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.CreateCharge;

/// <summary>Creates an agency-defined catalog row (ordinances, local rows). DPS rows come from the importer.</summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record CreateChargeCommand(
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    OffenseLevel OffenseLevel,
    bool IsCitationEligible,
    bool IsActive = true,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null) : IRequest<Guid>;
