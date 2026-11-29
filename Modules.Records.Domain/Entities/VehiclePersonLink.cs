using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>A person linked to a vehicle, as entered (roadmap 1.9, D5).</summary>
public sealed record VehiclePersonLinkDetails
{
    public Guid NameId { get; init; }

    /// <summary>One of <see cref="VehiclePersonRoles"/>.</summary>
    public string? Role { get; init; }

    /// <summary>One of <see cref="VehiclePersonBases"/>.</summary>
    public string? Basis { get; init; }

    /// <summary>The first day the person is known to have held the role (a calendar date).</summary>
    public DateTime? FromDate { get; init; }

    /// <summary>The day they are known to have stopped (a calendar date).</summary>
    public DateTime? ToDate { get; init; }

    public SourceReport? Source { get; init; }
}

/// <summary>
/// A person in the name index linked to a vehicle: its registered owner, a lienholder, a lessee or a known
/// user (roadmap 1.9, D5), dated and with what it rests on. A child of the shared <see cref="Vehicle"/>,
/// seen by every agency in the jurisdiction, though only the recording agency sees who recorded it and a
/// source report only when the reader may read it (D20). A link entered in error is removed, never deleted.
/// Name merge and unmerge move it.
/// </summary>
public sealed class VehiclePersonLink : Entity
{
    public const int CodeMaxLength = 30;

    public Guid VehicleId { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The person. Room for organizations: 1.13 may add an organization id beside it (D5).</summary>
    public Guid NameId { get; private set; }

    public string Role { get; private set; } = string.Empty;
    public string Basis { get; private set; } = string.Empty;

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

    /// <summary>Held now: not removed and not ended.</summary>
    public bool IsCurrent => !IsRemoved && ToDate is null;

    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    private VehiclePersonLink() { } // EF Core materialization

    internal static VehiclePersonLink Create(
        Guid vehicleId, Guid jurisdictionId, VehiclePersonLinkDetails d, Guid userId, Guid agencyId, DateTime today)
    {
        if (d.NameId == Guid.Empty)
            throw new DomainException("vehicle.person.name", "Choose the person to link.");
        var role = VehiclePersonRoles.Find(d.Role)
            ?? throw new DomainException("vehicle.person.role", $"The role must be one of: {string.Join(", ", VehiclePersonRoles.All)}.");
        var basis = VehiclePersonBases.Find(d.Basis)
            ?? throw new DomainException("vehicle.person.basis", $"Say what the link rests on: {string.Join(", ", VehiclePersonBases.All)}.");

        var todayDate = today.Date;
        var from = d.FromDate?.Date;
        var to = d.ToDate?.Date;
        if (from > todayDate || to > todayDate)
            throw new DomainException("vehicle.person.dates", "A person link's dates cannot be after today.");
        if (from is not null && to is not null && to < from)
            throw new DomainException("vehicle.person.dates", "A person link cannot end before it began.");

        return new VehiclePersonLink
        {
            Id = Guid.NewGuid(),
            VehicleId = vehicleId,
            JurisdictionId = jurisdictionId,
            NameId = d.NameId,
            Role = role,
            Basis = basis,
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
            throw new DomainException("vehicle.person.removed", "A removed person link cannot be changed.");
        // As for plates (D4), the history is kept, never rewritten: a wrong end date is corrected by removing the
        // link and recording it again.
        if (ToDate is not null)
            throw new DomainException("vehicle.person.ended", "This person link has already ended.");
        var to = toDate.Date;
        if (to > today.Date)
            throw new DomainException("vehicle.person.dates", "A person link's dates cannot be after today.");
        if (FromDate is { } from && to < from)
            throw new DomainException("vehicle.person.dates", "A person link cannot end before it began.");
        ToDate = to;
    }

    internal void MarkRemoved(Guid userId)
    {
        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
    }

    internal void MoveToName(Guid toNameId) => NameId = toNameId;
}
