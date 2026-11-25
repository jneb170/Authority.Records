using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>
/// Reads the PDF417 barcode on the back of a US or Canadian driver licence or ID card, encoded to
/// the AAMVA DL/ID Card Design Standard, from the text a keyboard-wedge scanner types or a user
/// pastes (roadmap 2.1; see the <c>rms-interfaces</c> skill). Pure: no I/O, no logging, and it
/// never throws on bad input; anything it cannot use comes back as a failed result with a reason.
/// <para>
/// The file is a compliance indicator (<c>@</c>), the separators (LF, RS, CR), the file type
/// (<c>ANSI </c>), the issuer number, the AAMVA version, the jurisdiction version (from version 2),
/// a count of subfiles and a directory of them, then the subfiles. The DL or ID subfile holds
/// elements, each a three-letter identifier and its value, ended by a line feed.
/// </para>
/// <para>
/// Elements are found by identifier, never by position or by the directory's byte offsets, because
/// some issuers get the offsets wrong and because a wedge scanner changes the byte count when it
/// drops or translates control characters. CR, CRLF and the textual stand-ins some scanners send
/// (<c>&lt;LF&gt;</c>, <c>[CR]</c>) all count as separators. When the separators are gone
/// altogether the elements are split on the identifiers the card's version uses, and the result
/// carries a warning to check every field.
/// </para>
/// <para>
/// Version differences handled: version 1 has a single full-name element (DAA, "LAST,FIRST,MIDDLE"),
/// a residence address (DAL to DAP) beside the mailing one, height in feet and inches or in
/// centimetres (DAV), and year-first dates; versions 2 and 3 give the given names together (DCT);
/// version 4 and later give first and middle names separately (DAC, DAD) with truncation flags
/// (DDE, DDF, DDG) and height with a unit ("070 in", "178 cm"). Dates are MMDDCCYY on US cards
/// and CCYYMMDD on Canadian cards; as the two can't both be valid dates, a date that fails in
/// the expected order is read in the other.
/// </para>
/// </summary>
public static class AamvaBarcodeParser
{
    /// <summary>Well above the largest real payload (a few kilobytes), to bound the work done.</summary>
    public const int MaxInputLength = 10_000;

    public const string NothingScannedMessage = "Nothing was scanned.";

    public const string TooLongMessage =
        "The scan is too long to be a driver licence barcode. Scan only the large barcode on the back of the card.";

    public const string NotALicenseMessage =
        "This doesn't look like a driver licence or ID card barcode. Scan the large barcode on the back of the card, or type the details in.";

    public const string NoHeaderWarning =
        "The scan had no AAMVA header, so the fields were found by their identifiers. Check each one against the card.";

    public const string SeparatorsDroppedWarning =
        "The scanner dropped the breaks between fields, so some may be split in the wrong place. Check each one against the card, or set the scanner to send control characters.";

    public const string UnsplitFullNameWarning =
        "The card gives the name as one field that could not be split into last, first and middle names. Enter the name by hand.";

    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "NONE", "UNAVL", "UNAV", "UNK", "UNKNOWN"
    };

    private static readonly HashSet<string> CanadianJurisdictions = new(StringComparer.OrdinalIgnoreCase)
    {
        "AB", "BC", "MB", "NB", "NL", "NS", "NT", "NU", "ON", "PE", "QC", "SK", "YT"
    };

    // Element identifiers by card version, used to split a scan whose separators were dropped.
    // Version 1 has its own set (DAA to DBS); later versions share most of theirs.
    private static readonly HashSet<string> Version1Elements = new(StringComparer.Ordinal)
    {
        "DAA", "DAB", "DAC", "DAD", "DAE", "DAF", "DAG", "DAH", "DAI", "DAJ", "DAK", "DAL", "DAM",
        "DAN", "DAO", "DAP", "DAQ", "DAR", "DAS", "DAT", "DAU", "DAV", "DAW", "DAX", "DAY", "DAZ",
        "DBA", "DBB", "DBC", "DBD", "DBE", "DBF", "DBG", "DBH", "DBI", "DBJ", "DBK", "DBL", "DBM",
        "DBN", "DBO", "DBP", "DBQ", "DBR", "DBS"
    };

    private static readonly HashSet<string> LaterElements = new(StringComparer.Ordinal)
    {
        "DCA", "DCB", "DCD", "DBA", "DCS", "DCT", "DAC", "DAD", "DBD", "DBB", "DBC", "DAY", "DAU",
        "DAG", "DAH", "DAI", "DAJ", "DAK", "DAQ", "DCF", "DCG", "DDE", "DDF", "DDG", "DAZ", "DCI",
        "DCJ", "DCK", "DBN", "DBG", "DBS", "DCU", "DCE", "DCL", "DCM", "DCN", "DCO", "DCP", "DCQ",
        "DCR", "DDA", "DDB", "DDC", "DDD", "DAW", "DAX", "DDH", "DDI", "DDJ", "DDK", "DDL"
    };

    private static readonly HashSet<string> AnyVersionElements =
        new(LaterElements.Append("DAA"), StringComparer.Ordinal);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // A subfile starts with its type and then its first element's identifier: "DLDAQ...", "IDDCS...".
    private static readonly Regex SubfileStart =
        new(@"(?:^|\n)(?<type>DL|ID)(?=D[A-Z]{2})", RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex HeightWithUnit =
        new(@"^(?<n>\d{1,3})\s*(?<unit>IN|CM)?\.?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex HeightFeetInches =
        new(@"^(?<ft>\d)\s*['\-\s]\s*(?<in>\d{1,2})\s*(?:""|IN)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex CanadianPostalCode =
        new(@"^[A-Z]\d[A-Z]\d[A-Z]\d$", RegexOptions.CultureInvariant, RegexTimeout);

    /// <summary>Reads a scan. Never throws; bad input gives a failed result with a reason.</summary>
    public static AamvaParseResult Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return AamvaParseResult.Failed(NothingScannedMessage);
        if (input.Length > MaxInputLength)
            return AamvaParseResult.Failed(TooLongMessage);

        try
        {
            return ParseCore(input);
        }
        catch (Exception)
        {
            // The contract is "never throw on bad input": whatever went wrong, the scan is unusable.
            return AamvaParseResult.Failed(NotALicenseMessage);
        }
    }

    private static AamvaParseResult ParseCore(string input)
    {
        var warnings = new List<string>();
        var text = Normalize(input);

        var header = ReadHeader(text);
        if (!header.Found)
            warnings.Add(NoHeaderWarning);

        var known = header.Version switch
        {
            1 => Version1Elements,
            >= 2 => LaterElements,
            _ => AnyVersionElements
        };

        var (subfileType, subfileText) = FindSubfile(text, header);
        var elements = ReadElements(subfileText);
        if (CountKnown(elements, known) < 4)
        {
            var runTogether = SplitRunTogether(CutAtJurisdictionSubfile(subfileText, header), known);
            if (CountKnown(runTogether, known) > CountKnown(elements, known))
            {
                elements = runTogether;
                warnings.Add(SeparatorsDroppedWarning);
            }
        }

        var data = Interpret(elements, header, subfileType, warnings);

        if (data.FamilyName is null && data.FirstName is null && data.LicenseNumber is null && data.DateOfBirth is null)
            return AamvaParseResult.Failed(NotALicenseMessage);

        return new AamvaParseResult { Success = true, Data = data, Warnings = warnings };
    }

    /// <summary>
    /// One separator for everything: CR, CRLF, the record separator and other control characters
    /// become a line feed, and the textual stand-ins some scanners send are turned back.
    /// </summary>
    private static string Normalize(string input)
    {
        var s = input;
        foreach (var token in new[] { "<LF>", "[LF]", "{LF}", "<CR>", "[CR]", "{CR}", "<RS>", "[RS]", "{RS}", "<GS>", "[GS]", "{GS}" })
            s = s.Replace(token, "\n", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\n' || c == '\r' || c == '\u001e' || c == '\u001d' || c == '\u001c')
                sb.Append('\n');
            else if (c == '\t')
                sb.Append(' ');
            else if (char.IsControl(c) || c == '﻿')
                continue;
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    private sealed record Header(
        bool Found,
        string? IssuerId,
        int? Version,
        int? JurisdictionVersion,
        int? SubfileCount,
        IReadOnlyList<string> SubfileTypes,
        int EndIndex);

    private static readonly Header NoHeader = new(false, null, null, null, null, [], 0);

    private static Header ReadHeader(string text)
    {
        var start = text.IndexOf("ANSI ", StringComparison.Ordinal);
        var typeLength = 5;
        if (start < 0)
        {
            start = text.IndexOf("AAMVA", StringComparison.Ordinal);
            if (start < 0)
                return NoHeader;
        }

        var pos = start + typeLength;
        if (!TryDigits(text, pos, 6, out var iin) || !TryDigits(text, pos + 6, 2, out var versionText))
            return NoHeader;

        var version = int.Parse(versionText, CultureInfo.InvariantCulture);
        pos += 8;

        // Version 2 and later put a jurisdiction version before the count; version 1 doesn't.
        // Some issuers deviated, so take whichever layout is followed by a readable directory.
        var withJurisdiction = TryDirectory(text, pos, hasJurisdictionVersion: true);
        var withoutJurisdiction = TryDirectory(text, pos, hasJurisdictionVersion: false);
        var chosen = version >= 2
            ? withJurisdiction ?? withoutJurisdiction
            : withoutJurisdiction ?? withJurisdiction;

        if (chosen is null)
            return new Header(true, iin, version, null, null, [], pos);

        return new Header(true, iin, version, chosen.Value.JurisdictionVersion, chosen.Value.Count, chosen.Value.Types, chosen.Value.End);
    }

    private static (int? JurisdictionVersion, int Count, IReadOnlyList<string> Types, int End)? TryDirectory(
        string text, int pos, bool hasJurisdictionVersion)
    {
        int? jurisdictionVersion = null;
        if (hasJurisdictionVersion)
        {
            if (!TryDigits(text, pos, 2, out var jv))
                return null;
            jurisdictionVersion = int.Parse(jv, CultureInfo.InvariantCulture);
            pos += 2;
        }

        if (!TryDigits(text, pos, 2, out var countText))
            return null;
        var count = int.Parse(countText, CultureInfo.InvariantCulture);
        pos += 2;
        if (count is < 1 or > 20)
            return null;

        var types = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            if (pos + 10 > text.Length)
                return null;
            var type = text.Substring(pos, 2);
            if (!IsSubfileType(type) || !TryDigits(text, pos + 2, 8, out _))
                return null;
            types.Add(type);
            pos += 10;
        }

        return (jurisdictionVersion, count, types, pos);
    }

    private static bool IsSubfileType(string type) =>
        type is "DL" or "ID" or "EN" || (type.Length == 2 && type[0] == 'Z' && type[1] is >= 'A' and <= 'Z');

    private static bool TryDigits(string text, int pos, int length, out string digits)
    {
        digits = string.Empty;
        if (pos < 0 || pos + length > text.Length)
            return false;
        for (var i = pos; i < pos + length; i++)
        {
            if (text[i] is < '0' or > '9')
                return false;
        }
        digits = text.Substring(pos, length);
        return true;
    }

    /// <summary>The DL (or ID) subfile's text, without its type, up to the next subfile.</summary>
    private static (string? Type, string Text) FindSubfile(string text, Header header)
    {
        var searchFrom = header.Found ? header.EndIndex : 0;
        var tail = text[searchFrom..];

        // The header ends where the directory does, and the subfile often follows on the same line.
        if (header.Found && (tail.StartsWith("DL", StringComparison.Ordinal) || tail.StartsWith("ID", StringComparison.Ordinal))
            && tail.Length > 5 && tail[2] == 'D' && char.IsAsciiLetterUpper(tail[3]) && char.IsAsciiLetterUpper(tail[4]))
        {
            return (tail[..2], CutAtNextSubfile(tail[2..]));
        }

        var match = SubfileStart.Match(tail);
        if (match.Success)
        {
            var type = match.Groups["type"].Value;
            var bodyStart = match.Groups["type"].Index + 2;
            return (type, CutAtNextSubfile(tail[bodyStart..]));
        }

        // No subfile designator: the elements are read from wherever they are.
        return (header.SubfileTypes.FirstOrDefault(t => t is "DL" or "ID"), CutAtNextSubfile(tail));
    }

    /// <summary>Stops at a jurisdiction subfile ("ZTZTA…") so its elements are not read as the card's.</summary>
    private static string CutAtNextSubfile(string body)
    {
        var lines = body.Split('\n');
        var kept = new List<string>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (i > 0 && line.Length >= 5 && line[0] == 'Z' && char.IsAsciiLetterUpper(line[1]) && line[2] == 'Z'
                && char.IsAsciiLetterUpper(line[3]) && char.IsAsciiLetterUpper(line[4]))
                break;
            kept.Add(line);
        }
        return string.Join('\n', kept);
    }

    /// <summary>
    /// Without line breaks a jurisdiction subfile runs on from the DL subfile; it starts with its
    /// type and its first element ("ZTZTA…"), so cut there for each Z type the directory lists.
    /// </summary>
    private static string CutAtJurisdictionSubfile(string body, Header header)
    {
        var flat = body.Replace("\n", string.Empty, StringComparison.Ordinal);
        foreach (var type in header.SubfileTypes.Where(t => t[0] == 'Z'))
        {
            var at = flat.IndexOf(type + type, StringComparison.Ordinal);
            if (at > 0)
                flat = flat[..at];
        }
        return flat;
    }

    /// <summary>Elements one per line; the first value given for an identifier wins.</summary>
    private static Dictionary<string, string> ReadElements(string body)
    {
        var elements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.TrimStart();
            if (line.Length < 3 || !IsElementId(line.AsSpan(0, 3)))
                continue;
            elements.TryAdd(line[..3], line[3..]);
        }
        return elements;
    }

    private static bool IsElementId(ReadOnlySpan<char> id) =>
        id.Length == 3 && (id[0] is 'D' or 'Z') && char.IsAsciiLetterUpper(id[1]) && char.IsAsciiLetterUpper(id[2]);

    private static int CountKnown(Dictionary<string, string> elements, HashSet<string> known) =>
        elements.Keys.Count(known.Contains);

    /// <summary>
    /// Splits text whose separators were dropped ("DAQ123DCSSMITHDACJOHN…") at the identifiers the
    /// card's version uses, each taken once, left to right. Best effort: a value that happens to
    /// contain an identifier is split there, which is why the result carries a warning.
    /// </summary>
    private static Dictionary<string, string> SplitRunTogether(string body, HashSet<string> known)
    {
        var flat = body.Replace("\n", string.Empty, StringComparison.Ordinal);
        var cuts = new List<(int Index, string Id)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        while (i + 3 <= flat.Length)
        {
            var id = flat.Substring(i, 3);
            if (known.Contains(id) && seen.Add(id))
            {
                cuts.Add((i, id));
                i += 3;
            }
            else
            {
                i++;
            }
        }

        var elements = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var c = 0; c < cuts.Count; c++)
        {
            var valueStart = cuts[c].Index + 3;
            var valueEnd = c + 1 < cuts.Count ? cuts[c + 1].Index : flat.Length;
            elements[cuts[c].Id] = flat[valueStart..valueEnd];
        }
        return elements;
    }

    private static AamvaLicenseData Interpret(
        Dictionary<string, string> e, Header header, string? subfileType, List<string> warnings)
    {
        string? Get(string id) => e.TryGetValue(id, out var v) ? Clean(v) : null;

        // Names: separate elements (version 4 on), given names together (versions 2 and 3), or one
        // full-name field (version 1).
        string? family = Get("DCS") ?? Get("DAB");
        string? first = Get("DAC");
        string? middle = Get("DAD");
        string? suffix = Get("DCU") ?? Get("DAE");

        if (first is null && Get("DCT") is { } given)
        {
            var parts = SplitGivenNames(given);
            first = parts.First;
            middle ??= parts.Middle;
        }

        if (family is null && first is null && Get("DAA") is { } full)
        {
            // "LAST,FIRST,MIDDLE,SUFFIX"; some issuers used "$" between the parts.
            var parts = full.Split([',', '$'], StringSplitOptions.TrimEntries);
            if (parts.Length >= 2)
            {
                family = NullIfEmpty(parts[0]);
                first = NullIfEmpty(parts[1]);
                var rest = parts.Skip(2).Where(p => p.Length > 0).ToList();
                // A last part such as JR is the suffix; a lone letter (I, V) is more likely an initial.
                if (rest.Count > 0 && LooksLikeSuffix(rest[^1]) && (rest.Count >= 2 || rest[^1].Length > 1))
                {
                    suffix ??= rest[^1];
                    rest.RemoveAt(rest.Count - 1);
                }
                middle ??= NullIfEmpty(string.Join(' ', rest));
            }
            else
            {
                warnings.Add(UnsplitFullNameWarning);
            }
        }

        var familyTruncation = Truncation(Get("DDE"));
        var firstTruncation = Truncation(Get("DDF"));
        var middleTruncation = Truncation(Get("DDG"));
        if (familyTruncation == AamvaTruncation.Truncated && family is not null)
            warnings.Add("The card says the last name was shortened to fit. Check it against the card.");
        if (firstTruncation == AamvaTruncation.Truncated && first is not null)
            warnings.Add("The card says the first name was shortened to fit. Check it against the card.");
        if (middleTruncation == AamvaTruncation.Truncated && middle is not null)
            warnings.Add("The card says the middle name was shortened to fit. Check it against the card.");

        // Address: version 1 cards may carry a residence address beside the mailing one.
        var residence = header.Version == 1 && Get("DAL") is not null;
        var street1 = residence ? Get("DAL") : Get("DAG");
        var street2 = residence ? Get("DAM") : Get("DAH");
        var city = residence ? Get("DAN") : Get("DAI");
        var jurisdiction = Code(residence ? Get("DAO") : Get("DAJ"));
        var postal = PostalCode(residence ? Get("DAP") : Get("DAK"));
        var country = Code(Get("DCG"));

        var yearFirst = header.Version == 1
            || string.Equals(country, "CAN", StringComparison.Ordinal)
            || (jurisdiction is not null && CanadianJurisdictions.Contains(jurisdiction));

        var dob = ReadDate(Get("DBB"), yearFirst);
        if (dob is null && Get("DBB") is not null)
            warnings.Add("The date of birth on the card could not be read.");
        var expires = ReadDate(Get("DBA"), yearFirst);
        var issued = ReadDate(Get("DBD"), yearFirst);

        var height = ReadHeight(Get("DAU"));
        if (height is null && Get("DAV") is { } cm && int.TryParse(Digits(cm), NumberStyles.None, CultureInfo.InvariantCulture, out var centimetres))
            height = Plausible(CentimetresToInches(centimetres));

        return new AamvaLicenseData
        {
            HeaderFound = header.Found,
            IssuerId = header.IssuerId,
            AamvaVersion = header.Version,
            JurisdictionVersion = header.JurisdictionVersion,
            SubfileCount = header.SubfileCount,
            SubfileTypes = header.SubfileTypes,
            DocumentType = subfileType,
            FamilyName = family,
            FirstName = first,
            MiddleName = middle,
            Suffix = suffix,
            FamilyNameTruncation = familyTruncation,
            FirstNameTruncation = firstTruncation,
            MiddleNameTruncation = middleTruncation,
            DateOfBirth = dob,
            IssueDate = issued,
            ExpirationDate = expires,
            SexCode = Code(RawCode(e, "DBC")),
            EyeColorCode = Code(RawCode(e, "DAY")),
            HairColorCode = Code(RawCode(e, "DAZ")),
            RaceCode = Code(RawCode(e, "DCL")),
            HeightInches = height,
            WeightPounds = ReadWeight(Get("DAW"), Get("DAX")),
            Street1 = street1,
            Street2 = street2,
            City = city,
            JurisdictionCode = jurisdiction,
            PostalCode = postal,
            CountryCode = country,
            LicenseNumber = Get("DAQ"),
            DocumentDiscriminator = Get("DCF"),
            DatesYearFirst = yearFirst
        };
    }

    /// <summary>A code element keeps "UNK": it is a real D-20 value the mapping reports as unknown.</summary>
    private static string? RawCode(Dictionary<string, string> e, string id) =>
        e.TryGetValue(id, out var v) && CollapseSpaces(v) is { Length: > 0 } code ? code : null;

    private static string? Clean(string value)
    {
        var v = CollapseSpaces(value).Trim(',', ' ');
        return v.Length == 0 || Placeholders.Contains(v) ? null : v;
    }

    private static string CollapseSpaces(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastSpace = false;
        foreach (var c in value.Trim())
        {
            var space = char.IsWhiteSpace(c);
            if (space && lastSpace)
                continue;
            sb.Append(space ? ' ' : c);
            lastSpace = space;
        }
        return sb.ToString();
    }

    private static string? NullIfEmpty(string? value)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) || Placeholders.Contains(v) ? null : v;
    }

    private static string? Code(string? value) => NullIfEmptyCode(value?.Trim().ToUpperInvariant());

    private static string? NullIfEmptyCode(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static (string? First, string? Middle) SplitGivenNames(string given)
    {
        var parts = given.Contains(',')
            ? given.Split(',', 2, StringSplitOptions.TrimEntries)
            : given.Split(' ', 2, StringSplitOptions.TrimEntries);
        return (NullIfEmpty(parts[0]), parts.Length > 1 ? NullIfEmpty(parts[1].Replace(",", " ", StringComparison.Ordinal)) : null);
    }

    private static readonly HashSet<string> SuffixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "JR", "JR.", "SR", "SR.", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX",
        "1ST", "2ND", "3RD", "4TH", "5TH", "6TH", "7TH", "8TH", "9TH"
    };

    private static bool LooksLikeSuffix(string value) => SuffixWords.Contains(value.Trim());

    private static AamvaTruncation Truncation(string? value) => value?.ToUpperInvariant() switch
    {
        "T" => AamvaTruncation.Truncated,
        "N" => AamvaTruncation.NotTruncated,
        "U" => AamvaTruncation.Unknown,
        _ => AamvaTruncation.NotStated
    };

    /// <summary>
    /// MMDDCCYY (US) or CCYYMMDD (Canada, version 1), tried in the expected order first. A valid
    /// month is 01 to 12 and a plausible century 18 to 21, so a value can't be valid both ways.
    /// </summary>
    internal static DateOnly? ReadDate(string? value, bool yearFirst)
    {
        if (value is null)
            return null;
        var digits = Digits(value);
        if (digits.Length != 8)
            return null;

        DateOnly? MonthFirst() => TryDate(digits[4..8], digits[0..2], digits[2..4]);
        DateOnly? YearFirst() => TryDate(digits[0..4], digits[4..6], digits[6..8]);

        return yearFirst ? YearFirst() ?? MonthFirst() : MonthFirst() ?? YearFirst();
    }

    private static DateOnly? TryDate(string year, string month, string day)
    {
        var y = int.Parse(year, CultureInfo.InvariantCulture);
        var m = int.Parse(month, CultureInfo.InvariantCulture);
        var d = int.Parse(day, CultureInfo.InvariantCulture);
        if (y is < 1850 or > 2199 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
            return null;
        return new DateOnly(y, m, d);
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());

    /// <summary>
    /// "070 in", "178 cm", "070" (inches), "5-09" or "509" (feet and inches on version 1 cards).
    /// A value that is not a plausible adult or child height is left out.
    /// </summary>
    internal static int? ReadHeight(string? value)
    {
        if (value is null)
            return null;
        var v = value.Trim();

        var feet = HeightFeetInches.Match(v);
        if (feet.Success && v.Length > 2 && !char.IsAsciiDigit(v[1]))
        {
            var ft = int.Parse(feet.Groups["ft"].Value, CultureInfo.InvariantCulture);
            var inches = int.Parse(feet.Groups["in"].Value, CultureInfo.InvariantCulture);
            return inches < 12 ? Plausible(ft * 12 + inches) : null;
        }

        var m = HeightWithUnit.Match(v);
        if (!m.Success)
            return null;
        var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        var unit = m.Groups["unit"].Value.ToUpperInvariant();

        if (unit == "CM")
            return Plausible(CentimetresToInches(n));
        if (unit == "IN" || n <= 108)
            return Plausible(n);

        // Three digits with no unit and too tall to be inches: feet then inches, as "509" for 5'09".
        var digits = m.Groups["n"].Value;
        if (digits.Length == 3)
        {
            var ft = digits[0] - '0';
            var inches = int.Parse(digits[1..], CultureInfo.InvariantCulture);
            if (inches < 12)
                return Plausible(ft * 12 + inches);
        }
        return null;
    }

    private static int CentimetresToInches(int centimetres) =>
        (int)Math.Round(centimetres / 2.54, MidpointRounding.AwayFromZero);

    private static int? Plausible(int inches) => inches is >= 12 and <= 108 ? inches : null;

    private static int? ReadWeight(string? pounds, string? kilograms)
    {
        if (pounds is not null && int.TryParse(Digits(pounds), NumberStyles.None, CultureInfo.InvariantCulture, out var lb) && lb is >= 5 and <= 999)
            return lb;
        if (kilograms is not null && int.TryParse(Digits(kilograms), NumberStyles.None, CultureInfo.InvariantCulture, out var kg) && kg is >= 2 and <= 450)
            return (int)Math.Round(kg * 2.20462, MidpointRounding.AwayFromZero);
        return null;
    }

    /// <summary>"787011234  " gives 78701-1234, "787010000" gives 78701, "K1A0B1" gives K1A 0B1.</summary>
    internal static string? PostalCode(string? value)
    {
        if (value is null)
            return null;
        var compact = new string(value.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
        if (compact.Length == 0)
            return null;

        if (compact.All(char.IsAsciiDigit))
        {
            if (compact.Length >= 9)
            {
                var plus4 = compact[5..9];
                return plus4 == "0000" ? compact[..5] : $"{compact[..5]}-{plus4}";
            }
            return compact.Length >= 5 ? compact[..5] : null;
        }

        if (CanadianPostalCode.IsMatch(compact))
            return $"{compact[..3]} {compact[3..]}";

        return value.Trim();
    }
}
