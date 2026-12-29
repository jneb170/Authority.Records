using Modules.Records.Application.Locations;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common;

/// <summary>
/// A location as one line of text, from the record alone: for the copies of a person that reports keep, and for lists that name
/// a location without its picklist labels. A place that is not a street address leads with what says where it is (its name, its
/// description or its coordinates; roadmap 1.12), and an intersection has both its streets. Never for a public output.
/// <para>Every caller says what its reader is shown of a protected person's own place: a screen by
/// <see cref="ScreenPseudonyms.ForPlacesAsync(Abstractions.IApplicationDbContext, Domain.Abstractions.ICurrentUserContext, IEnumerable{LocationReadModel}, CancellationToken, NameSearchScreen?)"/>,
/// and a copy that a record keeps, or an output with a rule of its own, by <see cref="PlaceWords.AsRecorded"/>.</para>
/// </summary>
internal static class LocationAddressText
{
    /// <summary>The longest text given: what the copies that keep it hold.</summary>
    public const int MaxLength = 500;

    public static string? Format(Location? location, PlaceWords words) => location is null ? null : Format(PartsOf(location, words));

    public static string? Format(LocationReadModel? location, PlaceWords words) => location is null ? null : Format(PartsOf(location, words));

    /// <summary>
    /// The few words that name a location of any kind but a street address, whose own readers differ in what they lead with: an
    /// intersection's streets, a place's name or description, the coordinates. Null for a street address.
    /// </summary>
    public static string? PlaceLabel(LocationReadModel location, PlaceWords words) =>
        location.Kind == LocationKinds.Address ? null : PartsOf(location, words) is var parts ? Lead(parts) ?? Where(parts) : null;

    /// <summary>What <see cref="PlaceLabel"/> leaves out: the address or city of a place that leads with something else.</summary>
    public static string? PlaceDetail(LocationReadModel location, PlaceWords words) =>
        location.Kind != LocationKinds.Address && PartsOf(location, words) is var parts && Lead(parts) is not null ? Where(parts) : null;

    /// <summary>What names the location in a list of records of every type: its place or its address, else its number.</summary>
    public static string Identifier(LocationReadModel location, PlaceWords words) =>
        PlaceLabel(location, words)
        ?? Given(words.AddressInLine(location.Id, location.Address))
        ?? Given(words.FirstName(location.Id, location.CommonPlaceName))
        ?? Given(location.StreetAddress)
        ?? $"#{location.RecordNumber}";

    private static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>What <see cref="Lead"/> and <see cref="Where"/> read. Only what its kind shows is asked for: the audit row names whom it says.</summary>
    private sealed record Parts(
        string Kind, string? Address, string? StreetNumber, string StreetAddress, string? CrossStreetName, string City, string? Zip,
        string? CommonPlaceName, string? PlaceDescription, string? Coordinates);

    private static Parts PartsOf(Location l, PlaceWords words) => new(
        l.Kind, words.AddressInLine(l.Id, l.Address), l.StreetNumber, l.StreetAddress, l.CrossStreetName, l.City, l.Zip,
        l.Kind == LocationKinds.NamedPlace ? words.FirstName(l.Id, l.CommonPlaceName) : null,
        l.Kind == LocationKinds.DescribedPlace ? words.TextInLine(l.Id, l.PlaceDescription) : null, GeoCoordinates.Text(l.Latitude, l.Longitude));

    private static Parts PartsOf(LocationReadModel l, PlaceWords words) => new(
        l.Kind, words.AddressInLine(l.Id, l.Address), l.StreetNumber, l.StreetAddress, l.CrossStreetName, l.City, l.Zip,
        l.Kind == LocationKinds.NamedPlace ? words.FirstName(l.Id, l.CommonPlaceName) : null,
        l.Kind == LocationKinds.DescribedPlace ? words.TextInLine(l.Id, l.PlaceDescription) : null, GeoCoordinates.Text(l.Latitude, l.Longitude));

    private static string? Format(Parts location)
    {
        var lead = Lead(location);
        var where = Where(location);
        if (lead is null || where is null)
            return Cut(lead ?? where, MaxLength);
        // An address that already begins with the place's name says it once.
        if (where.StartsWith(lead, StringComparison.OrdinalIgnoreCase))
            return Cut(where, MaxLength);
        // A long description is what gives way, never the address behind it.
        return Cut(lead, MaxLength - where.Length - 2) is { Length: > 0 } shown ? $"{shown}, {where}" : Cut(where, MaxLength);
    }

    /// <summary>What a place that is not found by its street leads with.</summary>
    private static string? Lead(Parts location) => LocationAddressFormatter.PlaceTextShown(
        location.Kind, location.CommonPlaceName, location.PlaceDescription, location.Coordinates, Given(location.Address) ?? Street(location));

    /// <summary>The one-line address, else the street or streets, the city and the ZIP code.</summary>
    private static string? Where(Parts location)
    {
        if (!string.IsNullOrWhiteSpace(location.Address))
            return location.Address;

        return Join(", ", Street(location), location.City, location.Zip) is { Length: > 0 } text ? text : null;
    }

    private static string Street(Parts location) => LocationAddressFormatter.Intersection(
        Join(" ", location.StreetNumber, location.StreetAddress), location.CrossStreetName);

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(value => !string.IsNullOrWhiteSpace(value)));

    /// <summary>Cut between words, with the cut word dropped: part of a protected person's name would not be found and withheld.</summary>
    private static string? Cut(string? text, int length) =>
        text is null || text.Length <= length ? text
        : length <= 1 ? string.Empty
        : text[..Math.Max(0, text.LastIndexOf(' ', length - 1))].TrimEnd() + "…";
}
