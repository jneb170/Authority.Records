using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// What a vehicle is, as a create or save request carries it (roadmap 1.9). The VIN and owner-applied number are
/// kept out of the audit trail's criteria as tokens (D21): the audit trail records requests, and a VIN identifies
/// a vehicle and, through its registration, a person.
/// </summary>
public sealed record VehicleDetailsInput
{
    public string VinState { get; init; } = Modules.Records.Domain.Common.VehicleVinStates.Unknown;

    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)]
    public string? Vin { get; init; }

    public int? ModelYear { get; init; }
    public string? MakeCode { get; init; }
    public string? ModelCode { get; init; }
    public string? Model { get; init; }
    public string? StyleCode { get; init; }
    public string? PrimaryColorCode { get; init; }
    public string? SecondaryColorCode { get; init; }
    public string? VehicleTypeCode { get; init; }

    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)]
    public string? OwnerAppliedNumber { get; init; }

    /// <summary>Free text; it can hold anything an officer typed, so only that it was given is recorded.</summary>
    [AuditRedact(AuditMask.Omit)]
    public string? Features { get; init; }

    public VehicleDetails ToDetails() => new()
    {
        VinState = VinState,
        Vin = Vin,
        ModelYear = ModelYear,
        MakeCode = MakeCode,
        ModelCode = ModelCode,
        Model = Model,
        StyleCode = StyleCode,
        PrimaryColorCode = PrimaryColorCode,
        SecondaryColorCode = SecondaryColorCode,
        VehicleTypeCode = VehicleTypeCode,
        OwnerAppliedNumber = OwnerAppliedNumber,
        Features = Features
    };
}

/// <summary>
/// A vehicle as the reader may see it (roadmap 1.9). Codes with the reader's labels; who created the vehicle,
/// and what from, only for the agency that entered it (D20).
/// </summary>
public sealed record VehicleDto(
    Guid Id,
    long RecordNumber,
    string VinState,
    string? Vin,
    IReadOnlyList<string> VinWarnings,
    bool IsIdentified,
    int? ModelYear,
    string? MakeCode,
    string? MakeLabel,
    string? ModelCode,
    string? Model,
    string? StyleCode,
    string? StyleLabel,
    string? PrimaryColorCode,
    string? PrimaryColorLabel,
    string? SecondaryColorCode,
    string? SecondaryColorLabel,
    string? VehicleTypeCode,
    string? VehicleTypeLabel,
    string? OwnerAppliedNumber,
    string? Features,
    IReadOnlyList<VehiclePlateDto> Plates,
    bool IsLocked,
    Guid? LockedByUserId,
    bool EnteredByYourAgency,
    Guid? CreatedBy,
    DateTime? CreatedAtUtc,
    string? CreatedFromOwnerType,
    Guid? CreatedFromOwnerId) : IAuditSubject
{
    /// <summary>
    /// The vehicle's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a details save; a save
    /// over a newer one is refused. Read from the record itself by <c>RecordVersionBehavior</c>. Plates are saved by
    /// their own requests and do not move it.
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// The people linked to the vehicle (D5): every agency's, removed ones only to the agency that recorded them. Null,
    /// withheld rather than empty, when the reader may not read the name index.
    /// </summary>
    public IReadOnlyList<VehiclePersonLinkDto>? PersonLinks { get; init; }

    /// <summary>What other agencies let it be known of the vehicle's status (D7); the reader's own is in the status history.</summary>
    public IReadOnlyList<VehicleStatusNoticeDto> StatusNotices { get; init; } = [];

    public AuditSubject GetAuditSubject() => new(AuditSubjects.Vehicle, Id, RecordNumber);
}

/// <summary>
/// A person linked to a vehicle (D5) and who the person is in the name index (null when the name is no longer there to
/// read). Who recorded the link, and the report it came from (its type included), only when the reader's agency
/// recorded it and may read that report (D20).
/// </summary>
public sealed record VehiclePersonLinkDto(
    Guid Id,
    Guid NameId,
    long? NameRecordNumber,
    string? NameType,
    string? LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    string Role,
    string RoleLabel,
    string Basis,
    string BasisLabel,
    DateTime? FromDate,
    DateTime? ToDate,
    bool IsCurrent,
    bool IsRemoved,
    bool RecordedByYourAgency,
    Guid? RecordedByUserId,
    DateTime? RecordedAtUtc,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    // Set when the name was merged into another (a merge leaves a link where the survivor already held the role): the
    // survivor's record number, so the screen can say the two are one person.
    long? MergedIntoNameRecordNumber = null);

/// <summary>Another agency's status on a vehicle, as its notice setting lets it be known (D7): the status and the agency, nothing else.</summary>
public sealed record VehicleStatusNoticeDto(string Status, string StatusLabel, string AgencyName);

/// <summary>
/// One of the reader's agency's status entries on a vehicle (D6). The source report only when the reader may read it.
/// Removed entries stay in the history, shown as removed.
/// </summary>
public sealed record VehicleStatusEntryDto(
    Guid Id,
    Guid StatusId,
    string? Status,
    string? StatusLabel,
    DateTime EffectiveDate,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    string? Remarks,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc,
    bool IsRemoved,
    Guid? RemovedByUserId,
    DateTime? RemovedAtUtc,
    string? RemovedReason);

/// <summary>A vehicle's status history as the reader's agency sees it: its own entries, newest first, and other agencies' notices.</summary>
public sealed record VehicleStatusHistoryDto(
    Guid VehicleId,
    long RecordNumber,
    IReadOnlyList<VehicleStatusEntryDto> Entries,
    IReadOnlyList<VehicleStatusNoticeDto> Notices) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Vehicle, VehicleId, RecordNumber);
}

/// <summary>
/// A plate on a vehicle. Who recorded it, and the report it came from (its type included), only when the
/// reader's agency recorded it and may read that report (D20). Removed plates go only to the agency that
/// recorded them.
/// </summary>
public sealed record VehiclePlateDto(
    Guid Id,
    string Number,
    string? StateCode,
    string? StateLabel,
    int? ExpiryYear,
    bool IsNonExpiring,
    string? PlateTypeCode,
    string? PlateTypeLabel,
    DateTime? FromDate,
    DateTime? ToDate,
    bool IsCurrent,
    bool IsRemoved,
    bool RecordedByYourAgency,
    Guid? RecordedByUserId,
    DateTime? RecordedAtUtc,
    string? SourceOwnerType,
    Guid? SourceOwnerId);

/// <summary>A row of the vehicle list.</summary>
public sealed record VehicleListItemDto(
    Guid Id,
    long RecordNumber,
    string VinState,
    string? Vin,
    bool HasVinWarnings,
    bool IsIdentified,
    int? ModelYear,
    string? MakeCode,
    string? MakeLabel,
    string? Model,
    string? StyleCode,
    string? PrimaryColorCode,
    string? PrimaryColorLabel,
    string? SecondaryColorCode,
    string? VehicleTypeCode,
    string? CurrentPlateNumber,
    string? CurrentPlateStateCode,
    bool IsLocked,
    Guid? LockedByUserId,
    DateTime UpdatedAtUtc) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Vehicle, Id, RecordNumber);
}

/// <summary>A plate as entered on a create or a plate command.</summary>
public sealed record VehiclePlateInput(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.PlateNumber)] string? Number,
    string? StateCode,
    bool StateUnknown,
    int? ExpiryYear,
    bool IsNonExpiring,
    string? PlateTypeCode,
    DateTime? FromDate,
    DateTime? ToDate,
    string? SourceOwnerType,
    Guid? SourceOwnerId);

/// <summary>
/// A vehicle that may be the one described (roadmap 1.9, D11), for search before create and cross-references. It
/// carries no VIN, plate or owner-applied number: the evidence says what matched, and opening the vehicle shows the
/// rest to a reader allowed to see it.
/// </summary>
public sealed record VehicleMatchCandidateDto(
    Guid VehicleId,
    long RecordNumber,
    int? ModelYear,
    string? MakeCode,
    string? MakeLabel,
    string? Model,
    string? StyleCode,
    string? PrimaryColorCode,
    string? PrimaryColorLabel,
    string? VehicleTypeCode,
    int Score,
    Modules.Records.Domain.Matching.MatchStrength Strength,
    bool HasConflicts,
    IReadOnlyList<MatchEvidenceDto> Evidence) : IAuditSubject
{
    /// <summary>What other agencies let it be known of the candidate's status (D7).</summary>
    public IReadOnlyList<VehicleStatusNoticeDto> StatusNotices { get; init; } = [];

    public AuditSubject GetAuditSubject() => new(AuditSubjects.Vehicle, VehicleId, RecordNumber);
}
