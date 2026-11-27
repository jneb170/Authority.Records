using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// One property item (roadmap 1.10). Codes come with labels resolved for the reader: NIBRS meanings
/// from the national list, NCIC labels from the reader's agency picklist (falling back to the code).
/// Who entered the item and when is shown only to the agency that entered it (D16); another agency
/// sees null. Who changed it last is not shown at all: it may be another agency's user, and the
/// item does not record whose. The audit log has every change. <c>ReportedStolenBy</c> names the
/// other agencies that tell their neighbours they reported the item stolen (D10); empty otherwise.
/// </summary>
public sealed record PropertyItemDto(
    Guid Id,
    long RecordNumber,
    string PropertyDescriptionCode,
    string PropertyDescriptionLabel,
    bool IsIdentifiable,
    string? ArticleTypeCode,
    string? ArticleTypeLabel,
    string? Make,
    string? Model,
    string SerialNumberState,
    string? SerialNumber,
    string? SerialNumberNormalized,
    string? OwnerAppliedNumber,
    string? Color,
    string? Size,
    string? Description,
    string? GunTypeCode,
    string? GunTypeLabel,
    string? GunMakeCode,
    string? GunMakeLabel,
    string? Caliber,
    decimal? BarrelLength,
    string? Finish,
    string? Importer,
    bool IsLocked,
    Guid? LockedByUserId,
    bool EnteredByYourAgency,
    Guid? CreatedBy,
    DateTime? CreatedAtUtc,
    IReadOnlyList<string>? ReportedStolenBy = null,
    Guid? VehicleId = null,
    PropertyVehicleSummaryDto? Vehicle = null,
    bool VehicleWithheld = false) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.PropertyItem, Id, RecordNumber);

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. Read from the record itself by <c>RecordVersionBehavior</c>, so every answer that carries
    /// the record has it.
    /// </summary>
    public Guid Version { get; init; }
}

/// <summary>
/// The vehicle index record a vehicle-coded item names (roadmap 1.9 D24), as much as a property screen shows of it.
/// Given only to a caller who may read the vehicle index and can see the vehicle; otherwise the item's
/// <c>VehicleId</c> and this are null and <c>VehicleWithheld</c> is true (the item names a vehicle the caller cannot see:
/// no vehicle.read, another agency's vehicle with no identifier, or a deleted one), which says no more than that, so a
/// screen can leave the fields the vehicle governs read-only. Carries no VIN or plate: those are the vehicle's page's.
/// </summary>
public sealed record PropertyVehicleSummaryDto(
    Guid Id,
    long RecordNumber,
    int? ModelYear,
    string? MakeCode,
    string? MakeLabel,
    string? Model);

/// <summary>A row of the property list. The same visibility as <see cref="PropertyItemDto"/>, the vehicle's included.</summary>
public sealed record PropertyItemListItemDto(
    Guid Id,
    long RecordNumber,
    string PropertyDescriptionCode,
    string PropertyDescriptionLabel,
    bool IsIdentifiable,
    string? ArticleTypeCode,
    string? Make,
    string? Model,
    string SerialNumberState,
    string? SerialNumber,
    string? Color,
    bool IsLocked,
    Guid? VehicleId = null,
    PropertyVehicleSummaryDto? Vehicle = null,
    bool VehicleWithheld = false) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.PropertyItem, Id, RecordNumber);
}

/// <summary>
/// An existing item that may be the item being entered, with the evidence. Carries no serial or
/// owner-applied number: the evidence says that they match, never what they are.
/// </summary>
public sealed record PropertyMatchCandidateDto(
    Guid PropertyItemId,
    long RecordNumber,
    string PropertyDescriptionCode,
    string PropertyDescriptionLabel,
    string? Make,
    string? Model,
    int Score,
    MatchStrength Strength,
    bool HasConflicts,
    IReadOnlyList<MatchEvidenceDto> Evidence,
    IReadOnlyList<string>? ReportedStolenBy = null) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.PropertyItem, PropertyItemId, RecordNumber);
}
