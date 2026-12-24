using System.Globalization;
using System.Text;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// Reads a table of address ranges (roadmap 1.12, D16), as a dispatch center keeps one: comma-separated, with a header row of
/// <see cref="Columns"/> in any order, each line the numbers of one street that are in an area. A line with a fault is refused by its number
/// and the rest are read; a table without the columns it needs, or with one it does not know, is refused whole, because a direction or a
/// city left unread would put addresses in the wrong area.
/// </summary>
public static class AddressRangeCsvReader
{
    private const string PreDirection = "PreDirection", StreetName = "StreetName", StreetType = "StreetType", PostDirection = "PostDirection",
        FromNumber = "FromNumber", ToNumber = "ToNumber", Side = "Side", City = "City", Zip = "Zip", AreaCode = "AreaCode",
        AreaName = "AreaName", ParentCode = "ParentCode";

    /// <summary>The columns, read whatever their case and spacing ("Street name").</summary>
    public static readonly IReadOnlyList<string> Columns =
        [PreDirection, StreetName, StreetType, PostDirection, FromNumber, ToNumber, Side, City, Zip, AreaCode, AreaName, ParentCode];

    private static readonly IReadOnlyList<string> Required = [StreetName, FromNumber, ToNumber, Side, AreaCode];

    /// <summary>Lines compared for one table: far more than any real one needs, and an end to one made to have no end.</summary>
    private const int MaxComparisons = 50_000_000;

    private sealed record Line(int Number, AddressRangeContent Range, string? AreaName, string? ParentCode);

    public static AreaFileContent Read(ReadOnlySpan<byte> content, CancellationToken cancellationToken = default)
    {
        var rows = Rows(Decode(content), cancellationToken);
        using var row = rows.GetEnumerator();
        if (!row.MoveNext())
            throw new AreaImportRefusedException("The file is empty.");
        var header = row.Current;
        var columns = Header(header.Fields, header.Used);

        var lines = new List<Line>();
        var refused = new List<AreaFileProblem>();
        var count = 0;
        while (row.MoveNext())
        {
            if (++count > AreaFileLimits.MaxAddressRanges)
                throw new AreaImportRefusedException($"The table has more than {AreaFileLimits.MaxAddressRanges:N0} lines, the most a version can hold.");
            var (number, fields, fieldCount, used) = row.Current;
            var (line, problem) = fieldCount != columns.Count && fieldCount != header.Count
                ? (null, $"It has {fieldCount:N0} fields and the header has {header.Count:N0}.")
                : used > columns.Count
                    ? (null, "It holds something in a column that the header does not name.")
                    : ReadLine(number, columns, fields);
            if (line is null)
                refused.Add(new(number, problem!));
            else
                lines.Add(line);
        }
        if (count == 0)
            throw new AreaImportRefusedException("The table has a header and no line.");

        // Overlaps first: a line whose area is named otherwise still says that another line's numbers may be in the wrong area.
        RefuseOverlaps(lines, refused, cancellationToken);
        RefuseOtherWordings(lines, refused);
        refused.Sort((a, b) => a.Number.CompareTo(b.Number));
        if (lines.Count == 0)
            throw new AreaImportRefusedException("No address range could be read: every line of the table was refused.", refused);

        var areas = lines.GroupBy(l => l.Range.AreaCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AreaContent(
                g.First().Range.AreaCode, g.Select(l => l.AreaName).FirstOrDefault(n => n is not null),
                g.Select(l => l.ParentCode).FirstOrDefault(p => p is not null), GeometryJson: null, Box: null))
            .ToDictionary(a => a.Code, StringComparer.OrdinalIgnoreCase);
        if (areas.Count > AreaFileLimits.MaxAreas)
            throw new AreaImportRefusedException($"The table names more than {AreaFileLimits.MaxAreas:N0} areas, the most a version can hold.");
        // One spelling of each code, the first, on the area and on its ranges.
        return new([.. areas.Values], [.. lines.Select(l => l.Range with { AreaCode = areas[l.Range.AreaCode].Code })], refused);
    }

    private static string Decode(ReadOnlySpan<byte> content)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content.StartsWith("\uFEFF"u8) ? content[3..] : content);
        }
        catch (DecoderFallbackException)
        {
            throw new AreaImportRefusedException("The file is not UTF-8 text. Save the table as \"CSV UTF-8 (comma delimited)\".");
        }
    }

    /// <param name="used">The columns up to the last one with a name: a spreadsheet writes the empty ones after it too.</param>
    private static IReadOnlyList<string> Header(IReadOnlyList<string> fields, int used)
    {
        if (used > Columns.Count)
            throw new AreaImportRefusedException($"The header has {used:N0} columns, and this import reads {Columns.Count}: {string.Join(", ", Columns)}.");
        var known = new List<string>();
        foreach (var field in fields.Take(used))
        {
            var letters = string.Concat(field.Where(char.IsLetter));
            var column = Columns.FirstOrDefault(c => c.Equals(letters, StringComparison.OrdinalIgnoreCase))
                ?? throw new AreaImportRefusedException(
                    $"Column {known.Count + 1} of the header is not one this import reads. Take it out, or name it as one of: {string.Join(", ", Columns)}.");
            if (known.Contains(column))
                throw new AreaImportRefusedException($"The header has the column {column} twice.");
            known.Add(column);
        }
        var missing = Required.Except(known).ToList();
        if (!known.Contains(City) && !known.Contains(Zip))
            missing.Add($"{City} or {Zip}");
        return missing.Count == 0
            ? known
            : throw new AreaImportRefusedException($"The header lacks {string.Join(", ", missing)}. Its columns are: {string.Join(", ", Columns)}.");
    }

    private static (Line? Line, string? Problem) ReadLine(int number, IReadOnlyList<string> columns, IReadOnlyList<string> fields)
    {
        string? Field(string column)
        {
            for (var i = 0; i < columns.Count; i++)
                if (columns[i] == column)
                    return fields[i].Trim() is { Length: > 0 } text ? text : null;
            return null;
        }

        var (pre, name, type, post, city) = (Field(PreDirection), Field(StreetName), Field(StreetType), Field(PostDirection), Field(City));
        if (name is null)
            return (null, "It names no street.");
        if (name.Length > AreaAddressRange.StreetNameMaxLength || new[] { pre, type, post }.Any(p => p?.Length > AreaAddressRange.StreetPartMaxLength))
            return (null, $"Its street is longer than {AreaAddressRange.StreetNameMaxLength} characters, or its direction or type than {AreaAddressRange.StreetPartMaxLength}.");
        if (new[] { pre, name, type, post, city }.OfType<string>().Any(t => AgencyRole.UnsafeCharacter(t) is not null))
            return (null, "Its street or city holds a quotation mark or a character that draws nothing.");
        if (LocationMatchKeyBuilder.Street(pre, name, type, post) is not { } streetKey)
            return (null, "The name of its street has no letter or digit.");
        if (!TryNumber(Field(FromNumber), out var from) || !TryNumber(Field(ToNumber), out var to))
            return (null, "Its first and last numbers must be whole numbers of at most nine digits.");
        if (to < from)
            return (null, "Its last number is lower than its first.");
        if (AddressRangeSides.Find(Field(Side)) is not { } side)
            return (null, "Its side is not Odd, Even or Both.");
        if (from == to && side != AddressRangeSides.Both && from % 2 == 0 != (side == AddressRangeSides.Even))
            return (null, "Its one number is not on the side it gives.");
        if (city?.Length > AreaAddressRange.CityMaxLength)
            return (null, $"Its city is longer than {AreaAddressRange.CityMaxLength} characters.");
        var cityKey = LocationMatchKeyBuilder.Text(city);
        if (city is not null && cityKey is null)
            return (null, "The name of its city has no letter or digit.");
        var zip = Field(Zip);
        if (zip is not null && (zip.Length is not (5 or 10) || !zip[..5].All(char.IsAsciiDigit) || (zip.Length == 10 && !(zip[5] == '-' && zip[6..].All(char.IsAsciiDigit)))))
            return (null, "Its ZIP code is not five digits. A spreadsheet drops a zero at the start of one: format the column as text.");
        if (cityKey is null && zip is null)
            return (null, "It gives neither a city nor a ZIP code.");
        var areaCode = Field(AreaCode);
        if (Area.CodeRefusal(areaCode) is { } codeRefusal)
            return (null, codeRefusal.Replace("Its code", "Its area's code").Replace("It has no code", "It names no area"));
        var (areaName, parentCode) = (Field(AreaName), Field(ParentCode));
        if (Area.NameRefusal(areaName) is { } nameRefusal)
            return (null, nameRefusal.Replace("Its name", "Its area's name"));
        if (parentCode is not null && Area.CodeRefusal(parentCode) is not null)
            return (null, $"The code of its area's parent is longer than {Area.CodeMaxLength} characters or holds a character that no code can.");
        return (new(number, new(pre, name, type, post, streetKey, from, to, side, city, cityKey, zip?[..5], areaCode!), areaName, parentCode), null);
    }

    private static bool TryNumber(string? text, out int number)
    {
        number = 0;
        return text is { Length: <= 9 } && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>A line that names an area, or the area it is within, otherwise than the first line that did.</summary>
    private static void RefuseOtherWordings(List<Line> lines, List<AreaFileProblem> refused)
    {
        Refuse(l => l.AreaName, "name", StringComparer.Ordinal);
        Refuse(l => l.ParentCode, "parent", StringComparer.OrdinalIgnoreCase);

        void Refuse(Func<Line, string?> of, string what, StringComparer comparer)
        {
            var first = new Dictionary<string, Line>(StringComparer.OrdinalIgnoreCase);
            lines.RemoveAll(line =>
            {
                if (of(line) is not { } said || first.TryAdd(line.Range.AreaCode, line) || comparer.Equals(of(first[line.Range.AreaCode]), said))
                    return false;
                refused.Add(new(line.Number, $"It gives its area another {what} than line {first[line.Range.AreaCode].Number} does."));
                return true;
            });
        }
    }

    /// <summary>
    /// Numbers of one street that two lines put in different areas: neither line can be known to be the right one, so neither is taken.
    /// </summary>
    private static void RefuseOverlaps(List<Line> lines, List<AreaFileProblem> refused, CancellationToken cancellationToken)
    {
        var other = new Dictionary<int, int>();
        var comparisons = 0;
        foreach (var street in lines.GroupBy(l => l.Range.StreetKey, StringComparer.Ordinal))
        {
            var inOrder = street.OrderBy(l => l.Range.FromNumber).ThenBy(l => l.Number).ToList();
            for (var i = 0; i < inOrder.Count; i++)
            {
                if (i % 256 == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var one = inOrder[i];
                for (var j = i + 1; j < inOrder.Count && inOrder[j].Range.FromNumber <= one.Range.ToNumber; j++)
                {
                    if (++comparisons > MaxComparisons)
                        throw new AreaImportRefusedException("The table has too many ranges over one another on one street to be checked. Give each number of a street once.");
                    var next = inOrder[j];
                    if (string.Equals(one.Range.AreaCode, next.Range.AreaCode, StringComparison.OrdinalIgnoreCase) || !ShareANumber(one.Range, next.Range) || !SamePlace(one.Range, next.Range))
                        continue;
                    other.TryAdd(one.Number, next.Number);
                    other.TryAdd(next.Number, one.Number);
                }
            }
        }
        lines.RemoveAll(l => other.ContainsKey(l.Number));
        refused.AddRange(other.Select(o => new AreaFileProblem(o.Key, $"It holds numbers that line {o.Value} puts in another area.")));
    }

    private static bool ShareANumber(AddressRangeContent one, AddressRangeContent other)
    {
        if (!AddressRangeSides.Meet(one.Side, other.Side))
            return false;
        var (from, to) = (Math.Max(one.FromNumber, other.FromNumber), Math.Min(one.ToNumber, other.ToNumber));
        var side = one.Side == AddressRangeSides.Both ? other.Side : one.Side;
        // One number left of both, and it is on the other side of the street.
        return from < to || (from == to && (side == AddressRangeSides.Both || from % 2 == 0 == (side == AddressRangeSides.Even)));
    }

    /// <summary>
    /// They say the same of where they are, and nothing that differs. A line with a city alone and one with a ZIP code alone may be two
    /// streets of one name in two towns, so they are both taken.
    /// </summary>
    private static bool SamePlace(AddressRangeContent one, AddressRangeContent other) =>
        (one.CityKey is null || other.CityKey is null || one.CityKey == other.CityKey)
        && (one.Zip is null || other.Zip is null || one.Zip == other.Zip)
        && ((one.CityKey is not null && other.CityKey is not null) || (one.Zip is not null && other.Zip is not null));

    /// <summary>
    /// The rows of the text as RFC 4180 writes them, blank lines left out: each with the number of the line it starts on, the first being
    /// 1. A quoted field can hold commas, quotes written twice and line breaks. Of a row with more fields than there are columns, the
    /// fields past those are counted and not kept; <c>Used</c> counts them up to the last that is not blank. Each character is looked at
    /// once, whatever the file holds.
    /// </summary>
    private static IEnumerable<(int Number, IReadOnlyList<string> Fields, int Count, int Used)> Rows(string text, CancellationToken cancellationToken)
    {
        var (at, line, read) = (0, 1, 0);
        var field = new StringBuilder();
        while (at < text.Length)
        {
            var start = line;
            var fields = new List<string>();
            var (count, used) = (0, 0);
            // Whether the field holds nothing but spaces so far.
            var blankField = true;
            var quoted = false;
            var ended = false;
            while (!ended)
            {
                if (++read % 65_536 == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var c = at < text.Length ? text[at++] : '\0';
                var atEnd = c == '\0' && at >= text.Length;
                if (quoted)
                {
                    if (atEnd)
                        throw new AreaImportRefusedException($"A quotation mark opened on line {start} is never closed.");
                    if (c == '\n')
                        line++;
                    if (c != '"')
                        Append(c);
                    else if (at < text.Length && text[at] == '"')
                        Append(text[at++]);
                    else
                        quoted = false;
                }
                else if (atEnd || c is '\r' or '\n')
                {
                    if (c == '\r' && at < text.Length && text[at] == '\n')
                        at++;
                    if (!atEnd)
                        line++;
                    EndField();
                    ended = true;
                }
                else if (c == ',')
                {
                    EndField();
                }
                else if (c == '"' && blankField)
                {
                    field.Clear();
                    quoted = true;
                }
                else
                {
                    Append(c);
                }
            }
            if (used > 0)
                yield return (start, fields, count, used);

            void Append(char c)
            {
                field.Append(c);
                blankField &= char.IsWhiteSpace(c);
            }

            void EndField()
            {
                if (++count <= Columns.Count)
                    fields.Add(field.ToString());
                field.Clear();
                (used, blankField) = (blankField ? used : count, true);
            }
        }
    }
}
