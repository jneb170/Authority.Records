using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Master Location Index (MLI) record. Represents a place shared across all agencies within a jurisdiction: a street
/// address, an intersection, a named or described place, or a point (<see cref="Kind"/>, roadmap 1.12). Used by Incidents,
/// Arrests, Citations, and Names. Made by <see cref="Factories.LocationFactory"/> only.
/// </summary>
public sealed class Location : LockableAggregateRoot<Location>, IMultiTenant
{
    private readonly List<LocationPlaceName> _placeNames = [];

    /// <summary>Jurisdiction that owns this record. Locations are shared across all agencies in the jurisdiction.</summary>
    public Guid JurisdictionId { get; private set; }

    /// <summary>DB-generated auto-increment. Use in URLs and display; the GUID is for internal identity.</summary>
    public long RecordNumber { get; private set; }

    /// <summary>One of <see cref="LocationKinds"/>: what the location is, and so which fields it has (<see cref="LocationRules"/>).</summary>
    public string Kind { get; private set; } = LocationKinds.Address;

    // --- Address fields ---

    /// <summary>House/building number (e.g. "123"). Optional — some locations have no street number.</summary>
    public string? StreetNumber { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.Direction) — pre-directional (e.g. "N", "SW").</summary>
    public Guid? PreDirectionId { get; private set; }

    /// <summary>Street name (e.g. "Main"), an intersection's first street. Empty for a kind that has no street.</summary>
    public string StreetAddress { get; private set; } = string.Empty;

    /// <summary>Optional picklist FK (PicklistTypes.StreetType) — e.g. "St", "Ave", "Blvd".</summary>
    public Guid? StreetTypeId { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.Direction) — post-directional (e.g. "NW").</summary>
    public Guid? PostDirectionId { get; private set; }

    // --- The cross street of an intersection, in the same parts as the street ---

    public Guid? CrossPreDirectionId { get; private set; }

    /// <summary>The second street's name (e.g. "K"). Only an intersection has one.</summary>
    public string? CrossStreetName { get; private set; }

    public Guid? CrossStreetTypeId { get; private set; }

    public Guid? CrossPostDirectionId { get; private set; }

    /// <summary>City name. Empty for a place known by its coordinates alone.</summary>
    public string City { get; private set; } = string.Empty;

    /// <summary>The county, for court venue and reporting.</summary>
    public string? County { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.State).</summary>
    public Guid? StateId { get; private set; }

    /// <summary>Optional picklist FK (PicklistTypes.Country). Defaults to US if omitted.</summary>
    public Guid? CountryId { get; private set; }

    public string? Zip { get; private set; }

    /// <summary>What <see cref="AptSuite"/> numbers: one of <see cref="LocationUnitTypes"/>, or null when nobody said.</summary>
    public string? UnitType { get; private set; }

    /// <summary>Apartment, suite, or unit number.</summary>
    public string? AptSuite { get; private set; }

    /// <summary>Latitude/longitude or other coordinate string.</summary>
    public string? Coordinates { get; private set; }

    /// <summary>
    /// Informal name for the location (e.g. "City Hall", "Riverside Park"): the first of <see cref="AllPlaceNames"/>, kept in its
    /// own column so that every reader of one name has it.
    /// </summary>
    public string? CommonPlaceName { get; private set; }

    /// <summary>
    /// The rows of the names it is known by. Read <see cref="AllPlaceNames"/> instead: a location not saved since the rows came
    /// has none. A save of the location must have loaded them.
    /// </summary>
    public IReadOnlyCollection<LocationPlaceName> PlaceNames => _placeNames;

    /// <summary>Every name the location is known by, in order.</summary>
    public IReadOnlyList<string> AllPlaceNames => LocationPlaceName.List(CommonPlaceName, _placeNames.Select(n => (n.SortOrder, n.Name)));

    /// <summary>Where it is, in words ("behind the grain elevator"), for a place with no address.</summary>
    public string? PlaceDescription { get; private set; }

    /// <summary>What the premises are: a code of the NIBRS location types (DE 9), which a new offense there starts with.</summary>
    public string? PremiseTypeCode { get; private set; }

    /// <summary>How many floors the building has.</summary>
    public int? Floors { get; private set; }

    public string? Comments { get; private set; }

    /// <summary>Full formatted address as returned by Google Maps (e.g. "3001 E Plano Pkwy #400, Plano, TX 75074, USA").</summary>
    public string? Address { get; private set; }

    // --- Verification (D8) ---

    /// <summary>
    /// One of <see cref="LocationVerificationStatuses"/>: whether a person has confirmed the location. Any change to where it is
    /// makes it unverified again.
    /// </summary>
    public string VerificationStatus { get; private set; } = LocationVerificationStatuses.Unverified;

    public DateTime? VerifiedAtUtc { get; private set; }
    public Guid? VerifiedByUserId { get; private set; }

    /// <summary>User ID who soft-deleted this record, if applicable.</summary>
    public Guid? DeletedBy { get; private set; }

    /// <summary>UTC timestamp when this record was soft-deleted, if applicable.</summary>
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>
    /// Transient lock-state field: the agency the lock owner held the lock under. A Location is the
    /// Master Location Index — shared across all agencies in its jurisdiction — so it has no permanent
    /// AgencyId. But the record-lock timeout is configured per agency, so cleanup needs to know which
    /// agency's timeout governs an outstanding lock. Set on <see cref="AcquireLock(IModificationContext, TimeSpan, Guid)"/>
    /// from the locking user's agency and cleared when the lock is released. Null when not locked.
    /// </summary>
    public Guid? LockedByAgencyId { get; private set; }

    // --- Policy wiring ---
    private static readonly LocationAuthorizationPolicy _authorizationPolicy = new();
    protected override IAuthorizationPolicy<Location> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<Location> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<Location> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private Location() { } // EF Core materialization

    /// <summary>For <see cref="Factories.LocationFactory"/>.</summary>
    internal Location(Guid jurisdictionId, LocationContent content)
    {
        var next = Checked(content);

        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        Apply(next);
        SetPlaceNames(next.PlaceNames);

        AddDomainEvent(new LocationCreatedDomainEvent(
            Id, JurisdictionId, CommonPlaceName, StreetAddress, City, StateId,
            Kind, CrossPreDirectionId, CrossStreetName, CrossStreetTypeId, CrossPostDirectionId, UnitType, County,
            PlaceDescription, AllPlaceNames, PremiseTypeCode, Floors));
    }

    /// <summary>
    /// Saves the whole location: what <paramref name="content"/> leaves out is cleared. Refuses content its kind does not
    /// allow (<see cref="LocationRules"/>). A change to where it is clears its verification.
    /// </summary>
    /// <param name="content">The location as it is to be.</param>
    /// <param name="context">Who saves it.</param>
    /// <param name="expectedVersion">The version it was read at: a save over a newer one is refused, once the lock has been
    /// checked. Checked here because a change to the names alone moves the version itself (their rows are not the location's).</param>
    public void Save(LocationContent content, IModificationContext context, Guid? expectedVersion = null)
    {
        EnsureCanModify(context);
        EnsureVersion(expectedVersion, "location");
        var next = Checked(content);

        if (MovesTo(next))
            ClearVerification();
        Apply(next);
        var names = AllPlaceNames;
        SetPlaceNames(next.PlaceNames);
        if (!names.SequenceEqual(AllPlaceNames))
            MarkContentChanged();

        AddDetailsUpdated();
    }

    /// <summary>
    /// The save of a caller that knows only a street address's first fields (D9: the React screen before PR 8, the demo). It
    /// changes those and leaves the rest as they are, and refuses a location of any other kind, which it could not show. Of
    /// the place names it replaces the first; a blank one takes the first away, so that the next becomes it.
    /// </summary>
    public void UpdateDetails(
        string streetAddress,
        string city,
        string? streetNumber,
        Guid? preDirectionId,
        Guid? streetTypeId,
        Guid? postDirectionId,
        Guid? stateId,
        Guid? countryId,
        string? zip,
        string? aptSuite,
        string? coordinates,
        string? commonPlaceName,
        string? comments,
        string? address,
        IModificationContext context)
    {
        EnsureCanModify(context);
        if (Kind != LocationKinds.Address)
            throw new DomainException("location.kind-not-address",
                $"This location is not a street address ({LocationKinds.Label(Kind).ToLowerInvariant()}), so a form for street addresses cannot save it.");

        var next = Content() with
        {
            StreetAddress = streetAddress,
            City = city,
            StreetNumber = streetNumber,
            PreDirectionId = preDirectionId,
            StreetTypeId = streetTypeId,
            PostDirectionId = postDirectionId,
            StateId = stateId,
            CountryId = countryId,
            Zip = zip,
            AptSuite = aptSuite,
            // It said what the number it was saved with is. That form's box can hold the type too ("Ste 200").
            UnitType = string.Equals((aptSuite ?? "").Trim(), (AptSuite ?? "").Trim(), StringComparison.Ordinal) ? UnitType : null,
            Coordinates = coordinates,
            Comments = comments,
            Address = address,
        };
        if (MovesTo(next))
            ClearVerification();
        Apply(next);

        var others = _placeNames.Where(n => n.SortOrder > 0).OrderBy(n => n.SortOrder).Select(n => n.Name);
        var names = string.IsNullOrWhiteSpace(commonPlaceName) ? others : others.Prepend(commonPlaceName.Trim());
        SetPlaceNames([.. names.Distinct(StringComparer.OrdinalIgnoreCase)]);

        AddDetailsUpdated();
    }

    /// <summary>The location as a save would send it back.</summary>
    private LocationContent Content() => new()
    {
        Kind = Kind,
        StreetNumber = StreetNumber,
        PreDirectionId = PreDirectionId,
        StreetAddress = StreetAddress,
        StreetTypeId = StreetTypeId,
        PostDirectionId = PostDirectionId,
        CrossPreDirectionId = CrossPreDirectionId,
        CrossStreetName = CrossStreetName,
        CrossStreetTypeId = CrossStreetTypeId,
        CrossPostDirectionId = CrossPostDirectionId,
        UnitType = UnitType,
        AptSuite = AptSuite,
        City = City,
        County = County,
        StateId = StateId,
        CountryId = CountryId,
        Zip = Zip,
        Coordinates = Coordinates,
        PlaceDescription = PlaceDescription,
        PlaceNames = AllPlaceNames,
        PremiseTypeCode = PremiseTypeCode,
        Floors = Floors,
        Comments = Comments,
        Address = Address,
    };

    private static LocationContent Checked(LocationContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (LocationRules.Check(content) is [var first, ..])
            throw new DomainException(first.Code, first.Message);
        return content.Normalized();
    }

    /// <summary>Copies the location's own columns; the place names are <see cref="SetPlaceNames"/>'s.</summary>
    private void Apply(LocationContent next)
    {
        Kind                 = next.Kind;
        StreetNumber         = next.StreetNumber;
        PreDirectionId       = next.PreDirectionId;
        StreetAddress        = next.StreetAddress;
        StreetTypeId         = next.StreetTypeId;
        PostDirectionId      = next.PostDirectionId;
        CrossPreDirectionId  = next.CrossPreDirectionId;
        CrossStreetName      = next.CrossStreetName;
        CrossStreetTypeId    = next.CrossStreetTypeId;
        CrossPostDirectionId = next.CrossPostDirectionId;
        UnitType             = next.UnitType;
        AptSuite             = next.AptSuite;
        City                 = next.City;
        County               = next.County;
        StateId              = next.StateId;
        CountryId            = next.CountryId;
        Zip                  = next.Zip;
        Coordinates          = next.Coordinates;
        PlaceDescription     = next.PlaceDescription;
        PremiseTypeCode      = next.PremiseTypeCode;
        Floors               = next.Floors;
        Comments             = next.Comments;
        Address              = next.Address;
    }

    /// <summary>
    /// Writes the names in order, the first into <see cref="CommonPlaceName"/> too. Rows are changed in place, so a save that
    /// changes nothing writes nothing.
    /// </summary>
    private void SetPlaceNames(IReadOnlyList<string> names)
    {
        CommonPlaceName = names.Count > 0 ? names[0] : null;

        var rows = _placeNames.OrderBy(n => n.SortOrder).ToList();
        for (var i = 0; i < names.Count; i++)
        {
            if (i < rows.Count)
                rows[i].Set(names[i], i);
            else
                _placeNames.Add(new LocationPlaceName(Id, JurisdictionId, names[i], i));
        }
        foreach (var extra in rows.Skip(names.Count))
            _placeNames.Remove(extra);
    }

    /// <summary>
    /// Whether the content gives the location another kind or another address: a street or cross street part, the unit, the city,
    /// the county, the state, the country or the ZIP code.
    /// </summary>
    public bool ChangesAddress(LocationContent content)
    {
        var now = Content().Normalized();
        var next = content.Normalized();
        return (now.Kind, now.StreetNumber, now.PreDirectionId, now.StreetAddress, now.StreetTypeId, now.PostDirectionId)
                != (next.Kind, next.StreetNumber, next.PreDirectionId, next.StreetAddress, next.StreetTypeId, next.PostDirectionId)
            || (now.CrossPreDirectionId, now.CrossStreetName, now.CrossStreetTypeId, now.CrossPostDirectionId)
                != (next.CrossPreDirectionId, next.CrossStreetName, next.CrossStreetTypeId, next.CrossPostDirectionId)
            || (now.UnitType, now.AptSuite, now.City, now.County, now.StateId, now.CountryId, now.Zip)
                != (next.UnitType, next.AptSuite, next.City, next.County, next.StateId, next.CountryId, next.Zip);
    }

    /// <summary>
    /// Whether the content says the location is somewhere else than it does now, which a person's confirmation does not cover.
    /// Another name for the same place, its premise type, its floors and a comment are not where it is; a named place's own name
    /// is, because it is all that says where. The same point written another way is the same point, and an intersection's one-line
    /// address is only its two streets again, as the picklists label them today.
    /// </summary>
    private bool MovesTo(LocationContent content)
    {
        var now = Content().Normalized();
        var next = content.Normalized();
        return ChangesAddress(next)
            || now.PlaceDescription != next.PlaceDescription
            || (next.Kind != LocationKinds.Intersection && now.Address != next.Address)
            || !GeoCoordinates.Same(now.Coordinates, next.Coordinates)
            || (next.Kind == LocationKinds.NamedPlace && now.PlaceNames.FirstOrDefault() != next.PlaceNames.FirstOrDefault());
    }

    private void ClearVerification()
    {
        VerificationStatus = LocationVerificationStatuses.Unverified;
        VerifiedAtUtc      = null;
        VerifiedByUserId   = null;
    }

    private void AddDetailsUpdated() =>
        AddDomainEvent(new LocationDetailsUpdatedDomainEvent(
            Id, StreetNumber, PreDirectionId, StreetAddress, StreetTypeId, PostDirectionId,
            City, StateId, CountryId, Zip, AptSuite, Coordinates, CommonPlaceName, Comments, Address,
            Kind, CrossPreDirectionId, CrossStreetName, CrossStreetTypeId, CrossPostDirectionId, UnitType, County,
            PlaceDescription, AllPlaceNames, PremiseTypeCode, Floors, VerificationStatus));

    /// <summary>
    /// Acquires the modify lock and records the agency whose configured timeout governs it.
    /// Locations carry no permanent AgencyId (see <see cref="LockedByAgencyId"/>), so the locking
    /// agency must be supplied by the caller (the acquiring user's current agency).
    /// </summary>
    public void AcquireLock(IModificationContext context, TimeSpan lockTimeout, Guid lockingAgencyId)
    {
        base.AcquireLock(context, lockTimeout);
        LockedByAgencyId = lockingAgencyId;
    }

    /// <summary>
    /// Takes over another user's live lock (issue #127) and records the new holder's agency, whose
    /// timeout then governs the lock, as <see cref="AcquireLock(IModificationContext, TimeSpan, Guid)"/> does.
    /// </summary>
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

    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        DeletedBy    = userId;
        DeletedAtUtc = DateTime.UtcNow;
        AddDomainEvent(new LocationSoftDeletedDomainEvent(Id, userId));
    }

    public override void Restore(Guid userId)
    {
        base.Restore(userId);
        DeletedBy    = null;
        DeletedAtUtc = null;
        AddDomainEvent(new LocationRestoredDomainEvent(Id, userId));
    }
}
