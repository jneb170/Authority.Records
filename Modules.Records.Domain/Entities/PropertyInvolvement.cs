using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>What a report says about a property item, apart from its role and date (roadmap 1.10).</summary>
public sealed record PropertyInvolvementFacts
{
    /// <summary>How many, when recorded: a box of 12 tools. Whole number, 1 to 999,999.</summary>
    public int? Quantity { get; init; }

    /// <summary>
    /// The total value in whole dollars, 0 to 999,999,999 (NIBRS DE 16): for a recovered involvement,
    /// the value recovered. Null with <see cref="IsValueUnknown"/> false means not recorded.
    /// </summary>
    public long? Value { get; init; }
    public bool IsValueUnknown { get; init; }

    /// <summary>Whose estimate the value is: a <see cref="PicklistTypes.PropertyValueSource"/> item.</summary>
    public Guid? ValueSourceId { get; init; }

    /// <summary>Where it was recovered, found or seized: a location in the jurisdiction.</summary>
    public Guid? LocationId { get; init; }

    /// <summary>
    /// The owner this report records (D11): a name in the jurisdiction. A name link, so a merge, an
    /// unmerge or a relink moves it. The shared item holds no owner.
    /// </summary>
    public Guid? OwnerNameId { get; init; }

    /// <summary>Damage, how it was found. Free text, so never put in an event.</summary>
    public string? Remarks { get; init; }

    /// <summary>Drug lines, only on an item described as drugs (10). Replaces all of them.</summary>
    public IReadOnlyList<PropertyDrugLine> DrugLines { get; init; } = [];
}

/// <summary>
/// One drug seized or recorded: a <see cref="PicklistTypes.DrugType"/> and a
/// <see cref="PicklistTypes.DrugMeasurement"/> item, given with their NIBRS codes so the domain can
/// check the rules without a lookup.
/// </summary>
public sealed record PropertyDrugLine(Guid DrugTypeId, string DrugTypeCode, decimal? Quantity, Guid MeasurementId, string MeasurementCode);

/// <summary>
/// The register of item numbers on a report (roadmap 1.10, D13): one row per item the report has
/// ever listed, kept when the item is unlinked so a number printed on paper stays the item's. Its
/// unique indexes are what keep two items from taking the same number when two people add property
/// to one report at the same moment; the losing save is refused and retried by the user.
/// </summary>
public sealed class PropertyReportItemNumber
{
    public Guid Id { get; private set; }
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public Guid PropertyItemId { get; private set; }
    public int ItemNumber { get; private set; }

    private PropertyReportItemNumber() { } // EF Core

    public PropertyReportItemNumber(string ownerType, Guid ownerId, Guid propertyItemId, int itemNumber)
    {
        if (itemNumber < 1)
            throw new DomainException("report.property.item-number", "An item number starts at 1.");
        Id = Guid.NewGuid();
        OwnerType = ownerType;
        OwnerId = ownerId;
        PropertyItemId = propertyItemId;
        ItemNumber = itemNumber;
    }
}

/// <summary>A drug line as stored, in its own table (<c>PropertyInvolvementDrugs</c>).</summary>
public sealed class PropertyInvolvementDrug
{
    public Guid Id { get; private set; }
    public Guid PropertyInvolvementId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid DrugTypeId { get; private set; }
    public string DrugTypeCode { get; private set; } = string.Empty;
    public decimal? Quantity { get; private set; }
    public Guid MeasurementId { get; private set; }
    public string MeasurementCode { get; private set; } = string.Empty;

    private PropertyInvolvementDrug() { } // EF Core

    internal PropertyInvolvementDrug(Guid involvementId, int lineNumber, PropertyDrugLine line)
    {
        Id = Guid.NewGuid();
        PropertyInvolvementId = involvementId;
        LineNumber = lineNumber;
        DrugTypeId = line.DrugTypeId;
        DrugTypeCode = line.DrugTypeCode;
        Quantity = line.Quantity;
        MeasurementId = line.MeasurementId;
        MeasurementCode = line.MeasurementCode;
    }

    internal PropertyDrugLine ToLine() => new(DrugTypeId, DrugTypeCode, Quantity, MeasurementId, MeasurementCode);
}

/// <summary>
/// A Master Property Index item's involvement in a report: "Stolen", "Recovered", "Seized", "Found"
/// (roadmap 1.10). The role is its type of loss (D2): an item stolen and later recovered on one
/// incident is two involvements, the second carrying the recovery date (<see cref="InvolvementLink.InvolvedOn"/>)
/// and the value recovered. Besides the role it holds what the report says about the item: the
/// report's copy of the item (<see cref="Snapshot"/>), one item number per report (<see cref="ItemNumber"/>),
/// quantity, total value or unknown, whose estimate, where, remarks and drug lines.
/// </summary>
public sealed class PropertyInvolvement : InvolvementLink
{
    public const int RemarksMaxLength = 2000;
    public const int MaxDrugLines = 20;
    public const int QuantityMax = 999_999;
    public const long ValueMax = 999_999_999;
    public const decimal DrugQuantityMax = 999_999_999.999m;

    private readonly List<PropertyInvolvementDrug> _drugLines = [];

    public Guid PropertyItemId { get; private set; }

    /// <summary>
    /// The item's number on this report ("Item 3"), the same in every role the item has on the
    /// report and never reused (D13). The per-role <see cref="InvolvementLink.SequenceNumber"/> is
    /// separate.
    /// </summary>
    public int ItemNumber { get; private set; }

    public ReportPropertySnapshot? Snapshot { get; private set; }
    public int? Quantity { get; private set; }
    public long? Value { get; private set; }
    public bool IsValueUnknown { get; private set; }
    public Guid? ValueSourceId { get; private set; }
    public Guid? LocationId { get; private set; }

    /// <summary>The owner this report records (D11); moved by <see cref="MoveOwnerLink"/>.</summary>
    public Guid? OwnerNameId { get; private set; }
    public string? Remarks { get; private set; }

    public IReadOnlyList<PropertyInvolvementDrug> DrugLines => _drugLines;

    public override string IndexType => MasterIndexTypes.Property;
    public override Guid IndexEntryId => PropertyItemId;

    private PropertyInvolvement()
    {
    }

    public PropertyInvolvement(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        PropertyItem item,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        int itemNumber,
        Guid linkedByUserId,
        Vehicle? vehicle = null)
        : base(jurisdictionId, agencyId, ownerType, ownerId, roleId, involvedOn, sequenceNumber, linkedByUserId)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (itemNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(itemNumber), itemNumber, "Item numbers start at 1.");

        PropertyItemId = item.Id;
        ItemNumber = itemNumber;
        Snapshot = ReportPropertySnapshot.Of(item, linkedByUserId, vehicle);
        RaiseLinked();
    }

    /// <summary>
    /// Records what the report says about the item. Replaces every fact, drug lines included, as a
    /// page save does. The item's description decides whether drug lines are allowed and whether
    /// the quantity is bounded (a vehicle is one vehicle). Nothing is raised when nothing changes.
    /// </summary>
    public IReadOnlyList<string> UpdatePropertyDetails(PropertyInvolvementFacts facts, string itemDescriptionCode, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(facts);
        EnsureStillLinked();
        Validate(facts, itemDescriptionCode);

        var lines = facts.DrugLines ?? [];
        var remarks = string.IsNullOrWhiteSpace(facts.Remarks) ? null : facts.Remarks.Trim();
        var changed = new List<string>();
        if (facts.Quantity != Quantity) changed.Add(nameof(Quantity));
        if (facts.Value != Value || facts.IsValueUnknown != IsValueUnknown) changed.Add(nameof(Value));
        if (facts.ValueSourceId != ValueSourceId) changed.Add(nameof(ValueSourceId));
        if (facts.LocationId != LocationId) changed.Add(nameof(LocationId));
        if (facts.OwnerNameId != OwnerNameId) changed.Add(nameof(OwnerNameId));
        if (!string.Equals(remarks, Remarks, StringComparison.Ordinal)) changed.Add(nameof(Remarks));
        if (!_drugLines.Select(d => d.ToLine()).SequenceEqual(lines)) changed.Add(nameof(DrugLines));
        if (changed.Count == 0)
            return changed;

        Quantity = facts.Quantity;
        Value = facts.IsValueUnknown ? null : facts.Value;
        IsValueUnknown = facts.IsValueUnknown;
        ValueSourceId = facts.ValueSourceId;
        LocationId = facts.LocationId;
        OwnerNameId = facts.OwnerNameId;
        Remarks = remarks;
        if (changed.Contains(nameof(DrugLines)))
        {
            _drugLines.Clear();
            for (var i = 0; i < lines.Count; i++)
                _drugLines.Add(new PropertyInvolvementDrug(Id, i + 1, lines[i]));
        }

        AddDomainEvent(new PropertyInvolvementDetailsUpdatedDomainEvent(Id, PropertyItemId, OwnerType, OwnerId, changed, userId));
        return changed;
    }

    /// <summary>
    /// Moves the owner link from one name to another, for a merge, an unmerge or a reviewer's
    /// relink (D11). Refused when the link no longer points at <paramref name="fromNameId"/>.
    /// </summary>
    public void MoveOwnerLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        EnsureStillLinked();
        NameLinkRules.EnsureMove(OwnerNameId, fromNameId, toNameId, "owner on this report");

        OwnerNameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.PropertyOwner, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    /// <summary>
    /// Replaces the report's copy of the item with the item as it is now, for an item corrected
    /// while the report was still being written. The caller decides whether the report may change. An item that
    /// names a vehicle takes the vehicle's identity from <paramref name="vehicle"/> as the caller sees it (D24).
    /// </summary>
    public void RefreshSnapshot(PropertyItem item, Guid userId, Vehicle? vehicle = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        EnsureStillLinked();
        if (item.Id != PropertyItemId)
            throw new DomainException("report.property.snapshot", "The property item is not the one on the report.");

        Snapshot = ReportPropertySnapshot.Of(item, userId, vehicle);
        AddDomainEvent(new ReportPropertySnapshotRefreshedDomainEvent(Id, PropertyItemId, OwnerType, OwnerId, userId));
    }

    /// <summary>The data rules for what a report says about property; the reporting rules are 1.10N's.</summary>
    public static void Validate(PropertyInvolvementFacts facts, string itemDescriptionCode)
    {
        if (facts.Quantity is { } quantity && (quantity < 1 || quantity > QuantityMax))
            throw new DomainException("report.property.quantity", $"The quantity must be from 1 to {QuantityMax:N0}.");
        if (facts.Quantity > 1 && NibrsCodes.MotorVehicleDescriptions.Contains(itemDescriptionCode))
            throw new DomainException("report.property.quantity",
                "A vehicle is entered as one item per vehicle, so its quantity is 1.");
        if (facts.Value is { } value && (value < 0 || value > ValueMax))
            throw new DomainException("report.property.value", $"The value must be whole dollars from 0 to {ValueMax:N0}.");
        if (facts.IsValueUnknown && facts.Value is not null)
            throw new DomainException("report.property.value", "Give a value or say it is unknown, not both.");
        if (facts.Remarks?.Trim().Length > RemarksMaxLength)
            throw new DomainException("report.property.remarks", $"The remarks cannot be longer than {RemarksMaxLength} characters.");

        var lines = facts.DrugLines ?? [];
        if (lines.Count == 0)
            return;
        if (itemDescriptionCode != NibrsCodes.PropertyDrugs)
            throw new DomainException("report.property.drugs", "Drug lines are recorded only on an item described as drugs (10).");
        if (lines.Count > MaxDrugLines)
            throw new DomainException("report.property.drugs", $"At most {MaxDrugLines} drug lines can be recorded.");

        var seen = new HashSet<(string Type, string? Category)>();
        var unknownSeen = false;
        foreach (var line in lines)
        {
            if (!NibrsCodes.DrugType.Contains(line.DrugTypeCode) || line.DrugTypeCode == NibrsCodes.DrugOverThreeTypes)
                throw new DomainException("report.property.drugs",
                    "The drug type must be a NIBRS drug type. Over 3 drug types (X) is worked out for reporting, so list each drug.");
            if (!NibrsCodes.DrugMeasurement.Contains(line.MeasurementCode))
                throw new DomainException("report.property.drugs", "The measurement must be a NIBRS drug measurement.");

            if (line.MeasurementCode == NibrsCodes.MeasurementNotReported)
            {
                if (line.Quantity is not null)
                    throw new DomainException("report.property.drugs",
                        "A drug sent to the lab (measurement not reported) has no quantity until the results come back.");
            }
            else if (line.Quantity is not { } q || q <= 0 || q > DrugQuantityMax || decimal.Round(q, 3) != q)
            {
                throw new DomainException("report.property.drugs",
                    $"Give the quantity, above 0 and up to {DrugQuantityMax:N3}, to at most three decimal places.");
            }

            if (line.MeasurementCode == NibrsCodes.MeasurementPlants && !NibrsCodes.PlantDrugTypes.Contains(line.DrugTypeCode))
                throw new DomainException("report.property.drugs",
                    "Number of plants is used only for marijuana, opium and other hallucinogens.");

            if (line.DrugTypeCode == NibrsCodes.DrugUnknown)
            {
                if (unknownSeen)
                    throw new DomainException("report.property.drugs", "Unknown drug type can be listed only once.");
                unknownSeen = true;
            }
            else if (!seen.Add((line.DrugTypeCode, NibrsCodes.MeasurementCategory(line.MeasurementCode))))
            {
                throw new DomainException("report.property.drugs",
                    "A drug type can be listed twice only in different kinds of measure (weight, capacity or units).");
            }
        }
    }

    protected override InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId) =>
        new PropertyInvolvement(this, roleId, involvedOn, sequenceNumber, userId);

    /// <summary>
    /// The same item in another role on the same report: its item number, the report's copy of it
    /// and what the report said about it go with it.
    /// </summary>
    private PropertyInvolvement(PropertyInvolvement source, Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId)
        : base(source.JurisdictionId, source.AgencyId, source.OwnerType, source.OwnerId, roleId, involvedOn, sequenceNumber, userId)
    {
        PropertyItemId = source.PropertyItemId;
        ItemNumber = source.ItemNumber;
        Snapshot = source.Snapshot?.Copy();
        Quantity = source.Quantity;
        Value = source.Value;
        IsValueUnknown = source.IsValueUnknown;
        ValueSourceId = source.ValueSourceId;
        LocationId = source.LocationId;
        OwnerNameId = source.OwnerNameId;
        Remarks = source.Remarks;
        foreach (var line in source._drugLines)
            _drugLines.Add(new PropertyInvolvementDrug(Id, line.LineNumber, line.ToLine()));
        RaiseLinked();
    }

    private void EnsureStillLinked()
    {
        if (IsDeleted)
            throw new InvalidOperationException("The involvement has been unlinked.");
    }
}
