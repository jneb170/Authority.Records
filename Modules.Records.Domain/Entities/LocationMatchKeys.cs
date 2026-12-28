namespace Modules.Records.Domain.Entities;

/// <summary>
/// The standardized forms of a location's parts (roadmap 1.12, D31), which searching and duplicate matching compare in the
/// database: "123 North Main Street" and "123 N Main St" have the same. Derived from what the location holds and the picklists'
/// values, so they are never shown, printed or sent, and are no part of what a person saved.
/// </summary>
/// <param name="StreetNumberValue">The street number's leading digits as a number ("1234-1240" and "1234B" are 1234), for a range of numbers.</param>
/// <param name="StreetKey">The street: its direction, name, type and direction after.</param>
/// <param name="CrossStreetKey">An intersection's second street, in the same form.</param>
/// <param name="CityKey">The city.</param>
/// <param name="UnitKey">The unit's number, without the word for what it is ("Apt 4", "#4" and "4" are the same).</param>
/// <param name="NameKeys">One for each of <see cref="Location.AllPlaceNames"/>, in order.</param>
public sealed record LocationMatchKeys(
    int? StreetNumberValue,
    string? StreetKey,
    string? CrossStreetKey,
    string? CityKey,
    string? UnitKey,
    IReadOnlyList<string?> NameKeys)
{
    /// <summary>The longest key; a longer one is cut, the same way wherever it is made.</summary>
    public const int MaxLength = 250;
}
