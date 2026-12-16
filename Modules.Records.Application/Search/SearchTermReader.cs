using System.Globalization;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search;

/// <summary>
/// What a term typed in the search box can be read as (roadmap 1.14, D3, A5): its words, the whole term as one token,
/// and each number reading a source may ask for. Read once, by <see cref="SearchTermReader"/>, so every group reads the
/// term the same way; a source uses only the readings it needs.
/// </summary>
/// <param name="Token">The term trimmed, its runs of white space made one space: a report number is matched against it whole.</param>
/// <param name="Words">The token's words, in order; a word holds at least one letter or digit.</param>
/// <param name="RecordNumber">The term as a record number, when it is 1 to 15 digits and nothing else.</param>
/// <param name="PlatePattern">The term as a plate pattern over normalised plate numbers (<see cref="VehiclePlateSearch.ToLikePattern"/>).</param>
/// <param name="Vin">The term as a normalised VIN (<see cref="VehicleNumbers.NormalizeVin"/>), whole or, see <paramref name="VinIsSuffix"/>, its end.</param>
/// <param name="VinIsSuffix">Whether <paramref name="Vin"/> is also matched as the end of longer VINs (<see cref="VehicleVinSearch.IsSuffix"/>).</param>
/// <param name="SerialFragment">The term as a serial or owner-applied number fragment (<see cref="PropertyNumbers.Normalize"/>).</param>
/// <param name="DateOfBirth">The first word that is a whole date, written M/D/YYYY or YYYY-MM-DD, on or before today.</param>
/// <param name="ModelYear">The first word of four digits from 1900 to next year.</param>
/// <param name="LooksLikeNumber">Every word holds a digit: the report groups come first (D2).</param>
public sealed record SearchTerm(
    string Token,
    IReadOnlyList<string> Words,
    long? RecordNumber,
    string? PlatePattern,
    string? Vin,
    bool VinIsSuffix,
    string? SerialFragment,
    DateOnly? DateOfBirth,
    int? ModelYear,
    bool LooksLikeNumber)
{
    /// <summary>A term of one or two digits: a record number and nothing else (D3).</summary>
    public bool IsRecordNumberOnly => RecordNumber is not null && Token.Length <= 2;
}

/// <summary>
/// Reads a search term (roadmap 1.14, D3, A5): pure, so each reading is tested by table. The validator decides whether a
/// term may be searched at all (<see cref="Refusal"/>); <see cref="Read"/> takes one it accepted.
/// </summary>
public static class SearchTermReader
{
    public const int MaxLength = 100;
    public const int MaxWords = 6;

    /// <summary>The fewest letters and digits a term holds in all, unless it is digits only (a record number).</summary>
    public const int MinimumCharacters = 3;

    /// <summary>The most digits a record number has; a longer run of digits is not one.</summary>
    public const int MaxRecordNumberDigits = 15;

    /// <summary>The most words a plate, VIN or serial is typed as ("ABC 1234").</summary>
    private const int MaxNumberWords = 2;

    private static readonly string[] DateFormats = ["M/d/yyyy", "yyyy-MM-dd"];

    public static SearchTerm Read(string term, DateOnly today)
    {
        var token = string.Join(' ', Split(term));
        var words = Split(term).Where(w => w.Any(char.IsLetterOrDigit)).ToList();
        var digitsOnly = token.Length > 0 && token.All(char.IsAsciiDigit);
        long? recordNumber = digitsOnly && token.Length <= MaxRecordNumberDigits ? long.Parse(token, CultureInfo.InvariantCulture) : null;
        var looksLikeNumber = words.Count > 0 && words.All(w => w.Any(char.IsAsciiDigit));

        // One or two digits: a record number only (D3), as no other reading means anything that short.
        if (digitsOnly && token.Length <= 2)
            return new SearchTerm(token, words, recordNumber, null, null, false, null, null, null, true);

        string? plate = null, vin = null, serial = null;
        var vinIsSuffix = false;
        if (words.Count is > 0 and <= MaxNumberWords)
        {
            var known = token.Count(char.IsAsciiLetterOrDigit);
            if (known <= VehicleNumbers.PlateMaxLength)
                plate = VehiclePlateSearch.ToLikePattern(token);

            // A VIN or a serial holds a digit, and is typed without the plate search's wildcards.
            if (token.Any(char.IsAsciiDigit) && !token.Contains('?') && !token.Contains('*'))
            {
                if (VehicleNumbers.NormalizeVin(token) is { Length: >= VehicleNumbers.VinMinLength and <= VehicleNumbers.VinMaxLength } normalVin)
                {
                    vin = normalVin;
                    vinIsSuffix = VehicleVinSearch.IsSuffix(normalVin);
                }

                var normalSerial = PropertyNumbers.Normalize(token);
                if (PropertyNumbers.IsMatchable(normalSerial))
                    serial = normalSerial;
            }
        }

        DateOnly? dateOfBirth = null;
        int? modelYear = null;
        foreach (var word in words)
        {
            if (dateOfBirth is null && DateOfBirthOf(word, today) is { } date)
                dateOfBirth = date;
            if (modelYear is null && word.Length == 4 && word.All(char.IsAsciiDigit)
                && int.Parse(word, CultureInfo.InvariantCulture) is var year && year >= 1900 && year <= today.Year + 1)
                modelYear = year;
        }

        return new SearchTerm(token, words, recordNumber, plate, vin, vinIsSuffix, serial, dateOfBirth, modelYear, looksLikeNumber);
    }

    /// <summary>A word as a date of birth (M/d/yyyy or yyyy-MM-dd, not after today), or null.</summary>
    internal static DateOnly? DateOfBirthOf(string word, DateOnly today) =>
        DateOnly.TryParseExact(word, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date <= today
            ? date
            : null;

    /// <summary>
    /// Why the term cannot be searched, or null when it can (D3, A5): empty; over <see cref="MaxLength"/> characters or
    /// <see cref="MaxWords"/> words; fewer than <see cref="MinimumCharacters"/> letters and digits unless it is digits
    /// only; or no word of two letters or digits and no number reading. A short term's message says how to find a
    /// two-letter surname.
    /// </summary>
    public static string? Refusal(string? term)
    {
        if (string.IsNullOrWhiteSpace(term))
            return "Enter something to search for.";
        var trimmed = term.Trim();
        if (trimmed.Length > MaxLength)
            return $"Enter at most {MaxLength} characters.";
        var words = Split(trimmed);
        if (words.Count > MaxWords)
            return $"Enter at most {MaxWords} words.";
        if (trimmed.All(char.IsAsciiDigit))
            return null;

        const string ShortTerm = "To find a two-letter surname, add a first name or initial, or a date of birth.";
        if (trimmed.Count(char.IsLetterOrDigit) < MinimumCharacters)
            return $"Enter at least {MinimumCharacters} letters or digits. {ShortTerm}";

        // A5: a word of two or more characters, or a number reading. A plate, VIN or serial is read from at most two words
        // holding four or more letters and digits, and a date is one word, so a term without a two-character word has
        // none of them.
        if (!words.Any(w => w.Count(char.IsLetterOrDigit) >= 2))
            return $"Enter a word of at least two letters or digits. {ShortTerm}";
        return null;
    }

    private static List<string> Split(string term) =>
        term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
