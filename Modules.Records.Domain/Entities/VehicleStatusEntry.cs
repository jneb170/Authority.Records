using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One agency's entry in a vehicle's status history: stolen, recovered, towed, impounded, held as evidence,
/// released (roadmap 1.9, D6). Its own aggregate, owned by the recording agency and kept to it by the agency
/// filter, pointing at the shared <see cref="Vehicle"/>: recording a theft never waits on another agency's lock
/// on the vehicle, and what one agency records about a vehicle is not shown to the others, beyond the notice its
/// own setting allows (D7). An entry made in error is removed with a reason and stays in the agency's history.
/// </summary>
public sealed class VehicleStatusEntry : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int RemarksMaxLength = 2000;
    public const int RemovedReasonMaxLength = 500;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid VehicleId { get; private set; }

    /// <summary>The recording agency's <c>VehicleStatus</c> picklist item.</summary>
    public Guid StatusId { get; private set; }

    /// <summary>The day the status took effect, in the agency's calendar. Never after today there.</summary>
    public DateTime EffectiveDate { get; private set; }

    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    /// <summary>
    /// The report it was learned from was under a court's seal when an order removed it, or took the way to it out of the entry (roadmap 1.20 PR 10d). No report
    /// is left to ask, and what the entry says stays a custodian of records' alone. Written by the removal, never by a user.
    /// </summary>
    public bool IsFromSealedReport { get; private set; }

    /// <summary>Free text: never in an event, an exception or the audit criteria.</summary>
    public string? Remarks { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }
    public string? RemovedReason { get; private set; }

    public bool IsRemoved => RemovedAtUtc.HasValue;

    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    private VehicleStatusEntry() { } // EF Core materialization: must not raise events.

    /// <param name="today">The agency's calendar date.</param>
    public VehicleStatusEntry(
        Guid jurisdictionId,
        Guid agencyId,
        Guid vehicleId,
        Guid statusId,
        DateTime effectiveDate,
        SourceReport? source,
        string? remarks,
        Guid userId,
        DateTime today)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (vehicleId == Guid.Empty)
            throw new ArgumentException("Vehicle is required.", nameof(vehicleId));
        if (statusId == Guid.Empty)
            throw new DomainException("vehicle.status", "Choose the status.");

        var date = effectiveDate.Date;
        if (date == DateTime.MinValue.Date)
            throw new DomainException("vehicle.status.date", "Give the day the status took effect.");
        if (date > today.Date)
            throw new DomainException("vehicle.status.date", "A status cannot take effect after today.");

        var text = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim();
        if (text?.Length > RemarksMaxLength)
            throw new DomainException("vehicle.status.remarks", $"The remarks cannot be longer than {RemarksMaxLength} characters.");

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        VehicleId = vehicleId;
        StatusId = statusId;
        EffectiveDate = date;
        SourceOwnerType = source?.OwnerType;
        SourceOwnerId = source?.OwnerId;
        Remarks = text;
        RecordedAtUtc = DateTime.UtcNow;
        RecordedByUserId = userId;

        AddDomainEvent(new VehicleStatusRecordedDomainEvent(Id, VehicleId, StatusId, userId));
    }

    /// <summary>Takes an entry made in error out of the history the agency relies on. It stays, shown as removed.</summary>
    public void Remove(string reason, Guid userId)
    {
        if (IsRemoved)
            throw new DomainException("vehicle.status.removed", "This status entry has already been removed.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("vehicle.status.reason", "Say why the status entry is being removed.");
        var text = reason.Trim();
        if (text.Length > RemovedReasonMaxLength)
            throw new DomainException("vehicle.status.reason", $"The reason cannot be longer than {RemovedReasonMaxLength} characters.");

        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
        RemovedReason = text;
        AddDomainEvent(new VehicleStatusRemovedDomainEvent(Id, VehicleId, userId, text));
    }

    /// <summary>A removal rewrites the history; a deletion would hide it. Entries are removed, never deleted.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("vehicle.status.delete", "A status entry is removed with a reason, not deleted.");
}
