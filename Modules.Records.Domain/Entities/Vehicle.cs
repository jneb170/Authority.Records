using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What a vehicle is, as entered or corrected. Codes, not picklist ids: the vehicle is shared by the
/// agencies of a jurisdiction, whose picklists are their own (roadmap 1.9, D3).
/// </summary>
public sealed record VehicleDetails
{
    /// <summary>See <see cref="VehicleVinStates"/>.</summary>
    public string VinState { get; init; } = VehicleVinStates.Unknown;

    /// <summary>The VIN as entered. Kept only when the state is Known, in its normal form.</summary>
    public string? Vin { get; init; }

    public int? ModelYear { get; init; }

    /// <summary>NCIC VMA.</summary>
    public string? MakeCode { get; init; }

    /// <summary>NCIC VMO, format checked only: no model table can be loaded yet.</summary>
    public string? ModelCode { get; init; }

    public string? Model { get; init; }

    /// <summary>NCIC VST.</summary>
    public string? StyleCode { get; init; }

    /// <summary>NCIC VCO.</summary>
    public string? PrimaryColorCode { get; init; }

    /// <summary>NCIC VCO; needs a primary colour.</summary>
    public string? SecondaryColorCode { get; init; }

    /// <summary>One of the fixed <see cref="VehicleTypes"/>; the agency's <c>VehicleType</c> picklist only labels it (D3).</summary>
    public string? VehicleTypeCode { get; init; }

    public string? OwnerAppliedNumber { get; init; }

    /// <summary>What the vehicle is: damage, decals, aftermarket parts, window tint. Not what happened.</summary>
    public string? Features { get; init; }
}

/// <summary>A plate seen on a vehicle, as entered (roadmap 1.9, D4).</summary>
public sealed record VehiclePlateDetails
{
    public string? Number { get; init; }

    /// <summary>The <c>State</c> picklist value (postal code). Null only with <see cref="StateUnknown"/>.</summary>
    public string? StateCode { get; init; }

    /// <summary>The state is not known. A blank state without this is refused, so unknown is data.</summary>
    public bool StateUnknown { get; init; }

    public int? ExpiryYear { get; init; }
    public bool IsNonExpiring { get; init; }

    /// <summary>NCIC LIT.</summary>
    public string? PlateTypeCode { get; init; }

    /// <summary>The first day the plate is known to have been on the vehicle (a calendar date).</summary>
    public DateTime? FromDate { get; init; }

    /// <summary>The day it is known to have come off (a calendar date).</summary>
    public DateTime? ToDate { get; init; }

    public SourceReport? Source { get; init; }
}

/// <summary>
/// Master Vehicle Index (MVI) record: one row per vehicle (roadmap 1.9,
/// <c>Documents/specs/1.9-vehicle-index.md</c>). Shared by the agencies of a jurisdiction, like
/// <see cref="Name"/>, <see cref="Location"/> and <see cref="PropertyItem"/>; what the vehicle did on a
/// report belongs to that report's agency and lives on the involvement, not here.
/// <para>
/// A vehicle with no VIN, no owner-applied number and no plate is not identified: a query filter
/// keeps it to the agency that entered it, and it never matches (D1).
/// </para>
/// </summary>
public sealed class Vehicle : LockableAggregateRoot<Vehicle>, IMultiTenant
{
    public const int CodeMaxLength = 10;
    public const int ModelCodeMaxLength = 3;
    public const int ModelMaxLength = 50;
    public const int OwnerAppliedNumberMaxLength = 30;
    public const int OwnerAppliedNumberAsMarkedMaxLength = 40;
    public const int FeaturesMaxLength = 2000;
    public const int VinWarningsMaxLength = 60;
    public const int EarliestModelYear = 1900;

    private readonly List<VehiclePlate> _plates = [];
    private readonly List<VehiclePersonLink> _personLinks = [];

    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency that entered the vehicle. Provenance, and the owner of an unidentified vehicle.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>
    /// The report the vehicle was made from, when it was (D19): the citation indexer's citation, or a report
    /// a user was working on. Shown only to the creating agency; lets 1.20 find what an expunged record made.
    /// </summary>
    public string? CreatedFromOwnerType { get; private set; }
    public Guid? CreatedFromOwnerId { get; private set; }

    /// <summary>DB-generated auto-increment, for display and URLs.</summary>
    public long RecordNumber { get; private set; }

    public string VinState { get; private set; } = VehicleVinStates.Unknown;

    /// <summary>Normalised VIN. Null unless the state is Known.</summary>
    public string? Vin { get; private set; }

    /// <summary>The warnings the VIN raised and the user overrode (<see cref="VinWarningCodes"/>), comma separated.</summary>
    public string? VinWarnings { get; private set; }

    /// <summary>
    /// Whether a VIN, owner-applied number or plate not removed identifies the vehicle (D1). Kept up by the details
    /// and the plates alike, so it is not content of its own: a plate saved by its own request must not move the
    /// content version a details save is checked against (<see cref="IsSavedSeparately"/>).
    /// </summary>
    public bool IsIdentified { get; private set; }

    public int? ModelYear { get; private set; }
    public string? MakeCode { get; private set; }
    public string? ModelCode { get; private set; }
    public string? Model { get; private set; }
    public string? StyleCode { get; private set; }
    public string? PrimaryColorCode { get; private set; }
    public string? SecondaryColorCode { get; private set; }
    public string? VehicleTypeCode { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? OwnerAppliedNumberAsMarked { get; private set; }
    public string? Features { get; private set; }

    public IReadOnlyList<VehiclePlate> Plates => _plates;

    /// <summary>The people linked to the vehicle: owners, lienholders, lessees, known users (D5).</summary>
    public IReadOnlyList<VehiclePersonLink> PersonLinks => _personLinks;

    public Guid? DeletedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>The agency of the user holding the lock, whose lock timeout governs it (as <see cref="PropertyItem"/>).</summary>
    public Guid? LockedByAgencyId { get; private set; }

    /// <summary>The overridden VIN warnings as codes.</summary>
    public IReadOnlyList<string> GetVinWarnings() =>
        string.IsNullOrEmpty(VinWarnings) ? [] : VinWarnings.Split(',');

    private static readonly VehicleAuthorizationPolicy _authorizationPolicy = new();
    protected override IAuthorizationPolicy<Vehicle> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<Vehicle> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<Vehicle> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private Vehicle() { } // EF Core materialization

    /// <param name="today">The acting agency's calendar date: it decides which model year is "next year".</param>
    /// <param name="vinOverrideReason">Why a VIN that raises warnings is right. Required when it raises any.</param>
    /// <param name="createdFrom">The report the vehicle is made from, if any.</param>
    public Vehicle(Guid jurisdictionId, Guid agencyId, VehicleDetails details, DateTime today, string? vinOverrideReason = null,
        SourceReport? createdFrom = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        CreatedFromOwnerType = createdFrom?.OwnerType;
        CreatedFromOwnerId = createdFrom?.OwnerId;

        var next = Validate(details, today);
        EnsureVinAccepted(next, vinOverrideReason);
        Apply(next);
        RefreshIdentified();

        AddDomainEvent(new VehicleCreatedDomainEvent(Id, JurisdictionId));
    }

    /// <summary>
    /// The VIN warnings the details would raise that are not already accepted on this vehicle: a VIN
    /// left as it was keeps the override it had. Lets a handler ask before it changes anything.
    /// </summary>
    public IReadOnlyList<string> NewVinWarnings(VehicleDetails details, DateTime today)
    {
        var next = Validate(details, today, ModelYear);
        return next.Vin is not null && next.Vin == Vin ? [] : next.Warnings;
    }

    /// <summary>
    /// Corrects what the vehicle is. A save replaces every field. Raises one event naming the fields that
    /// changed, and nothing when none did.
    /// </summary>
    /// <summary>
    /// The lock and lifecycle check a save makes first, so a handler can tell a stale save it is stale before it asks for
    /// a VIN override reason (<see cref="UpdateDetails"/> checks it again).
    /// </summary>
    public void EnsureCanEdit(IModificationContext context) => EnsureCanModify(context);

    public IReadOnlyList<string> UpdateDetails(
        VehicleDetails details, IModificationContext context, DateTime today, string? vinOverrideReason = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureCanModify(context);

        var next = Validate(details, today, ModelYear);
        if (next.Vin is null || next.Vin != Vin)
            EnsureVinAccepted(next, vinOverrideReason);
        else
            next = next with { Warnings = GetVinWarnings() };

        var changed = ChangedFields(next);
        if (changed.Count == 0)
            return changed;

        Apply(next);
        RefreshIdentified();
        AddDomainEvent(new VehicleDetailsUpdatedDomainEvent(Id, changed, context.UserId));
        return changed;
    }

    /// <summary>Records a plate seen on the vehicle. <paramref name="today"/> is the agency's calendar date.</summary>
    public VehiclePlate RecordPlate(VehiclePlateDetails details, IModificationContext context, Guid agencyId, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureCanModify(context);

        var plate = VehiclePlate.Create(Id, JurisdictionId, details, context.UserId, agencyId, today);
        if (plate.IsCurrent && _plates.Any(p => p.IsCurrent && p.Number == plate.Number && p.StateCode == plate.StateCode))
            throw new DomainException("vehicle.plate.duplicate", "This plate is already current on the vehicle.");

        _plates.Add(plate);
        RefreshIdentified();
        AddDomainEvent(new VehiclePlateRecordedDomainEvent(Id, plate.Id, context.UserId));
        return plate;
    }

    /// <summary>Records the day a plate came off the vehicle.</summary>
    public void EndPlate(Guid plateId, DateTime toDate, IModificationContext context, DateTime today)
    {
        EnsureCanModify(context);
        var plate = FindPlate(plateId);
        plate.End(toDate, today);
        AddDomainEvent(new VehiclePlateEndedDomainEvent(Id, plate.Id, context.UserId));
    }

    /// <summary>
    /// Takes a plate entered in error out of the vehicle's plates. The row is kept, with who and when, but
    /// no longer counts for search, matching or the current plate.
    /// </summary>
    public void RemovePlate(Guid plateId, IModificationContext context)
    {
        EnsureCanModify(context);
        var plate = FindPlate(plateId);
        if (plate.IsRemoved)
            return;

        plate.MarkRemoved(context.UserId);
        RefreshIdentified();
        AddDomainEvent(new VehiclePlateRemovedDomainEvent(Id, plate.Id, context.UserId));
    }

    /// <summary>
    /// Links a person in the name index to the vehicle (D5). One current link per person and role. The caller has
    /// checked that the name is visible, not merged away and not deleted, and that any source report is the caller's.
    /// </summary>
    public VehiclePersonLink LinkPerson(VehiclePersonLinkDetails details, IModificationContext context, Guid agencyId, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureCanModify(context);

        var link = VehiclePersonLink.Create(Id, JurisdictionId, details, context.UserId, agencyId, today);
        if (link.IsCurrent && _personLinks.Any(l => l.IsCurrent && l.NameId == link.NameId && l.Role == link.Role))
            throw new DomainException("vehicle.person.duplicate", "This person is already linked to the vehicle in that role.");

        _personLinks.Add(link);
        AddDomainEvent(new VehiclePersonLinkedDomainEvent(Id, link.Id, link.NameId, link.Role, context.UserId));
        return link;
    }

    /// <summary>Records the day a person stopped holding the role.</summary>
    public void EndPersonLink(Guid linkId, DateTime toDate, IModificationContext context, DateTime today)
    {
        EnsureCanModify(context);
        var link = FindPersonLink(linkId);
        link.End(toDate, today);
        AddDomainEvent(new VehiclePersonLinkEndedDomainEvent(Id, link.Id, context.UserId));
    }

    /// <summary>Takes a link entered in error off the vehicle. The row is kept, with who and when.</summary>
    public void RemovePersonLink(Guid linkId, IModificationContext context)
    {
        EnsureCanModify(context);
        var link = FindPersonLink(linkId);
        if (link.IsRemoved)
            return;

        link.MarkRemoved(context.UserId);
        AddDomainEvent(new VehiclePersonLinkRemovedDomainEvent(Id, link.Id, context.UserId));
    }

    /// <summary>
    /// Moves a link from one name to another, for a name merge or unmerge (D5). Needs no lock: a details save never
    /// writes the links, so whoever holds the vehicle open cannot put the old name back.
    /// </summary>
    public void MovePersonLink(Guid linkId, Guid fromNameId, Guid toNameId, Guid? mergeId, Guid userId)
    {
        var link = FindPersonLink(linkId);
        NameLinkRules.EnsureMove(link.NameId, fromNameId, toNameId, "vehicle person link");
        link.MoveToName(toNameId);
        AddDomainEvent(new VehiclePersonLinkMovedDomainEvent(Id, link.Id, fromNameId, toNameId, mergeId, userId));
    }

    /// <summary>Whether moving the link to <paramref name="nameId"/> would give that person the same role twice while both are current.</summary>
    public bool HasCurrentPersonLink(Guid nameId, string role, Guid exceptLinkId) =>
        _personLinks.Any(l => l.Id != exceptLinkId && l.IsCurrent && l.NameId == nameId && l.Role == role);

    /// <summary>The plates not removed and not ended, newest first.</summary>
    /// <remarks>A plate with no from date counts from the day it was recorded: that is when it was known to be on.</remarks>
    /// <param name="zoneOf">An agency's time zone: the day a plate was recorded is the recording agency's, whoever reads it.</param>
    public IReadOnlyList<VehiclePlate> GetCurrentPlates(Func<Guid, TimeZoneInfo> zoneOf) =>
        _plates.Where(p => p.IsCurrent)
            .OrderByDescending(p => p.CountsFrom(zoneOf))
            .ThenByDescending(p => p.RecordedAtUtc)
            .ToList();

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

    /// <summary>
    /// <see cref="IsIdentified"/> follows the plates, which are saved by their own requests, so a change to it alone
    /// is not a change of content: the VIN and owner-applied number that also decide it are content columns of their own.
    /// </summary>
    public override bool IsSavedSeparately(string column) => column == nameof(IsIdentified);

    public override void ReleaseLock(IModificationContext context)
    {
        base.ReleaseLock(context);
        LockedByAgencyId = null;
    }

    /// <summary>Deletes the vehicle. A lock the deleter held goes with it, so a restored vehicle is not still locked.</summary>
    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        LockedByUserId = null;
        LockedAtUtc = null;
        LockedByAgencyId = null;
        DeletedBy = userId;
        DeletedAtUtc = DateTime.UtcNow;
        AddDomainEvent(new VehicleSoftDeletedDomainEvent(Id, userId));
    }

    /// <summary>Restores a deleted vehicle. Restoring one that is not deleted changes nothing and raises nothing.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsDeleted)
            return;

        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        AddDomainEvent(new VehicleRestoredDomainEvent(Id, userId));
    }

    private VehiclePersonLink FindPersonLink(Guid linkId) =>
        _personLinks.FirstOrDefault(l => l.Id == linkId)
        ?? throw new DomainException("vehicle.person.not-found", "The person link is not on this vehicle.");

    private VehiclePlate FindPlate(Guid plateId) =>
        _plates.FirstOrDefault(p => p.Id == plateId)
        ?? throw new DomainException("vehicle.plate.not-found", "The plate is not on this vehicle.");

    private void RefreshIdentified() =>
        IsIdentified = VinState == VehicleVinStates.Known
                       || OwnerAppliedNumber is not null
                       || _plates.Any(p => !p.IsRemoved);

    /// <summary>The normalised, checked form of what was entered.</summary>
    private sealed record Normalized(
        string VinState,
        string? Vin,
        IReadOnlyList<string> Warnings,
        int? ModelYear,
        string? MakeCode,
        string? ModelCode,
        string? Model,
        string? StyleCode,
        string? PrimaryColorCode,
        string? SecondaryColorCode,
        string? VehicleTypeCode,
        string? OwnerAppliedNumber,
        string? OwnerAppliedNumberAsMarked,
        string? Features);

    private static void EnsureVinAccepted(Normalized next, string? reason)
    {
        if (next.Warnings.Count > 0 && string.IsNullOrWhiteSpace(reason))
            throw new VinWarningsException(next.Warnings);
    }

    private static Normalized Validate(VehicleDetails d, DateTime today, int? storedModelYear = null)
    {
        var state = d.VinState?.Trim();
        if (!VehicleVinStates.IsSupported(state))
            throw new DomainException("vehicle.vin", "The VIN state must be Known or Unknown.");

        string? vin = null;
        IReadOnlyList<string> warnings = [];
        if (state == VehicleVinStates.Known)
        {
            vin = VehicleNumbers.NormalizeVin(d.Vin)
                ?? throw new DomainException("vehicle.vin", "A known VIN must have at least one letter or digit.");
            if (vin.Length < VehicleNumbers.VinMinLength)
                throw new DomainException("vehicle.vin", $"A VIN has at least {VehicleNumbers.VinMinLength} letters and digits.");
            if (vin.Length > VehicleNumbers.VinMaxLength)
                throw new DomainException("vehicle.vin", $"A VIN cannot have more than {VehicleNumbers.VinMaxLength} letters and digits.");
            warnings = VehicleNumbers.WarningsFor(vin);
        }
        else if (!string.IsNullOrWhiteSpace(d.Vin))
        {
            throw new DomainException("vehicle.vin", "A VIN is recorded only when its state is Known.");
        }

        // The year the vehicle already holds is kept: the index is shared, and an agency further east saved it in its new year.
        if (d.ModelYear is { } year && (year < EarliestModelYear || (year > today.Year + 1 && year != storedModelYear)))
            throw new DomainException("vehicle.model-year",
                $"The model year must be from {EarliestModelYear} to next year.");

        var modelCode = Code(d.ModelCode, ModelCodeMaxLength, "vehicle.model-code", "model code");
        if (modelCode is not null && !modelCode.All(char.IsAsciiLetterOrDigit))
            throw new DomainException("vehicle.model-code", "The NCIC model code is letters and digits only.");

        var primary = Code(d.PrimaryColorCode, CodeMaxLength, "vehicle.color", "color");
        var secondary = Code(d.SecondaryColorCode, CodeMaxLength, "vehicle.color", "color");
        if (secondary is not null && primary is null)
            throw new DomainException("vehicle.color", "A second color needs a first color.");

        var oanAsMarked = Text(d.OwnerAppliedNumber, OwnerAppliedNumberAsMarkedMaxLength, "vehicle.owner-applied-number", "owner-applied number");
        var oan = PropertyNumbers.Normalize(oanAsMarked);
        if (oanAsMarked is not null && oan is null)
            throw new DomainException("vehicle.owner-applied-number", "An owner-applied number must have at least one letter or digit.");
        if (oan?.Length > OwnerAppliedNumberMaxLength)
            throw new DomainException("vehicle.owner-applied-number",
                $"An owner-applied number cannot have more than {OwnerAppliedNumberMaxLength} letters and digits.");
        if (oan is null)
            oanAsMarked = null;

        return new Normalized(
            state!,
            vin,
            warnings,
            d.ModelYear,
            Code(d.MakeCode, CodeMaxLength, "vehicle.make", "make"),
            modelCode,
            Text(d.Model, ModelMaxLength, "vehicle.model", "model"),
            Code(d.StyleCode, CodeMaxLength, "vehicle.style", "style"),
            primary,
            secondary,
            VehicleType(d.VehicleTypeCode),
            oan,
            oanAsMarked,
            Text(d.Features, FeaturesMaxLength, "vehicle.features", "features"));
    }

    private static string? VehicleType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return VehicleTypes.Find(value)
            ?? throw new DomainException("vehicle.type", "The vehicle type must be one of the vehicle index's types.");
    }

    private static string? Code(string? value, int maxLength, string errorCode, string field, bool upperCase = true)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var code = upperCase ? value.Trim().ToUpperInvariant() : value.Trim();
        if (code.Length > maxLength)
            throw new DomainException(errorCode, $"The {field} code cannot be longer than {maxLength} characters.");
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
        VinState = n.VinState;
        Vin = n.Vin;
        VinWarnings = n.Warnings.Count == 0 ? null : string.Join(',', n.Warnings);
        ModelYear = n.ModelYear;
        MakeCode = n.MakeCode;
        ModelCode = n.ModelCode;
        Model = n.Model;
        StyleCode = n.StyleCode;
        PrimaryColorCode = n.PrimaryColorCode;
        SecondaryColorCode = n.SecondaryColorCode;
        VehicleTypeCode = n.VehicleTypeCode;
        OwnerAppliedNumber = n.OwnerAppliedNumber;
        OwnerAppliedNumberAsMarked = n.OwnerAppliedNumberAsMarked;
        Features = n.Features;
    }

    private List<string> ChangedFields(Normalized n)
    {
        var changed = new List<string>();
        void Check<T>(string name, T current, T next)
        {
            if (!EqualityComparer<T>.Default.Equals(current, next))
                changed.Add(name);
        }

        Check(nameof(VinState), VinState, n.VinState);
        Check(nameof(Vin), Vin, n.Vin);
        Check(nameof(ModelYear), ModelYear, n.ModelYear);
        Check(nameof(MakeCode), MakeCode, n.MakeCode);
        Check(nameof(ModelCode), ModelCode, n.ModelCode);
        Check(nameof(Model), Model, n.Model);
        Check(nameof(StyleCode), StyleCode, n.StyleCode);
        Check(nameof(PrimaryColorCode), PrimaryColorCode, n.PrimaryColorCode);
        Check(nameof(SecondaryColorCode), SecondaryColorCode, n.SecondaryColorCode);
        Check(nameof(VehicleTypeCode), VehicleTypeCode, n.VehicleTypeCode);
        Check(nameof(OwnerAppliedNumber), OwnerAppliedNumberAsMarked, n.OwnerAppliedNumberAsMarked);
        Check(nameof(Features), Features, n.Features);
        return changed;
    }

    /// <summary>The fields whose change means the vehicle must be matched again.</summary>
    public static readonly IReadOnlySet<string> MatchFields = new HashSet<string>(
        [nameof(VinState), nameof(Vin), nameof(OwnerAppliedNumber), nameof(MakeCode), nameof(ModelYear)],
        StringComparer.Ordinal);
}

/// <summary>A VIN raised warnings and no reason was given to keep it (roadmap 1.9, D2). Holds codes, never the VIN.</summary>
public sealed class VinWarningsException : DomainException
{
    public IReadOnlyList<string> Warnings { get; }

    public VinWarningsException(IReadOnlyList<string> warnings)
        : base("vehicle.vin-warning",
            "Check the VIN: " + string.Join(" ", warnings.Select(VinWarningCodes.Describe))
            + " To keep it as entered, give the reason it is right.")
    {
        Warnings = warnings;
    }
}
