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

    // --- The point (D4, D10) ---

    /// <summary>In decimal degrees, to six decimals, with <see cref="Longitude"/>: both or neither.</summary>
    public double? Latitude { get; private set; }

    public double? Longitude { get; private set; }

    /// <summary>One of <see cref="CoordinateSources"/>; null only when there is no point.</summary>
    public string? CoordinateSource { get; private set; }

    /// <summary>How far off the point can be, in whole meters, where its source said.</summary>
    public int? CoordinateAccuracyMeters { get; private set; }

    /// <summary>One of <see cref="GeocodeQualities"/>, where a geocoder said.</summary>
    public string? GeocodeQuality { get; private set; }

    /// <summary>
    /// The point as text ("33.0198,-96.6989"), written from the numbers by every save, for the version of the program that knows only the
    /// text (it goes in PR 10). With no numbers it is text recorded before them, which nobody has read yet or which is not a point
    /// (<see cref="CoordinatesUnreadable"/>): it stays as it is until somebody gives the point or clears it.
    /// </summary>
    public string? Coordinates { get; private set; }

    /// <summary>The recorded coordinate text is not a point, so a person must say where the location is (<c>LocationCoordinatesBackfill</c>).</summary>
    public bool CoordinatesUnreadable { get; private set; }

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

    // --- Match keys (D31): what searching and matching compare, set by SetMatchKeys ---

    /// <inheritdoc cref="LocationMatchKeys.StreetNumberValue"/>
    public int? StreetNumberValue { get; private set; }

    /// <inheritdoc cref="LocationMatchKeys.StreetKey"/>
    public string? StreetKey { get; private set; }

    /// <inheritdoc cref="LocationMatchKeys.CrossStreetKey"/>
    public string? CrossStreetKey { get; private set; }

    /// <inheritdoc cref="LocationMatchKeys.CityKey"/>
    public string? CityKey { get; private set; }

    /// <inheritdoc cref="LocationMatchKeys.UnitKey"/>
    public string? UnitKey { get; private set; }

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
        var next = Checked(content.WithPointRead());
        if (next.Latitude is null && next.Coordinates is not null)
            throw UnreadableCoordinates();
        if (next.CoordinateSource == CoordinateSources.Legacy)
            throw NotALegacyPoint();
        if (next.Latitude is not null)
            next = next with { CoordinateSource = next.CoordinateSource ?? CoordinateSources.Unspecified };

        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        Apply(next);
        SetPlaceNames(next.PlaceNames);

        AddDomainEvent(new LocationCreatedDomainEvent(
            Id, JurisdictionId, CommonPlaceName, StreetAddress, City, StateId,
            Kind, CrossPreDirectionId, CrossStreetName, CrossStreetTypeId, CrossPostDirectionId, UnitType, County,
            PlaceDescription, AllPlaceNames, PremiseTypeCode, Floors,
            Latitude, Longitude, CoordinateSource, CoordinateAccuracyMeters, GeocodeQuality));
    }

    /// <summary>
    /// Saves the whole location: what <paramref name="content"/> leaves out is cleared. Refuses content its kind does not
    /// allow (<see cref="LocationRules"/>). A change to where it is clears its verification.
    /// <para>The point is the content's numbers; its coordinate text is not read. Content without them clears the point, but not
    /// text that was never read as one (<see cref="Coordinates"/>), which it does not say anything about.</para>
    /// </summary>
    /// <param name="content">The location as it is to be.</param>
    /// <param name="context">Who saves it.</param>
    /// <param name="expectedVersion">The version it was read at: a save over a newer one is refused, once the lock has been
    /// checked. Checked here because a change to the names alone moves the version itself (their rows are not the location's).</param>
    /// <param name="dismissUnreadCoordinates">Takes away the text that nobody could read as a point (D11), where the save gives no point.</param>
    public void Save(LocationContent content, IModificationContext context, Guid? expectedVersion = null, bool dismissUnreadCoordinates = false)
    {
        EnsureCanModify(context);
        EnsureVersion(expectedVersion, "location");
        var next = WithPointOf(Checked(content), dismissUnreadCoordinates);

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
    /// <para>It gives the point as text (D10). Text it changed is read into the numbers, and refused when it is not a point; text it
    /// sends back as it is stored, or as another way to write the same point, changes nothing (<see cref="WithPointFrom"/>).</para>
    /// </summary>
    /// <param name="placeNames">All the names the location is to have, where the caller was not shown every one; the common place name is then
    /// not read. Null for a caller who was.</param>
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
        IModificationContext context,
        Guid? expectedVersion = null,
        IReadOnlyList<string>? placeNames = null)
    {
        EnsureCanModify(context);
        if (Kind != LocationKinds.Address)
            throw new DomainException("location.kind-not-address",
                $"This location is not a street address ({LocationKinds.Label(Kind).ToLowerInvariant()}), so a form for street addresses cannot save it.");
        // Before the coordinate text is read: whether it was changed is told against the version it was read with.
        EnsureVersion(expectedVersion, "location");

        var next = WithPointFrom(coordinates, Content() with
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
            Comments = comments,
            Address = address,
        });
        var names = AllPlaceNames;
        placeNames ??= WithFirstName(commonPlaceName, _placeNames.Where(n => n.SortOrder > 0).OrderBy(n => n.SortOrder).Select(n => n.Name));
        // One that the caller was not shown stays behind the one they give, so this save can add a name.
        if (placeNames.Count > LocationPlaceName.MaxPerLocation)
            throw new DomainException("location.place-name", LocationRules.TooManyNames);
        if (MovesTo(next))
            ClearVerification();
        Apply(next);

        SetPlaceNames(placeNames);
        if (!names.SequenceEqual(AllPlaceNames))
            MarkContentChanged();

        AddDetailsUpdated();
    }

    /// <summary>
    /// Records, on the create or save under way, the locations it matched that the person said are other places (D12). Kept on the change
    /// row only: the two locations stay as they are, and a later match asks again.
    /// </summary>
    public void ConfirmDifferentFrom(IReadOnlyList<Guid> locationIds)
    {
        ArgumentNullException.ThrowIfNull(locationIds);
        if (locationIds.Count == 0)
            return;
        CompleteLastEvent(change => change switch
        {
            LocationCreatedDomainEvent created => created with { ConfirmedDifferentFrom = locationIds },
            LocationDetailsUpdatedDomainEvent saved => saved with { ConfirmedDifferentFrom = locationIds },
            _ => throw new InvalidOperationException("Only a create or a save of a location is confirmed to be a different place."),
        });
    }

    /// <summary>
    /// Records that this person confirms the location is right as it is recorded (D8): the act that nothing else does, a geocoder's rooftop
    /// match included. It holds until where the location is changes (<see cref="MovesTo"/>). A verified location can be verified again, which
    /// says who confirmed it last and when.
    /// </summary>
    /// <param name="context">Who verifies it.</param>
    /// <param name="expectedVersion">The version it was read at: what was changed since is not what this person confirmed.</param>
    public void Verify(IModificationContext context, Guid? expectedVersion = null)
    {
        EnsureCanModify(context);
        EnsureVersion(expectedVersion, "location");

        VerificationStatus = LocationVerificationStatuses.Verified;
        VerifiedAtUtc      = DateTime.UtcNow;
        VerifiedByUserId   = context.UserId;
        AddDomainEvent(new LocationVerifiedDomainEvent(Id, context.UserId));
    }

    /// <summary>The names with this one before them. A blank one takes the first away, so that the next becomes it.</summary>
    public static IReadOnlyList<string> WithFirstName(string? first, IEnumerable<string> others) =>
        [.. (string.IsNullOrWhiteSpace(first) ? others : others.Prepend(first.Trim())).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The location as a save would send it back.</summary>
    public LocationContent Content() => new()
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
        Latitude = Latitude,
        Longitude = Longitude,
        CoordinateSource = CoordinateSource,
        CoordinateAccuracyMeters = CoordinateAccuracyMeters,
        GeocodeQuality = GeocodeQuality,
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

    /// <summary>
    /// A full save's point. The source is what the save says; left out, the same point keeps its own, and another's is unspecified. Only
    /// the point that was read from old text stays <see cref="CoordinateSources.Legacy"/>.
    /// </summary>
    private LocationContent WithPointOf(LocationContent next, bool dismissUnread)
    {
        if (next.Latitude is null)
            return next with { Coordinates = Latitude is null && !dismissUnread ? Coordinates : null };

        var same = IsAt(next.Latitude.Value, next.Longitude!.Value);
        if (next.CoordinateSource == CoordinateSources.Legacy && !(same && CoordinateSource == CoordinateSources.Legacy))
            throw NotALegacyPoint();
        return next with { CoordinateSource = next.CoordinateSource ?? (same ? CoordinateSource : null) ?? CoordinateSources.Unspecified };
    }

    /// <summary>
    /// The point that an older caller's text gives (D10), onto content that has the stored one. The stored point stands, with its source,
    /// when the text comes back as it is stored: text that nobody could read, and text that an older version of the program changed
    /// under the numbers, are not this save's doing (Documents/rulings/1.12.md).
    /// </summary>
    private LocationContent WithPointFrom(string? coordinates, LocationContent content)
    {
        var text = string.IsNullOrWhiteSpace(coordinates) ? null : coordinates.Trim();
        var isPoint = GeoCoordinates.TryReadPoint(text, out var latitude, out var longitude);
        if (text == (string.IsNullOrWhiteSpace(Coordinates) ? null : Coordinates.Trim()) || (isPoint && IsAt(latitude, longitude)))
            return content;
        if (text is not null && !isPoint)
            throw UnreadableCoordinates();
        return content with
        {
            Latitude = isPoint ? latitude : null,
            Longitude = isPoint ? longitude : null,
            CoordinateSource = isPoint ? CoordinateSources.Unspecified : null,
            CoordinateAccuracyMeters = null,
            GeocodeQuality = null,
            Coordinates = null,
        };
    }

    private bool IsAt(double latitude, double longitude) => Latitude == latitude && Longitude == longitude;

    private static DomainException UnreadableCoordinates() => new("location.coordinates-unreadable",
        "The coordinates cannot be read. Give them as latitude, longitude in decimal degrees, for example 33.0198, -96.6989, or leave them out.");

    private static DomainException NotALegacyPoint() => new("location.coordinate-source",
        $"Say where these coordinates came from: {string.Join(", ", CoordinateSources.Given)}. {CoordinateSources.Legacy} is only for a point that was recorded as text.");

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
        Latitude             = next.Latitude;
        Longitude            = next.Longitude;
        CoordinateSource     = next.CoordinateSource;
        CoordinateAccuracyMeters = next.CoordinateAccuracyMeters;
        GeocodeQuality       = next.GeocodeQuality;
        Coordinates          = next is { Latitude: { } latitude, Longitude: { } longitude } ? GeoCoordinates.Text(latitude, longitude) : next.Coordinates;
        CoordinatesUnreadable = CoordinatesUnreadable && Latitude is null && Coordinates is not null;
        PlaceDescription     = next.PlaceDescription;
        PremiseTypeCode      = next.PremiseTypeCode;
        Floors               = next.Floors;
        Comments             = next.Comments;
        Address              = next.Address;

        // They were of the content before. The caller sets them again; keys nobody set are filled at the next start.
        (StreetNumberValue, StreetKey, CrossStreetKey, CityKey, UnitKey) = (null, null, null, null, null);
    }

    /// <summary>
    /// Sets the keys that searching and matching compare (D31). They need the picklists, so every handler that makes or saves a
    /// location works them out from it and sets them before it saves (<c>LocationMatchKeyBuilder.SetAsync</c>).
    /// </summary>
    public void SetMatchKeys(LocationMatchKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        StreetNumberValue = keys.StreetNumberValue;
        StreetKey         = keys.StreetKey;
        CrossStreetKey    = keys.CrossStreetKey;
        CityKey           = keys.CityKey;
        UnitKey           = keys.UnitKey;
        foreach (var name in _placeNames)
            name.SetKey(keys.NameKeys.ElementAtOrDefault(name.SortOrder));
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
    /// is, because it is all that says where. The same point from another source is the same point, and an intersection's one-line
    /// address is only its two streets again, as the picklists label them today.
    /// </summary>
    private bool MovesTo(LocationContent content)
    {
        var now = Content().Normalized();
        var next = content.Normalized();
        return ChangesAddress(next)
            || now.PlaceDescription != next.PlaceDescription
            || (next.Kind != LocationKinds.Intersection && now.Address != next.Address)
            || (now.Latitude, now.Longitude) != (next.Latitude, next.Longitude)
            || (next.Latitude is null && now.Coordinates != next.Coordinates)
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
            PlaceDescription, AllPlaceNames, PremiseTypeCode, Floors, VerificationStatus,
            Latitude, Longitude, CoordinateSource, CoordinateAccuracyMeters, GeocodeQuality));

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
