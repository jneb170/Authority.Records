using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What a property item is, as entered or corrected. Codes, not picklist ids: the item is shared by
/// the agencies of a jurisdiction, whose picklists are their own (roadmap 1.10, D4).
/// </summary>
public sealed record PropertyItemDetails
{
    /// <summary>NIBRS DE 15 code. Required.</summary>
    public string PropertyDescriptionCode { get; init; } = string.Empty;
    public bool IsIdentifiable { get; init; } = true;

    /// <summary>NCIC article type (TYP), as loaded into the agency's picklist.</summary>
    public string? ArticleTypeCode { get; init; }
    public string? Make { get; init; }
    public string? Model { get; init; }

    /// <summary>See <see cref="PropertySerialStates"/>.</summary>
    public string SerialNumberState { get; init; } = PropertySerialStates.Unknown;

    /// <summary>The serial as marked on the item. Kept only when the state is Known.</summary>
    public string? SerialNumber { get; init; }
    public string? OwnerAppliedNumber { get; init; }
    public string? Color { get; init; }
    public string? Size { get; init; }
    public string? Description { get; init; }

    // Firearm fields (description code 13 only).
    public string? GunTypeCode { get; init; }
    public string? GunMakeCode { get; init; }
    public string? Caliber { get; init; }
    public decimal? BarrelLength { get; init; }
    public string? Finish { get; init; }
    public string? Importer { get; init; }

    /// <summary>
    /// The vehicle index record this item is (roadmap 1.9 D24): only on an item described as a vehicle, which then
    /// carries no VIN, owner-applied number, make or model of its own. Whether the caller may name it is the caller's.
    /// </summary>
    public Guid? VehicleId { get; init; }
}

/// <summary>
/// Master Property Index (MPI) record: one row per identifiable item of property (roadmap 1.10,
/// <c>Documents/specs/1.10-property-index.md</c>). Shared by the agencies of a jurisdiction, like
/// <see cref="Name"/> and <see cref="Location"/>; what happened to the item on a report belongs to
/// that report's agency and lives on the involvement, not here.
/// <para>
/// An item that cannot be told apart from others like it (cash, loose drugs) is a row with
/// <see cref="IsIdentifiable"/> false. Such a row is the creating agency's only (a query filter
/// hides it from other agencies), never matches, and may be on one report.
/// </para>
/// </summary>
public sealed class PropertyItem : LockableAggregateRoot<PropertyItem>, IMultiTenant
{
    public const int MakeMaxLength = 50;
    public const int ModelMaxLength = 50;
    public const int SerialNumberMaxLength = 30;
    public const int SerialNumberAsMarkedMaxLength = 40;
    public const int ColorMaxLength = 50;
    public const int SizeMaxLength = 50;
    public const int DescriptionMaxLength = 2000;
    public const int CodeMaxLength = 10;
    public const int CaliberMaxLength = 4;
    public const int FinishMaxLength = 50;
    public const int ImporterMaxLength = 50;
    public const decimal BarrelLengthMax = 99.9m;

    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency that entered the item. Provenance, and the owner of a non-identifiable item.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>DB-generated auto-increment, for display and URLs.</summary>
    public long RecordNumber { get; private set; }

    public string PropertyDescriptionCode { get; private set; } = string.Empty;
    public bool IsIdentifiable { get; private set; }
    public string? ArticleTypeCode { get; private set; }
    public string? Make { get; private set; }
    public string? Model { get; private set; }
    public string SerialNumberState { get; private set; } = PropertySerialStates.Unknown;

    /// <summary>Normalised serial (upper case, letters and digits). Null unless the state is Known.</summary>
    public string? SerialNumber { get; private set; }
    public string? SerialNumberAsMarked { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? OwnerAppliedNumberAsMarked { get; private set; }
    public string? Color { get; private set; }
    public string? Size { get; private set; }
    public string? Description { get; private set; }

    public string? GunTypeCode { get; private set; }
    public string? GunMakeCode { get; private set; }
    public string? Caliber { get; private set; }
    public decimal? BarrelLength { get; private set; }
    public string? Finish { get; private set; }
    public string? Importer { get; private set; }

    /// <summary>
    /// The vehicle index record a vehicle-coded item is (roadmap 1.9 D24). The vehicle holds the identity and
    /// description; this item holds what NIBRS counts as property, through its involvements.
    /// </summary>
    public Guid? VehicleId { get; private set; }

    public Guid? DeletedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>The agency of the user holding the lock, whose lock timeout governs it (as <see cref="Location"/>).</summary>
    public Guid? LockedByAgencyId { get; private set; }

    public bool IsFirearm => PropertyDescriptionCode == NibrsCodes.PropertyFirearms;
    public bool IsDrugs => PropertyDescriptionCode == NibrsCodes.PropertyDrugs;
    public bool IsMotorVehicle => NibrsCodes.MotorVehicleDescriptions.Contains(PropertyDescriptionCode);

    private static readonly PropertyItemAuthorizationPolicy _authorizationPolicy = new();
    protected override IAuthorizationPolicy<PropertyItem> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<PropertyItem> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<PropertyItem> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private PropertyItem() { } // EF Core materialization

    public PropertyItem(Guid jurisdictionId, Guid agencyId, PropertyItemDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        var next = Validate(details);
        EnsureNoNewVin(next, previous: null);
        Apply(next);

        AddDomainEvent(new PropertyItemCreatedDomainEvent(Id, JurisdictionId));
    }

    /// <summary>
    /// The lock and lifecycle check a save makes first, so a handler can tell a stale save it is stale before it checks
    /// the body against the stored item (codes, the vehicle link, the reports) (<see cref="UpdateDetails"/> checks it again).
    /// </summary>
    public void EnsureCanEdit(IModificationContext context) => EnsureCanModify(context);

    /// <summary>
    /// Corrects what the item is. A save replaces every field. Raises one event naming the fields
    /// that changed, and nothing when none did. Whether the item may stop being identifiable, or stop
    /// being drugs, depends on its reports, which the caller checks.
    /// </summary>
    public IReadOnlyList<string> UpdateDetails(PropertyItemDetails details, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureCanModify(context);

        var next = Validate(details);
        EnsureNoNewVin(next, previous: this);
        var changed = ChangedFields(next);
        if (changed.Count == 0)
            return changed;

        Apply(next);
        AddDomainEvent(new PropertyItemDetailsUpdatedDomainEvent(Id, changed, context.UserId));
        return changed;
    }

    public void AcquireLock(IModificationContext context, TimeSpan lockTimeout, Guid lockingAgencyId)
    {
        base.AcquireLock(context, lockTimeout);
        LockedByAgencyId = lockingAgencyId;
    }

    public void TakeOverLock(IModificationContext context, string reason, TimeSpan lockTimeout, Guid lockingAgencyId)
    {
        base.TakeOverLock(context, reason, lockTimeout);
        LockedByAgencyId = lockingAgencyId;
    }

    public override void ReleaseLock(IModificationContext context)
    {
        base.ReleaseLock(context);
        LockedByAgencyId = null;
    }

    /// <summary>Deletes the item. A lock the deleter held goes with it, so a restored item is not still locked.</summary>
    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        LockedByUserId = null;
        LockedAtUtc = null;
        LockedByAgencyId = null;
        DeletedBy = userId;
        DeletedAtUtc = DateTime.UtcNow;
        AddDomainEvent(new PropertyItemSoftDeletedDomainEvent(Id, userId));
    }

    /// <summary>Restores a deleted item. Restoring one that is not deleted changes nothing and raises nothing.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsDeleted)
            return;

        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        AddDomainEvent(new PropertyItemRestoredDomainEvent(Id, userId));
    }

    /// <summary>The normalised, checked form of what was entered.</summary>
    private sealed record Normalized(
        string PropertyDescriptionCode,
        bool IsIdentifiable,
        string? ArticleTypeCode,
        string? Make,
        string? Model,
        string SerialNumberState,
        string? SerialNumber,
        string? SerialNumberAsMarked,
        string? OwnerAppliedNumber,
        string? OwnerAppliedNumberAsMarked,
        string? Color,
        string? Size,
        string? Description,
        string? GunTypeCode,
        string? GunMakeCode,
        string? Caliber,
        decimal? BarrelLength,
        string? Finish,
        string? Importer,
        Guid? VehicleId);

    /// <summary>
    /// D24: a vehicle's VIN is recorded on its vehicle record, never in a property item's serial. A vehicle-coded
    /// item that names no vehicle may not take a serial on create, nor on a save that changes its serial or makes it
    /// a vehicle; an item entered before D24 keeps the serial it has (a save that leaves it as it was is accepted).
    /// Any serial counts, whatever its shape: the vehicle index takes a VIN of 5 to 20 characters, and a hull or
    /// trailer number is a VIN there too, so a 17-character test would let most of the others through.
    /// </summary>
    private static void EnsureNoNewVin(Normalized next, PropertyItem? previous)
    {
        if (next.VehicleId is not null || next.SerialNumber is null
            || !NibrsCodes.MotorVehicleDescriptions.Contains(next.PropertyDescriptionCode))
            return;

        var kept = previous is not null
                   && previous.IsMotorVehicle
                   && previous.SerialNumber == next.SerialNumber;
        if (!kept)
            throw new DomainException("property.serial",
                "A vehicle's VIN is recorded on its vehicle record. Add the vehicle to the vehicle index and name it here, "
                + "and give this item's serial number as none or unknown.");
    }

    private static Normalized Validate(PropertyItemDetails d)
    {
        var description = Code(d.PropertyDescriptionCode);
        if (description is null || !NibrsCodes.PropertyDescription.Contains(description))
            throw new DomainException("property.description", "The property description must be a NIBRS property description code.");

        var state = d.SerialNumberState?.Trim();
        if (!PropertySerialStates.IsSupported(state))
            throw new DomainException("property.serial", "The serial number state must be Known, None or Unknown.");

        string? serial = null, serialAsMarked = null;
        if (state == PropertySerialStates.Known)
        {
            serialAsMarked = Text(d.SerialNumber, SerialNumberAsMarkedMaxLength, "property.serial", "serial number as marked");
            serial = PropertyNumbers.Normalize(serialAsMarked)
                ?? throw new DomainException("property.serial", "A known serial number must have at least one letter or digit.");
            if (serial.Length > SerialNumberMaxLength)
                throw new DomainException("property.serial", $"A serial number cannot have more than {SerialNumberMaxLength} letters and digits.");
        }
        else if (!string.IsNullOrWhiteSpace(d.SerialNumber))
        {
            throw new DomainException("property.serial", "A serial number is recorded only when its state is Known.");
        }

        var oanAsMarked = Text(d.OwnerAppliedNumber, SerialNumberAsMarkedMaxLength, "property.owner-applied-number", "owner-applied number");
        var oan = PropertyNumbers.Normalize(oanAsMarked);
        if (oanAsMarked is not null && oan is null)
            throw new DomainException("property.owner-applied-number", "An owner-applied number must have at least one letter or digit.");
        if (oan?.Length > SerialNumberMaxLength)
            throw new DomainException("property.owner-applied-number", $"An owner-applied number cannot have more than {SerialNumberMaxLength} letters and digits.");
        if (oan is null)
            oanAsMarked = null;

        if (!d.IsIdentifiable && (serial is not null || oan is not null))
            throw new DomainException("property.identifiable",
                "An item with a serial number or an owner-applied number can be told apart, so it is identifiable.");

        var gunType = Code(d.GunTypeCode);
        var gunMake = Code(d.GunMakeCode);
        var caliber = Text(d.Caliber, CaliberMaxLength, "property.firearm", "caliber");
        var finish = Text(d.Finish, FinishMaxLength, "property.firearm", "finish");
        var importer = Text(d.Importer, ImporterMaxLength, "property.firearm", "importer");
        var hasFirearmFields = gunType is not null || gunMake is not null || caliber is not null
            || d.BarrelLength is not null || finish is not null || importer is not null;
        if (hasFirearmFields && description != NibrsCodes.PropertyFirearms)
            throw new DomainException("property.firearm", "Firearm details are recorded only on an item described as firearms (13).");
        if (caliber is not null && !caliber.All(char.IsAsciiDigit))
            throw new DomainException("property.firearm", "The caliber is written in digits only, as NCIC does (9 for 9 mm, 12 for 12 gauge).");
        // Checked as stored (rounded to tenths), so a length that rounds to 0.0 is refused.
        var barrelLength = d.BarrelLength is { } length ? decimal.Round(length, 1) : (decimal?)null;
        if (barrelLength is { } barrel && (barrel <= 0 || barrel > BarrelLengthMax))
            throw new DomainException("property.firearm", $"The barrel length must be over 0 and no more than {BarrelLengthMax} inches.");

        var make = Text(d.Make, MakeMaxLength, "property.make", "make");
        var model = Text(d.Model, ModelMaxLength, "property.model", "model");
        if (d.VehicleId is { } vehicleId)
        {
            if (vehicleId == Guid.Empty)
                throw new DomainException("property.vehicle", "The vehicle record is not valid.");
            // One fact, one place (D24): the vehicle record holds what the vehicle is.
            if (!NibrsCodes.MotorVehicleDescriptions.Contains(description))
                throw new DomainException("property.vehicle",
                    "Only an item described as a vehicle (03, 05, 24, 28 or 37) can name a vehicle record.");
            if (state == PropertySerialStates.Known)
                throw new DomainException("property.serial",
                    "An item that names a vehicle record takes its VIN from the vehicle: give its serial number as none or unknown.");
            if (oan is not null)
                throw new DomainException("property.owner-applied-number",
                    "An item that names a vehicle record takes its owner-applied number from the vehicle.");
            if (make is not null)
                throw new DomainException("property.make", "An item that names a vehicle record takes its make from the vehicle.");
            if (model is not null)
                throw new DomainException("property.model", "An item that names a vehicle record takes its model from the vehicle.");
        }

        return new Normalized(
            description,
            d.IsIdentifiable,
            Code(d.ArticleTypeCode),
            make,
            model,
            state!,
            serial,
            serialAsMarked,
            oan,
            oanAsMarked,
            Text(d.Color, ColorMaxLength, "property.color", "colour"),
            Text(d.Size, SizeMaxLength, "property.size", "size"),
            Text(d.Description, DescriptionMaxLength, "property.description-text", "description"),
            gunType,
            gunMake,
            caliber,
            barrelLength,
            finish,
            importer,
            d.VehicleId);
    }

    private static string? Code(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var code = value.Trim().ToUpperInvariant();
        if (code.Length > CodeMaxLength)
            throw new DomainException("property.code", $"A code cannot be longer than {CodeMaxLength} characters.");
        return code;
    }

    private static string? Text(string? value, int maxLength, string errorCode, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        if (text.Length > maxLength)
            throw new DomainException(errorCode, $"The {field} cannot be longer than {maxLength} characters.");
        return text;
    }

    private void Apply(Normalized n)
    {
        PropertyDescriptionCode = n.PropertyDescriptionCode;
        IsIdentifiable = n.IsIdentifiable;
        ArticleTypeCode = n.ArticleTypeCode;
        Make = n.Make;
        Model = n.Model;
        SerialNumberState = n.SerialNumberState;
        SerialNumber = n.SerialNumber;
        SerialNumberAsMarked = n.SerialNumberAsMarked;
        OwnerAppliedNumber = n.OwnerAppliedNumber;
        OwnerAppliedNumberAsMarked = n.OwnerAppliedNumberAsMarked;
        Color = n.Color;
        Size = n.Size;
        Description = n.Description;
        GunTypeCode = n.GunTypeCode;
        GunMakeCode = n.GunMakeCode;
        Caliber = n.Caliber;
        BarrelLength = n.BarrelLength;
        Finish = n.Finish;
        Importer = n.Importer;
        VehicleId = n.VehicleId;
    }

    private List<string> ChangedFields(Normalized n)
    {
        var changed = new List<string>();
        void Check<T>(string name, T current, T next)
        {
            if (!EqualityComparer<T>.Default.Equals(current, next))
                changed.Add(name);
        }

        Check(nameof(PropertyDescriptionCode), PropertyDescriptionCode, n.PropertyDescriptionCode);
        Check(nameof(IsIdentifiable), IsIdentifiable, n.IsIdentifiable);
        Check(nameof(ArticleTypeCode), ArticleTypeCode, n.ArticleTypeCode);
        Check(nameof(Make), Make, n.Make);
        Check(nameof(Model), Model, n.Model);
        Check(nameof(SerialNumberState), SerialNumberState, n.SerialNumberState);
        Check(nameof(SerialNumber), SerialNumberAsMarked, n.SerialNumberAsMarked);
        Check(nameof(OwnerAppliedNumber), OwnerAppliedNumberAsMarked, n.OwnerAppliedNumberAsMarked);
        Check(nameof(Color), Color, n.Color);
        Check(nameof(Size), Size, n.Size);
        Check(nameof(Description), Description, n.Description);
        Check(nameof(GunTypeCode), GunTypeCode, n.GunTypeCode);
        Check(nameof(GunMakeCode), GunMakeCode, n.GunMakeCode);
        Check(nameof(Caliber), Caliber, n.Caliber);
        Check(nameof(BarrelLength), BarrelLength, n.BarrelLength);
        Check(nameof(Finish), Finish, n.Finish);
        Check(nameof(Importer), Importer, n.Importer);
        Check(nameof(VehicleId), VehicleId, n.VehicleId);
        return changed;
    }

    /// <summary>The fields whose change means the item must be matched again (D8).</summary>
    public static readonly IReadOnlySet<string> MatchFields = new HashSet<string>(
        [nameof(PropertyDescriptionCode), nameof(IsIdentifiable), nameof(Make), nameof(SerialNumberState),
         nameof(SerialNumber), nameof(OwnerAppliedNumber), nameof(GunMakeCode), nameof(VehicleId)],
        StringComparer.Ordinal);
}
