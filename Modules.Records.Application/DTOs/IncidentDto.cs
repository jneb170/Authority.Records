using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// Read-side projection of an Incident.
/// Editable fields live in <see cref="IncidentDetails"/> — this record never changes for new fields.
/// </summary>
public sealed record IncidentDto(
    Guid            Id,
    long            RecordNumber,
    Guid            JurisdictionId,
    Guid            AgencyId,
    IncidentDetails Details,
    string          Status,
    bool            IsDeleted,
    bool            IsLocked,
    Guid?           LockedByUserId,
    int             ArrestCount,
    int             CitationCount,
    Guid            CreatedBy,
    Guid?           ModifiedBy,
    DateTime        CreatedAtUtc,
    DateTime        UpdatedAtUtc,
    Guid?           LocationId = null,
    DateTime?       OccurredOn = null,
    string?         VoidReason = null,
    DateTime?       VoidedAtUtc = null,
    Guid?           VoidedByUserId = null,
    string?         ReopenReason = null,
    DateTime?       ReopenedAtUtc = null,
    Guid?           ReopenedByUserId = null)
{
    /// <summary>True when the incident was voided (issue #122).</summary>
    public bool IsVoided => Status == nameof(Modules.Records.Domain.Common.RecordStatus.Voided);
}
