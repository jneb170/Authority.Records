using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>What a report says about a vehicle on it, apart from its role and date (roadmap 1.9, D12 and D15).</summary>
public sealed record VehicleInvolvementFacts
{
    /// <summary>Which of the vehicle's plates was seen on this report. Null when none was.</summary>
    public Guid? PlateId { get; init; }

    /// <summary>The driver this report records: a name in the jurisdiction, moved by merge, unmerge and relink.</summary>
    public Guid? DriverNameId { get; init; }

    /// <summary>
    /// The owner this report records: a name in the jurisdiction, moved as the driver is. The registered owner the vehicle
    /// carries (<see cref="VehiclePersonLink"/>) is the vehicle's fact; this is the report's.
    /// </summary>
    public Guid? OwnerNameId { get; init; }

    /// <summary>A commercial vehicle on this occasion (D15): an event fact, not one of the vehicle.</summary>
    public bool IsCommercial { get; init; }

    /// <summary>Carrying hazardous material on this occasion (D15).</summary>
    public bool CarriesHazardousMaterial { get; init; }

    /// <summary>Damage seen on this report. Free text, so never put in an event.</summary>
    public string? Damage { get; init; }

    /// <summary>Free text, so never put in an event.</summary>
    public string? Remarks { get; init; }
}

/// <summary>
/// The register of vehicle numbers on a report (roadmap 1.9, D13): one row per vehicle the report has ever listed, kept
/// when the vehicle is unlinked so a number printed on paper ("Vehicle 2") stays the vehicle's. Its unique indexes keep two
/// vehicles from taking one number when two people add vehicles to one report at the same moment; the losing save is
/// refused and retried by the user. Not an aggregate: the jurisdiction and agency filters are put on it by hand.
/// </summary>
public sealed class ReportVehicleNumber
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public Guid VehicleId { get; private set; }
    public int VehicleNumber { get; private set; }

    private ReportVehicleNumber() { } // EF Core

    public ReportVehicleNumber(Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, Guid vehicleId, int vehicleNumber)
    {
        if (vehicleNumber < 1)
            throw new DomainException("report.vehicle.number", "A vehicle number starts at 1.");
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OwnerType = ownerType;
        OwnerId = ownerId;
        VehicleId = vehicleId;
        VehicleNumber = vehicleNumber;
    }
}

/// <summary>
/// A Master Vehicle Index record's involvement in a report: a suspect vehicle, a victim vehicle, a towed vehicle, a
/// vehicle in a crash (roadmap 1.9, D12). Incidents and arrests only: a citation's vehicle is its own copy (D16). A stolen
/// or recovered vehicle is a property involvement of an item naming the vehicle, never a role here (D24,
/// <see cref="VehicleInvolvementRoles"/>). Besides the role it holds the report's copy of the vehicle with the plate seen
/// (<see cref="Snapshot"/>), one vehicle number per report (<see cref="VehicleNumber"/>), and what the report says: the
/// driver and owner as recorded, damage, the commercial and hazardous-material flags and remarks.
/// </summary>
public sealed class VehicleInvolvement : InvolvementLink
{
    public const int DamageMaxLength = 500;
    public const int RemarksMaxLength = 2000;

    /// <summary>The report types a vehicle involvement may be on.</summary>
    public static readonly IReadOnlyList<string> OwnerTypes = [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest];

    /// <summary>
    /// The one refusal of a plate seen that is not the vehicle's or was removed as entered in error: a removed plate is its
    /// recording agency's only (roadmap 1.9, D20), so the refusal never tells which (#515).
    /// </summary>
    public const string PlateRefusal = "That plate is not one of this vehicle's plates, or was removed as entered in error.";

    public Guid VehicleId { get; private set; }

    /// <summary>
    /// The vehicle's number on this report ("Vehicle 2"), the same in every role the vehicle has on the report and never
    /// reused (D13). The per-role <see cref="InvolvementLink.SequenceNumber"/> is separate.
    /// </summary>
    public int VehicleNumber { get; private set; }

    public ReportVehicleSnapshot? Snapshot { get; private set; }

    /// <summary>Which of the vehicle's plates was seen; its fields are copied into <see cref="Snapshot"/>.</summary>
    public Guid? PlateId { get; private set; }

    /// <summary>The driver this report records; moved by <see cref="MoveDriverLink"/>.</summary>
    public Guid? DriverNameId { get; private set; }

    /// <summary>The owner this report records; moved by <see cref="MoveOwnerLink"/>.</summary>
    public Guid? OwnerNameId { get; private set; }

    public bool IsCommercial { get; private set; }
    public bool CarriesHazardousMaterial { get; private set; }
    public string? Damage { get; private set; }
    public string? Remarks { get; private set; }

    public override string IndexType => MasterIndexTypes.Vehicle;
    public override Guid IndexEntryId => VehicleId;

    private VehicleInvolvement()
    {
    }

    /// <param name="plate">The plate seen, one of the vehicle's not removed; null when none was seen.</param>
    /// <param name="sameVehicleOnReport">
    /// The vehicle's entry in another role on the same report, when it has one: the new role takes that entry's copy of
    /// the vehicle and of the plate seen, so one vehicle reads the same in every role and a closed report keeps its copy
    /// (D13, D14). <paramref name="plate"/> is then ignored; the facts may still name another plate seen.
    /// </param>
    public VehicleInvolvement(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        Vehicle vehicle,
        VehiclePlate? plate,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        int vehicleNumber,
        Guid linkedByUserId,
        VehicleInvolvement? sameVehicleOnReport = null)
        : base(jurisdictionId, agencyId, EnsureOwnerType(ownerType), ownerId, roleId, involvedOn, sequenceNumber, linkedByUserId)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        if (vehicleNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(vehicleNumber), vehicleNumber, "Vehicle numbers start at 1.");

        VehicleId = vehicle.Id;
        VehicleNumber = vehicleNumber;
        if (sameVehicleOnReport is not null)
        {
            if (sameVehicleOnReport.VehicleId != vehicle.Id || sameVehicleOnReport.OwnerType != ownerType
                || sameVehicleOnReport.OwnerId != ownerId || sameVehicleOnReport.VehicleNumber != vehicleNumber)
                throw new DomainException("report.vehicle.snapshot", "The entry to copy is not this vehicle on this report.");
            PlateId = sameVehicleOnReport.PlateId;
            Snapshot = sameVehicleOnReport.Snapshot?.Copy();
        }
        else
        {
            EnsurePlateSeen(vehicle, plate, keptPlateId: null);
            PlateId = plate?.Id;
            Snapshot = ReportVehicleSnapshot.Of(vehicle, plate, linkedByUserId);
        }
        RaiseLinked();
    }

    /// <summary>
    /// Records what the report says about the vehicle. Replaces every fact, as a page save does: a fact left out is
    /// cleared. A change of the plate seen takes the copy of that plate from <paramref name="plate"/>, which must be the
    /// plate <see cref="VehicleInvolvementFacts.PlateId"/> names (null when it names none). Nothing is raised when nothing
    /// changes. Returns the changed field names.
    /// </summary>
    public IReadOnlyList<string> UpdateVehicleDetails(VehicleInvolvementFacts facts, VehiclePlate? plate, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(facts);
        EnsureStillLinked();
        Validate(facts);
        if (plate?.Id != facts.PlateId)
            throw new DomainException("report.vehicle.plate", "The plate given is not the plate seen.");
        if (plate is not null && plate.VehicleId != VehicleId)
            throw new DomainException("report.vehicle.plate", PlateRefusal);
        if (plate is { IsRemoved: true } && plate.Id != PlateId)
            throw new DomainException("report.vehicle.plate", PlateRefusal);

        var damage = Clean(facts.Damage);
        var remarks = Clean(facts.Remarks);
        var changed = new List<string>();
        if (facts.PlateId != PlateId) changed.Add(nameof(PlateId));
        if (facts.DriverNameId != DriverNameId) changed.Add(nameof(DriverNameId));
        if (facts.OwnerNameId != OwnerNameId) changed.Add(nameof(OwnerNameId));
        if (facts.IsCommercial != IsCommercial) changed.Add(nameof(IsCommercial));
        if (facts.CarriesHazardousMaterial != CarriesHazardousMaterial) changed.Add(nameof(CarriesHazardousMaterial));
        if (!string.Equals(damage, Damage, StringComparison.Ordinal)) changed.Add(nameof(Damage));
        if (!string.Equals(remarks, Remarks, StringComparison.Ordinal)) changed.Add(nameof(Remarks));
        if (changed.Count == 0)
            return changed;

        if (changed.Contains(nameof(PlateId)))
        {
            PlateId = facts.PlateId;
            Snapshot = Snapshot?.WithPlate(plate);
        }
        DriverNameId = facts.DriverNameId;
        OwnerNameId = facts.OwnerNameId;
        IsCommercial = facts.IsCommercial;
        CarriesHazardousMaterial = facts.CarriesHazardousMaterial;
        Damage = damage;
        Remarks = remarks;

        AddDomainEvent(new VehicleInvolvementDetailsUpdatedDomainEvent(Id, VehicleId, OwnerType, OwnerId, changed, userId));
        return changed;
    }

    /// <summary>
    /// Takes another plate as the plate seen, keeping every other fact: for the vehicle's other roles on the report when
    /// one of them changes it, so the vehicle reads the same in every role (D13).
    /// </summary>
    public IReadOnlyList<string> ChangePlateSeen(VehiclePlate? plate, Guid userId) =>
        UpdateVehicleDetails(new VehicleInvolvementFacts
        {
            PlateId = plate?.Id,
            DriverNameId = DriverNameId,
            OwnerNameId = OwnerNameId,
            IsCommercial = IsCommercial,
            CarriesHazardousMaterial = CarriesHazardousMaterial,
            Damage = Damage,
            Remarks = Remarks
        }, plate, userId);

    /// <summary>
    /// Replaces the report's copy of the vehicle, and of the plate seen, with them as they are now, for a vehicle corrected
    /// while the report was still being written. The caller decides whether the report may change. A plate seen that has
    /// since been removed as entered in error is copied as it stands; the user picks another through the facts.
    /// </summary>
    public void RefreshSnapshot(Vehicle vehicle, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        EnsureStillLinked();
        if (vehicle.Id != VehicleId)
            throw new DomainException("report.vehicle.snapshot", "The vehicle is not the one on the report.");

        var plate = PlateId is { } plateId ? vehicle.Plates.FirstOrDefault(p => p.Id == plateId) : null;
        Snapshot = ReportVehicleSnapshot.Of(vehicle, plate, userId);
        AddDomainEvent(new ReportVehicleSnapshotRefreshedDomainEvent(Id, VehicleId, OwnerType, OwnerId, userId));
    }

    /// <summary>Moves the driver link from one name to another, for a merge, an unmerge or a reviewer's relink.</summary>
    public void MoveDriverLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        EnsureStillLinked();
        NameLinkRules.EnsureMove(DriverNameId, fromNameId, toNameId, "driver on this report");

        DriverNameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.VehicleDriver, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    /// <summary>Moves the owner link from one name to another, for a merge, an unmerge or a reviewer's relink.</summary>
    public void MoveOwnerLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        EnsureStillLinked();
        NameLinkRules.EnsureMove(OwnerNameId, fromNameId, toNameId, "vehicle owner on this report");

        OwnerNameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.VehicleOwner, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    /// <summary>The data rules for what a report says about a vehicle.</summary>
    public static void Validate(VehicleInvolvementFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Damage?.Trim().Length > DamageMaxLength)
            throw new DomainException("report.vehicle.damage", $"The damage cannot be longer than {DamageMaxLength} characters.");
        if (facts.Remarks?.Trim().Length > RemarksMaxLength)
            throw new DomainException("report.vehicle.remarks", $"The remarks cannot be longer than {RemarksMaxLength} characters.");
        if (facts.PlateId == Guid.Empty || facts.DriverNameId == Guid.Empty || facts.OwnerNameId == Guid.Empty)
            throw new DomainException("report.vehicle.facts", "An empty id names nothing: leave it out instead.");
    }

    protected override InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId) =>
        new VehicleInvolvement(this, roleId, involvedOn, sequenceNumber, userId);

    /// <summary>
    /// The same vehicle in another role on the same report: its vehicle number, the report's copy of it and what the
    /// report said about it go with it.
    /// </summary>
    private VehicleInvolvement(VehicleInvolvement source, Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId)
        : base(source.JurisdictionId, source.AgencyId, source.OwnerType, source.OwnerId, roleId, involvedOn, sequenceNumber, userId)
    {
        VehicleId = source.VehicleId;
        VehicleNumber = source.VehicleNumber;
        Snapshot = source.Snapshot?.Copy();
        PlateId = source.PlateId;
        DriverNameId = source.DriverNameId;
        OwnerNameId = source.OwnerNameId;
        IsCommercial = source.IsCommercial;
        CarriesHazardousMaterial = source.CarriesHazardousMaterial;
        Damage = source.Damage;
        Remarks = source.Remarks;
        RaiseLinked();
    }

    private static string EnsureOwnerType(string ownerType) =>
        OwnerTypes.Contains(ownerType)
            ? ownerType
            : throw new DomainException("report.vehicle.owner-type",
                "A vehicle is put on an incident or an arrest. A citation's vehicle is recorded on the citation itself.");

    private static void EnsurePlateSeen(Vehicle vehicle, VehiclePlate? plate, Guid? keptPlateId)
    {
        if (plate is null)
            return;
        if (plate.VehicleId != vehicle.Id)
            throw new DomainException("report.vehicle.plate", PlateRefusal);
        if (plate.IsRemoved && plate.Id != keptPlateId)
            throw new DomainException("report.vehicle.plate", PlateRefusal);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void EnsureStillLinked()
    {
        if (IsDeleted)
            throw new InvalidOperationException("The involvement has been unlinked.");
    }
}
