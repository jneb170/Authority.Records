using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A licence plate seen on a vehicle, with when it was on and the report that saw it (roadmap 1.9, D4).
/// A child of the shared <see cref="Vehicle"/>: every agency in the jurisdiction sees it, though only
/// the recording agency sees who recorded it, and a source report only when the reader may read it.
/// A plate entered in error is removed, never deleted.
/// </summary>
public sealed class VehiclePlate : Entity
{
    public const int CodeMaxLength = 10;
    public const int ExpiryYearsAhead = 20;

    public Guid VehicleId { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>Normalised: upper case letters and digits, 1 to 10 (NCIC LIC).</summary>
    public string Number { get; private set; } = string.Empty;

    /// <summary>The number with commonly misread characters folded together.</summary>
    public string LookAlikeKey { get; private set; } = string.Empty;

    /// <summary>The <c>State</c> picklist value (postal code); null means the state is unknown.</summary>
    public string? StateCode { get; private set; }

    public int? ExpiryYear { get; private set; }
    public bool IsNonExpiring { get; private set; }

    /// <summary>NCIC LIT.</summary>
    public string? PlateTypeCode { get; private set; }

    public DateTime? FromDate { get; private set; }
    public DateTime? ToDate { get; private set; }

    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public Guid RecordedByAgencyId { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }

    public bool IsRemoved => RemovedAtUtc.HasValue;

    /// <summary>
    /// Whether <paramref name="agencyId"/> may be shown the plate: a removed plate is its recording agency's only (D20), so
    /// what another agency is shown, and what it is refused for, treat it as a plate the vehicle never had.
    /// </summary>
    public bool IsVisibleTo(Guid agencyId) => !IsRemoved || RecordedByAgencyId == agencyId;

    /// <summary>On the vehicle now: not removed and not ended.</summary>
    public bool IsCurrent => !IsRemoved && ToDate is null;

    /// <summary>The day the plate counts from: its from date, or the day its agency recorded it.</summary>
    public DateTime CountsFrom(Func<Guid, TimeZoneInfo> zoneOf) =>
        FromDate ?? AgencyTimeZone.ToAgencyTime(RecordedAtUtc, zoneOf(RecordedByAgencyId)).Date;

    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    private VehiclePlate() { } // EF Core materialization

    internal static VehiclePlate Create(
        Guid vehicleId, Guid jurisdictionId, VehiclePlateDetails d, Guid userId, Guid agencyId, DateTime today)
    {
        var number = VehicleNumbers.NormalizePlate(d.Number)
            ?? throw new DomainException("vehicle.plate", "A plate number must have at least one letter or digit.");
        if (number.Length > VehicleNumbers.PlateMaxLength)
            throw new DomainException("vehicle.plate",
                $"A plate number cannot have more than {VehicleNumbers.PlateMaxLength} letters and digits.");

        var state = string.IsNullOrWhiteSpace(d.StateCode) ? null : d.StateCode.Trim().ToUpperInvariant();
        if (state is null && !d.StateUnknown)
            throw new DomainException("vehicle.plate.state", "Give the plate's state, or say it is unknown.");
        if (state is not null && d.StateUnknown)
            throw new DomainException("vehicle.plate.state", "A plate cannot have a state and an unknown state.");
        if (state?.Length > CodeMaxLength)
            throw new DomainException("vehicle.plate.state", $"The state code cannot be longer than {CodeMaxLength} characters.");

        if (d.IsNonExpiring && d.ExpiryYear is not null)
            throw new DomainException("vehicle.plate.expiry", "A non-expiring plate has no expiry year.");
        var todayDate = today.Date;
        if (d.ExpiryYear is { } year && (year < Vehicle.EarliestModelYear || year > todayDate.Year + ExpiryYearsAhead))
            throw new DomainException("vehicle.plate.expiry",
                $"The expiry year must be from {Vehicle.EarliestModelYear} to {ExpiryYearsAhead} years ahead.");

        var type = string.IsNullOrWhiteSpace(d.PlateTypeCode) ? null : d.PlateTypeCode.Trim().ToUpperInvariant();
        if (type?.Length > CodeMaxLength)
            throw new DomainException("vehicle.plate.type", $"The plate type code cannot be longer than {CodeMaxLength} characters.");

        var from = d.FromDate?.Date;
        var to = d.ToDate?.Date;
        if (from > todayDate || to > todayDate)
            throw new DomainException("vehicle.plate.dates", "A plate's dates cannot be after today.");
        if (from is not null && to is not null && to < from)
            throw new DomainException("vehicle.plate.dates", "A plate cannot come off before it went on.");

        return new VehiclePlate
        {
            Id = Guid.NewGuid(),
            VehicleId = vehicleId,
            JurisdictionId = jurisdictionId,
            Number = number,
            LookAlikeKey = VehicleNumbers.LookAlikeKey(number)!,
            StateCode = state,
            ExpiryYear = d.ExpiryYear,
            IsNonExpiring = d.IsNonExpiring,
            PlateTypeCode = type,
            FromDate = from,
            ToDate = to,
            SourceOwnerType = d.Source?.OwnerType,
            SourceOwnerId = d.Source?.OwnerId,
            RecordedAtUtc = DateTime.UtcNow,
            RecordedByUserId = userId,
            RecordedByAgencyId = agencyId
        };
    }

    internal void End(DateTime toDate, DateTime today)
    {
        if (IsRemoved)
            throw new DomainException("vehicle.plate.removed", "A removed plate cannot be changed.");
        // The plate's history is kept, never rewritten (D4): a wrong end date is corrected by removing the plate
        // and recording it again.
        if (ToDate is not null)
            throw new DomainException("vehicle.plate.ended", "This plate has already come off the vehicle.");
        var to = toDate.Date;
        if (to > today.Date)
            throw new DomainException("vehicle.plate.dates", "A plate's dates cannot be after today.");
        if (FromDate is { } from && to < from)
            throw new DomainException("vehicle.plate.dates", "A plate cannot come off before it went on.");
        ToDate = to;
    }

    internal void MarkRemoved(Guid userId)
    {
        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
    }
}
