using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.UpdateCharge;

/// <summary>Edits an agency-defined catalog row. Rows imported from the DPS list are read-only.</summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.Charge, SubjectKey = nameof(ChargeId))]
public sealed record UpdateChargeCommand(
    Guid ChargeId,
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    OffenseLevel OffenseLevel,
    bool IsCitationEligible,
    bool IsActive,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null) : IRequest;
