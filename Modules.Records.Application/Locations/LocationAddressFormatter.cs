using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations;

/// <summary>
/// The one way a location's address is written out (issue #135). Location chips used to join the street
/// number, the street name and the city ("4521 Maple Riverbend"), leaving out the directions and the street
/// type, which are picklist ids. The location queries resolve those ids once and put the result on
/// <see cref="LocationDto.StreetLine"/>; every page formats from it.
/// <para>A location that is not a street address (roadmap 1.12) is written as what says where it is: an intersection as its two
/// streets, "15th St &amp; K Ave", and the others by their name, description or coordinates, before the street if they have one.
/// This text is for the agency's own screens and prints. A public output masks the street parts (<c>HundredBlock</c>) and never
/// uses it: a shelter's name must not reach a blotter.</para>
/// </summary>
public static class LocationAddressFormatter
{
    /// <summary>"4521 N Maple Ave" from its parts. A street type already at the end of the street name is not repeated.</summary>
    public static string StreetLine(
        string? streetNumber, string? preDirection, string? streetName, string? streetType, string? postDirection)
    {
        var street = streetName?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(streetType) &&
            (street.Equals(streetType.Trim(), StringComparison.OrdinalIgnoreCase) ||
             street.EndsWith(" " + streetType.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            streetType = null;
        }

        return string.Join(' ', new[] { streetNumber, preDirection, street, streetType, postDirection }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
    }

    /// <summary>"15th St &amp; K Ave": an intersection's two streets, each already written out. The first alone when there is no second.</summary>
    public static string Intersection(string street, string? crossStreet) =>
        string.IsNullOrWhiteSpace(crossStreet) ? street
        : string.IsNullOrWhiteSpace(street) ? crossStreet.Trim()
        : $"{street} & {crossStreet.Trim()}";

    /// <summary>
    /// What says where a location is when its street does not: a named place's name, a described place's description on one line,
    /// or the coordinates. Null for an address and an intersection, which their streets say.
    /// </summary>
    public static string? PlaceText(string kind, string? placeName, string? description, string? coordinates)
    {
        var text = kind switch
        {
            LocationKinds.NamedPlace => placeName,
            LocationKinds.DescribedPlace => description,
            LocationKinds.CoordinatesOnly => coordinates,
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string? PlaceText(LocationDto location) =>
        PlaceText(location.Kind, location.CommonPlaceName, location.PlaceDescription, GeoCoordinates.Text(location.Latitude, location.Longitude));

    /// <summary>
    /// The same for a screen. A named place always has a name, and a described one a description, so one that comes without is one that
    /// names somebody this reader is not shown (<see cref="PlaceWords"/>). Its street then says where it is, with nothing to tell that more is
    /// recorded; without one the line says "Named place" or "Described place", and is never blank.
    /// </summary>
    /// <param name="street">What else says where it is: its streets.</param>
    internal static string? PlaceTextShown(string kind, string? placeName, string? description, string? coordinates, string? street) =>
        PlaceText(kind, placeName, description, coordinates)
        ?? (kind is LocationKinds.NamedPlace or LocationKinds.DescribedPlace && string.IsNullOrWhiteSpace(street) ? LocationKinds.Label(kind) : null);

    /// <summary>The streets of a location of any kind, each part labelled by <paramref name="labelOf"/>: the street line, and an intersection's cross street.</summary>
    public static string Streets(LocationReadModel location, Func<Guid?, string?> labelOf) => Intersection(
        StreetLine(location.StreetNumber, labelOf(location.PreDirectionId), location.StreetAddress, labelOf(location.StreetTypeId), labelOf(location.PostDirectionId)),
        StreetLine(null, labelOf(location.CrossPreDirectionId), location.CrossStreetName, labelOf(location.CrossStreetTypeId), labelOf(location.CrossPostDirectionId)));

    /// <summary>
    /// The street line of a location, falling back to its number and street names when it wasn't resolved. For a kind that is not
    /// a street address, what says where it is (<see cref="PlaceText"/>).
    /// </summary>
    public static string StreetLine(LocationDto location) =>
        !string.IsNullOrWhiteSpace(location.StreetLine)
            ? location.StreetLine
            : JoinComma(
                PlaceText(location) ?? string.Empty,
                Intersection(StreetLine(location.StreetNumber, null, location.StreetAddress, null, null), location.CrossStreetName));

    /// <summary>
    /// "STE 400" from a unit's type and number; the number alone, as typed, when nobody said what it numbers; null when there is
    /// no unit.
    /// </summary>
    public static string? Unit(string? unitType, string? number) =>
        string.Join(' ', new[] { unitType, number }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim())) is { Length: > 0 } unit ? unit : null;

    /// <summary>The address on a location chip or title: "4521 Maple Ave, Plano".</summary>
    public static string ShortAddress(LocationDto location) => JoinComma(StreetLine(location), location.City);

    /// <summary>Street line, city and ZIP: "4521 Maple Ave, Plano 75074".</summary>
    public static string FullAddress(LocationDto location)
    {
        var cityZip = string.Join(' ', new[] { location.City, location.Zip }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
        return JoinComma(StreetLine(location), cityZip);
    }

    /// <summary>
    /// Read models to DTOs with <see cref="LocationDto.StreetLine"/> and <see cref="LocationDto.PlaceNames"/> filled in, resolving
    /// the direction and street type picklist ids of all of them in one query and their names in another, as the screens show them to
    /// <paramref name="user"/>: without what names a protected person they may not know (<see cref="PlaceWords"/>).
    /// </summary>
    /// <param name="names">What a name search shows the user, when it has been read already.</param>
    internal static Task<List<LocationDto>> ToDtosAsync(
        IApplicationDbContext dbContext,
        ICurrentUserContext user,
        Guid jurisdictionId,
        IReadOnlyCollection<LocationReadModel> locations,
        CancellationToken cancellationToken,
        NameSearchScreen? names = null) =>
        ToDtosAsync(dbContext, jurisdictionId, locations, typed => ScreenPseudonyms.ForPlacesAsync(dbContext, user, typed, cancellationToken, names), cancellationToken);

    /// <summary>
    /// The same with everything as recorded, whoever asks: for an output that has its own rule for a protected person's name (a print, a
    /// release copy). Never for a screen.
    /// </summary>
    internal static Task<List<LocationDto>> AsRecordedAsync(
        IApplicationDbContext dbContext, Guid jurisdictionId, IReadOnlyCollection<LocationReadModel> locations, CancellationToken cancellationToken) =>
        ToDtosAsync(dbContext, jurisdictionId, locations, _ => Task.FromResult(PlaceWords.AsRecorded), cancellationToken);

    private static async Task<List<LocationDto>> ToDtosAsync(
        IApplicationDbContext dbContext,
        Guid jurisdictionId,
        IReadOnlyCollection<LocationReadModel> locations,
        Func<IEnumerable<PlaceTyped>, Task<PlaceWords>> wordsOf,
        CancellationToken cancellationToken)
    {
        if (locations.Count == 0)
            return [];
        var labelOf = await LabelsAsync(dbContext, jurisdictionId, locations.SelectMany(l => new[]
        {
            l.PreDirectionId, l.StreetTypeId, l.PostDirectionId, l.CrossPreDirectionId, l.CrossStreetTypeId, l.CrossPostDirectionId,
        }), cancellationToken);

        var locationIds = locations.Select(l => l.Id).ToList();
        var names = (await dbContext.LocationPlaceNames
                .AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && locationIds.Contains(n.LocationId))
                .Select(n => new { n.LocationId, n.SortOrder, n.Name })
                .ToListAsync(cancellationToken))
            .ToLookup(n => n.LocationId, n => (n.SortOrder, n.Name));

        var words = await wordsOf(locations.Select(l => PlaceTyped.Of(l) with { HasOtherNames = names[l.Id].Any() }));

        return locations
            .Select(l => Shown(l.ToDto() with
            {
                PlaceNames = LocationPlaceName.List(l.CommonPlaceName, names[l.Id]),
                Streets = Streets(l, labelOf),
            }, words))
            .ToList();
    }

    /// <summary>A location as <paramref name="words"/> shows it, its <see cref="LocationDto.StreetLine"/> included.</summary>
    /// <param name="recorded">The location as recorded, with its names and its <see cref="LocationDto.Streets"/>.</param>
    internal static LocationDto Shown(LocationDto recorded, PlaceWords words)
    {
        var shown = words.Shown(recorded);
        var description = PlaceWords.InLine(recorded.PlaceDescription, shown.PlaceDescription);
        var point = GeoCoordinates.Text(shown.Latitude, shown.Longitude);
        // Where what the place leads with is hidden, its one-line address can be the only part of the record that gives the street.
        var streets = string.IsNullOrWhiteSpace(shown.Streets) && shown.Kind is LocationKinds.NamedPlace or LocationKinds.DescribedPlace
            && PlaceText(shown.Kind, shown.CommonPlaceName, description, point) is null
                ? words.StreetInAddress(recorded.Id, recorded.Address)
                : shown.Streets;
        return shown with
        {
            StreetLine = JoinComma(
                PlaceTextShown(shown.Kind, shown.CommonPlaceName, description, point, streets) ?? string.Empty,
                streets ?? string.Empty),
        };
    }

    /// <summary>The labels of the direction and street type picklist items among <paramref name="itemIds"/>, read in one query.</summary>
    public static async Task<Func<Guid?, string?>> LabelsAsync(
        IApplicationDbContext dbContext, Guid jurisdictionId, IEnumerable<Guid?> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.OfType<Guid>().Distinct().ToList();
        var labels = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.PicklistItems
                .AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        return id => id is { } value && labels.TryGetValue(value, out var label) ? label : null;
    }

    /// <summary>
    /// A one-line address in the two lines a form asks for: what comes before the city (a place's name, description or coordinates and a
    /// unit included, roadmap 1.12), and the city with what follows it, empty when the address gives no city.
    /// </summary>
    public static (string Street, string City) StreetAndCity(string? address) => AddressLines.StreetAndCity(address);

    private static string JoinComma(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first
        : string.IsNullOrWhiteSpace(first) ? second.Trim()
        : $"{first}, {second.Trim()}";
}
