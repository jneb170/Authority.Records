using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations;

/// <summary>
/// The one way a location's match keys (<see cref="LocationMatchKeys"/>; roadmap 1.12, D31) are made, and what is typed is brought
/// to the same form: capitals, no accents, no punctuation, single spaces, a direction and a street type as their standard
/// abbreviation. A direction or type counts as one where the location stores it as a picklist item, at the ends of a street typed as
/// one text ("North Main Street"), and beside a road's number ("Highway 75 North"), so both ways to record a street have one key.
/// Numbers and ordinals stay as written.
/// </summary>
public static partial class LocationMatchKeyBuilder
{
    /// <summary>
    /// Works out the location's keys and sets them. Every handler that makes a location or saves its details calls this before it
    /// saves; one that did not would leave the location without keys until the next start.
    /// </summary>
    public static async Task SetAsync(IApplicationDbContext db, Location location, CancellationToken cancellationToken) =>
        location.SetMatchKeys(await OfAsync(db, location.JurisdictionId, new LocationKeyParts(
            location.StreetNumber,
            location.PreDirectionId, location.StreetAddress, location.StreetTypeId, location.PostDirectionId,
            location.CrossPreDirectionId, location.CrossStreetName, location.CrossStreetTypeId, location.CrossPostDirectionId,
            location.City, location.AptSuite, location.AllPlaceNames), cancellationToken));

    /// <summary>The keys of these parts, with the jurisdiction's picklists.</summary>
    public static async Task<LocationMatchKeys> OfAsync(
        IApplicationDbContext db, Guid jurisdictionId, LocationKeyParts parts, CancellationToken cancellationToken)
    {
        var ids = new[]
        {
            parts.PreDirectionId, parts.StreetTypeId, parts.PostDirectionId,
            parts.CrossPreDirectionId, parts.CrossStreetTypeId, parts.CrossPostDirectionId,
        }.OfType<Guid>().Distinct().ToList();
        var values = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PicklistItems.AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Value, cancellationToken);
        return Of(parts, values);
    }

    /// <summary>The keys of these parts.</summary>
    /// <param name="valueOf">The values of the direction and street type picklist items, by id. An item that is not there counts for nothing.</param>
    public static LocationMatchKeys Of(LocationKeyParts parts, IReadOnlyDictionary<Guid, string> valueOf)
    {
        string? Value(Guid? id) => id is { } item ? valueOf.GetValueOrDefault(item) : null;
        return new(
            StreetNumberValue(parts.StreetNumber),
            Street(Value(parts.PreDirectionId), parts.StreetAddress, Value(parts.StreetTypeId), Value(parts.PostDirectionId)),
            Street(Value(parts.CrossPreDirectionId), parts.CrossStreetName, Value(parts.CrossStreetTypeId), Value(parts.CrossPostDirectionId)),
            Text(parts.City),
            Unit(parts.AptSuite),
            [.. parts.PlaceNames.Select(Text)]);
    }

    /// <summary>
    /// The number a street number begins with: 1234 of "1234", "1234-1240" and "1234B"; null of one that begins with none
    /// ("N54W16164") or with more digits than a street number has.
    /// </summary>
    public static int? StreetNumberValue(string? streetNumber)
    {
        var text = streetNumber.AsSpan().Trim();
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
            digits++;
        return digits is > 0 and <= 9 ? int.Parse(text[..digits], NumberStyles.None, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// The whole street number, for telling one from another: "123B", "123 b" and "123-B" are the same, and "1234-1240" is not "1234".
    /// Null when it has no letter or digit.
    /// </summary>
    public static string? Number(string? streetNumber) =>
        string.Join(' ', NumberPart().Matches(streetNumber ?? "").Select(m => m.Value.ToUpperInvariant().TrimStart('0') is { Length: > 0 } part ? part : "0"))
            is { Length: > 0 } number ? number : null;

    [GeneratedRegex(@"\p{Nd}+|\p{L}+|\p{No}", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPart();

    /// <summary>
    /// "N MAIN ST" of the street's parts. What the street's own text says of its direction or type is read only where its part does
    /// not say it, and is not repeated where both do. Null when the street has no name.
    /// </summary>
    /// <param name="preDirection">The value of the direction's picklist item, as <paramref name="streetType"/> and <paramref name="postDirection"/> are.</param>
    public static string? Street(string? preDirection, string? name, string? streetType, string? postDirection)
    {
        var words = Words(name);
        if (words.Count == 0)
            return null;
        var (pre, type, post) = (Direction(preDirection), Type(streetType), Direction(postDirection));

        // "Oak Ave NW", "IH 35 North": a direction at the end is one only after a street type or a road's number, so "Avenue N" keeps its letter.
        if (words.Count > 1 && IsDirection(words[^1]) && (char.IsAsciiDigit(words[^2][0]) || (words.Count > 2 && IsType(words[^2]))))
            Take(^1, Direction, ref post);
        if (words.Count > 1 && IsType(words[^1]))
            Take(^1, Type, ref type);
        // Last, and only while a name is left: "North St" is the street named North.
        if (words.Count > 1 && IsDirection(words[0]))
            Take(0, Direction, ref pre);
        // "Highway 75", "Avenue K": a road known by its number or letter has its type before it, and its part does not say it again.
        for (var i = 0; i < words.Count - 1; i++)
            if (char.IsAsciiDigit(words[i + 1][0]) || words[i + 1].Length == 1)
            {
                words[i] = Type(words[i])!;
                type = type == words[i] ? null : type;
            }
        // So has a highway whose name is its number alone; "15 St" stays as it is said.
        if (type == "HWY" && words.Count == 1 && words[0].All(char.IsAsciiDigit))
            (words[0], type) = ($"{type} {words[0]}", null);
        return Joined([pre, .. words, type, post]);

        // The word is the street's part, unless the part says something else ("N" and "East Ridge").
        void Take(Index at, Func<string, string?> standard, ref string? part)
        {
            var word = standard(words[at]);
            if (part is not null && part != word)
                return;
            part = word;
            words.RemoveAt(at.GetOffset(words.Count));
        }
    }

    /// <summary>
    /// The forms of a street typed as one text that a key can hold: as <see cref="Street"/> makes one, and as typed, for a text that
    /// is only part of a street ("North"). A direction before a name that ends as a type does is also looked for as that ("N LOOP" of
    /// "North Loop"): a street of that name has a type of its own after it ("N LOOP BLVD"). A street type alone ("Highway") is also looked
    /// for before a road's number or letter, by the space after its abbreviation ("HWY 75"). None when the text has no letter or digit.
    /// </summary>
    public static IReadOnlyList<string> TypedStreet(string? text)
    {
        var typed = Text(text);
        var words = Words(text);
        var directed = words.Count > 1 && IsDirection(words[0]) ? Joined([Direction(words[0]), .. words.Skip(1)]) : null;
        return new[] { Street(null, text, null, null), typed, directed, typed is not null && IsType(typed) ? Type(typed) + " " : null }
            .OfType<string>().Distinct().ToList();
    }

    /// <summary>A city's or a place name's words: "H.E.B. & Joe's" is "HEB AND JOES". Null when it has no letter or digit.</summary>
    public static string? Text(string? text) => Joined(Words(text));

    /// <summary>
    /// A unit's number without the words for what it is: "Apt 4", "#4" and "4" are "4"; "Bldg 2 Apt 4" is "2 4". A unit that is only
    /// such a word ("Trailer") keeps it.
    /// </summary>
    public static string? Unit(string? aptSuite)
    {
        var words = Words(aptSuite);
        var numbers = words.Where(w => !UnitWords.ContainsKey(w)).ToList();
        return Joined(numbers.Count > 0 ? numbers : words);
    }

    /// <summary>
    /// What a unit's number numbers, one of <see cref="LocationUnitTypes"/>: as recorded, else the word beside the last number of the unit's
    /// text ("Bldg 2 Apt 4" is an apartment), because no location from before the type had its own field has one. Null when neither says, or
    /// only that it is a unit.
    /// </summary>
    public static string? UnitType(string? unitType, string? aptSuite)
    {
        var words = Words(aptSuite);
        var number = words.FindLastIndex(w => !UnitWords.ContainsKey(w));
        var type = LocationUnitTypes.Find(unitType) ?? TypeAt(number - 1) ?? TypeAt(number + 1);
        return type == LocationUnitTypes.Unit ? null : type;

        string? TypeAt(int at) => at >= 0 && at < words.Count ? UnitWords.GetValueOrDefault(words[at]) : null;
    }

    /// <summary>The words for a unit, as their code and written out, each with its type; the last two say only that a number follows.</summary>
    private static readonly IReadOnlyDictionary<string, string?> UnitWords = LocationUnitTypes.All
        .SelectMany(t => new[] { t, LocationUnitTypes.Label(t).ToUpperInvariant() }.Distinct(), (type, word) => (Word: word, Type: (string?)type))
        .Append(("NO", null)).Append(("NUMBER", null))
        .ToDictionary(w => w.Word, w => w.Type, StringComparer.Ordinal);

    private static bool IsDirection(string word) => AddressWords.DirectionForms(word).Count > 0;

    private static bool IsType(string word) => AddressWords.StreetTypeForms(word).Count > 0;

    /// <summary>The direction's standard abbreviation; a picklist's own direction as it is.</summary>
    private static string? Direction(string? value) => Standard(value, AddressWords.DirectionForms);

    private static string? Type(string? value) => Standard(value, AddressWords.StreetTypeForms);

    private static string? Standard(string? value, Func<string, IReadOnlyList<string>> formsOf) =>
        Text(value) is { } text ? formsOf(text).FirstOrDefault() ?? text : null;

    private static string? Joined(IEnumerable<string?> words)
    {
        var key = string.Join(' ', words.Where(w => !string.IsNullOrEmpty(w)));
        return key.Length == 0 ? null : key.Length > LocationMatchKeys.MaxLength ? key[..LocationMatchKeys.MaxLength].TrimEnd() : key;
    }

    /// <summary>
    /// The text's words, however long they are together: letters and digits in capitals, in their plain form (<see cref="PlainLetters"/>). A full
    /// stop or an apostrophe joins what it stands between ("O'Brien" is OBRIEN, "N.W." is NW), "&amp;" is the word AND, and any other mark
    /// parts two words. So does a code unit that is no character (half of a surrogate pair, U+FFFE), which old or imported text can hold and
    /// <c>Normalize</c> throws on.
    /// </summary>
    internal static List<string> Words(string? text)
    {
        var words = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return words;

        var word = new StringBuilder(text.Length);
        void End()
        {
            if (word.Length > 0)
                words.Add(word.ToString());
            word.Clear();
        }
        // EnumerateRunes gives a replacement character, a mark like any other, for half of a pair.
        var readable = string.Concat(text.EnumerateRunes().Select(r => r.Value == 0xFFFE ? " " : r.ToString()));
        foreach (var c in readable.Normalize(NormalizationForm.FormD))
        {
            // Some of these Unicode calls letters, so they are looked for first.
            if (c is '.' or '\'' or '`' or '\u00b4' or '\u2018' or '\u2019' or '\u02bb' or '\u02bc')
                continue;
            if (char.IsLetterOrDigit(c))
                word.Append(PlainLetters.Of(c).ToUpperInvariant());
            else if (c == '&')
            {
                End();
                words.Add("AND");
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                End();
        }
        End();
        return words;
    }
}

/// <summary>What a location's match keys are made of, read from the location or its row.</summary>
/// <param name="PlaceNames">Every name the location is known by, in order.</param>
public sealed record LocationKeyParts(
    string? StreetNumber,
    Guid? PreDirectionId, string? StreetAddress, Guid? StreetTypeId, Guid? PostDirectionId,
    Guid? CrossPreDirectionId, string? CrossStreetName, Guid? CrossStreetTypeId, Guid? CrossPostDirectionId,
    string? City, string? AptSuite, IReadOnlyList<string> PlaceNames)
{
    /// <summary>The parts of a location that is not saved, or not as it will be.</summary>
    public static LocationKeyParts Of(LocationContent content) => new(
        content.StreetNumber,
        content.PreDirectionId, content.StreetAddress, content.StreetTypeId, content.PostDirectionId,
        content.CrossPreDirectionId, content.CrossStreetName, content.CrossStreetTypeId, content.CrossPostDirectionId,
        content.City, content.AptSuite, content.PlaceNames);
}
