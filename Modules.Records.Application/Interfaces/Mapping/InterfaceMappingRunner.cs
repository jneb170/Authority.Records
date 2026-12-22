using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

/// <summary>Whether a field of ours came out with a value, empty, or answered on purpose (D9: a blank is never a guess).</summary>
public enum InterfaceValueState
{
    Empty = 0,
    Given,

    /// <summary>A crosswalk answered "unknown" on purpose.</summary>
    Unknown,

    /// <summary>A crosswalk answered "not recorded" on purpose.</summary>
    NotRecorded,
}

/// <summary>One field of ours as a mapping made it: its value in our form (an instant as UTC ISO 8601, a code as ours), or none.</summary>
public sealed record InterfaceMappedValue(string? Value, InterfaceValueState State)
{
    /// <summary>
    /// For a code a crosswalk made: their value as the crosswalk matched it (<see cref="InterfaceCrosswalkEntry.MatchKeyOf"/>),
    /// so what is stored can follow the crosswalk's answer when it changes (a call's type, D11).
    /// </summary>
    public string? TheirKey { get; init; }

    public static readonly InterfaceMappedValue Empty = new(null, InterfaceValueState.Empty);

    /// <summary>The field is answered: a value, or "unknown" or "not recorded" on purpose.</summary>
    public bool Answered => State != InterfaceValueState.Empty;
}

/// <summary>Why an item cannot become the message type as it is (D9's held causes a mapping can find).</summary>
public enum InterfaceMappingProblemKind
{
    UnmatchedCode,
    RequiredFieldMissing,
    ValueNotRead,
}

/// <summary>A problem with one field of ours, in plain words that quote nothing of the source's value.</summary>
public sealed record InterfaceMappingProblem(InterfaceMappingProblemKind Kind, string Field, string Reason);

/// <summary>A value of theirs a crosswalk has no answer for: it goes on the connection's unmatched list.</summary>
public sealed record InterfaceUnmatchedValue(string ListKey, string TheirValue);

/// <summary>One item as a mapping made it. Its values are content: never logged.</summary>
public sealed class InterfaceMappedItem
{
    public required IReadOnlyDictionary<string, InterfaceMappedValue> Values { get; init; }
    public required IReadOnlyList<InterfaceMappingProblem> Problems { get; init; }
    public required IReadOnlyList<InterfaceUnmatchedValue> Unmatched { get; init; }

    /// <summary>A crosswalk answer said to skip what carried this item; a skipped item has no problems and no unmatched values.</summary>
    public required bool Skipped { get; init; }

    /// <summary>Which of our fields, never what they hold.</summary>
    public override string ToString() => $"Mapped item of {Values.Count(v => v.Value.Answered)} answered fields";
}

/// <summary>What a crosswalk says about one of their values.</summary>
public sealed record InterfaceCrosswalkAnswer(InterfaceCrosswalkDisposition Disposition, string? OurValue);

/// <summary>A connection's crosswalk answers, by code list and their value's match key, loaded once for a run.</summary>
public sealed class InterfaceCrosswalkBook
{
    private readonly Dictionary<(string List, string Match), InterfaceCrosswalkAnswer> _answers = [];

    public static readonly InterfaceCrosswalkBook None = new([]);

    public InterfaceCrosswalkBook(IEnumerable<InterfaceCrosswalkEntry> entries)
    {
        foreach (var entry in entries)
            _answers[(entry.ListKey, entry.MatchKey)] = new(entry.Disposition, entry.OurValue);
    }

    /// <summary>The answer for <paramref name="theirValue"/> in <paramref name="listKey"/>, or null when it has no row.</summary>
    public InterfaceCrosswalkAnswer? Find(string listKey, string theirValue) =>
        InterfaceCrosswalkEntry.MatchKeyOf(theirValue) is { } match && _answers.TryGetValue((listKey, match), out var answer) ? answer : null;
}

/// <summary>
/// What becomes of a message, from its items as mapped (D9): held for the first cause found (an unmatched code, then a
/// required field, then a value not read), skipped when every item was skipped, or mapped. <see cref="Reason"/> and
/// <see cref="Summary"/> name our fields and counts, never a value.
/// </summary>
public sealed record InterfaceMappingVerdict(InterfaceHeldCause? HeldCause, bool Skipped, string Reason, string Summary)
{
    public bool Mapped => HeldCause is null && !Skipped;
}

/// <summary>
/// Runs a mapping version on items a connector read (roadmap 1G.0 PR 4, D9, D37; "Mapping and crosswalks"): each line's
/// change from the fixed list makes one of our fields, each code goes through the connection's crosswalk, and the result is
/// checked against the field (its kind, length, range, list) and the type's required fields. Pure: no database, no clock, no
/// log. The inbound worker and the sample preview both call it, so the preview shows what the worker would do.
/// </summary>
/// <remarks>
/// A time without an offset is read in the change's time zone or the agency's; an hour that occurs twice when daylight
/// saving ends is read as the first, and a time in the hour skipped when it starts as the clock read once it moved on. A
/// value that has an offset (or <c>Z</c>) keeps it: the source said which.
/// </remarks>
public static class InterfaceMappingRunner
{
    /// <summary>The earliest and latest year an instant may be in: anything else is a misread.</summary>
    public const int EarliestYear = 1900, LatestYear = 2200;

    private static readonly string[] IsoLocal =
    [
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    private static readonly string[] IsoWithOffset = [.. IsoLocal.Select(f => f + "zzz")];
    private static readonly string[] IsoInUtc = [.. IsoLocal.Select(f => f + "'Z'")];

    private static readonly string[] MonthDayYear24 = ["M/d/yyyy H:mm", "M/d/yyyy H:mm:ss"];
    private static readonly string[] MonthDayYear12 = ["M/d/yyyy h:mm tt", "M/d/yyyy h:mm:ss tt"];
    private static readonly string[] Compact = ["yyyyMMddHHmmss", "yyyyMMddHHmm"];

    private static readonly Regex FeetAndInches = new(
        @"^(?<feet>[0-9]{1,2})\s*(?:'|ft\.?|feet|foot|-)\s*(?:(?<inches>[0-9]{1,2})\s*(?:""|''|in\.?|inches|inch)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// What is wrong with <paramref name="lines"/> for <paramref name="type"/>, in plain words: each line's own problems, a
    /// field that is not the type's, a change that cannot make its field's kind, a constant that is not one of ours, a time
    /// zone this server does not know, and, when <paramref name="toGoLive"/>, a required field no line makes.
    /// </summary>
    public static IReadOnlyList<string> Problems(InterfaceMessageType type, IReadOnlyList<InterfaceMappingLine> lines, bool toGoLive)
    {
        var problems = InterfaceMapping.Problems(lines).ToList();
        if (problems.Count > 0)
            return problems;
        foreach (var line in lines)
        {
            if (type.Field(line.To) is not { } field)
            {
                problems.Add($"{line.To} is not a field of {type.Name}");
                continue;
            }
            if (KindProblem(field, line.Change) is { } kind)
                problems.Add($"{field.Name}: {kind}");
            if (line.Change is InterfaceConstantChange constant && ConstantProblem(field, constant.Value) is { } bad)
                problems.Add($"{field.Name}: {bad}");
            if (line.Change is InterfaceDateTimeChange { TimeZoneId: { } zone } && !AgencyTimeZone.TryFind(zone, out _))
                problems.Add($"{field.Name}: this server does not know the time zone chosen");
        }
        if (toGoLive)
        {
            var made = lines.Select(l => l.To).ToHashSet(StringComparer.Ordinal);
            foreach (var field in type.Fields.Where(f => f.Required && !made.Contains(f.Key)))
                problems.Add($"{field.Name} is required, and no line makes it");
            foreach (var field in type.Fields.Where(f => f.RequiredWith is { } with && made.Contains(with) && !made.Contains(f.Key)))
                problems.Add($"{field.Name} is required with {type.Field(field.RequiredWith)!.Name}, and no line makes it");
            if (lines.Count == 0)
                problems.Add("it has no lines");
        }
        return problems;
    }

    /// <summary>Why <paramref name="change"/> cannot make a field of <paramref name="field"/>'s kind, or null when it can.</summary>
    public static string? KindProblem(InterfaceMessageField field, InterfaceMappingChange change) => (field.Kind, change) switch
    {
        (InterfaceFieldKind.Instant, InterfaceDateTimeChange) => null,
        (InterfaceFieldKind.Instant, _) => "a date and time is made by the date and time change",
        (InterfaceFieldKind.Code, not InterfaceCrosswalkChange) when field.CrosswalkOnly =>
            "this code is made by a crosswalk only, so a person answers each value",
        (_, InterfaceDateTimeChange) => "the date and time change makes a date and time field only",
        (InterfaceFieldKind.Code, InterfaceCrosswalkChange or InterfaceCopyChange or InterfaceCaseAndSpacingChange or InterfaceConstantChange) => null,
        (InterfaceFieldKind.Code, _) => "a code is made by a crosswalk, or copied when the source sends our codes",
        (_, InterfaceCrosswalkChange) => "a crosswalk makes a code field only",
        (InterfaceFieldKind.WholeNumber, InterfaceUnitsChange or InterfaceCopyChange or InterfaceCaseAndSpacingChange
            or InterfaceSplitChange or InterfaceConstantChange) => null,
        (InterfaceFieldKind.WholeNumber, _) => "a number is copied, split, cleaned or changed from other units",
        (_, InterfaceUnitsChange) => "a unit change makes a number field only",
        _ => null,
    };

    private static string? ConstantProblem(InterfaceMessageField field, string value) => field.Kind switch
    {
        InterfaceFieldKind.Code when field.CodeList?.Ours(value) is null => "the constant is not one of our codes",
        InterfaceFieldKind.WholeNumber when !int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                                            || n < (field.Minimum ?? int.MinValue) || n > (field.Maximum ?? int.MaxValue)
            => "the constant is not a whole number in the field's range",
        InterfaceFieldKind.Text when value.Trim().Length > field.MaxLength => $"the constant is longer than {field.MaxLength} characters",
        _ => null,
    };

    /// <summary>Makes <paramref name="item"/> into <paramref name="type"/>'s fields by <paramref name="lines"/>.</summary>
    public static InterfaceMappedItem Run(
        InterfaceMessageType type, IReadOnlyList<InterfaceMappingLine> lines, InterfaceReadItem item, InterfaceCrosswalkBook crosswalks,
        TimeZoneInfo agencyZone)
    {
        var values = type.Fields.ToDictionary(f => f.Key, _ => InterfaceMappedValue.Empty, StringComparer.Ordinal);
        var problems = new List<InterfaceMappingProblem>();
        var unmatched = new List<InterfaceUnmatchedValue>();
        var skipped = false;

        foreach (var line in lines)
        {
            if (type.Field(line.To) is not { } field || KindProblem(field, line.Change) is not null)
                continue; // A line the type no longer has: the version was checked when it went live.
            var made = Make(field, line.Change, item.Fields, crosswalks, agencyZone);
            switch (made)
            {
                case Made.Value value:
                    values[field.Key] = value.Mapped;
                    break;
                case Made.NotRead notRead:
                    problems.Add(new(InterfaceMappingProblemKind.ValueNotRead, field.Key, $"{field.Name}: {notRead.Reason}."));
                    break;
                case Made.NoAnswer noAnswer:
                    unmatched.Add(new(field.CodeList!.Key, noAnswer.TheirValue));
                    problems.Add(new(InterfaceMappingProblemKind.UnmatchedCode, field.Key,
                        $"{field.Name}: a code has no answer in the crosswalk yet."));
                    break;
                case Made.Skip:
                    skipped = true;
                    break;
            }
        }

        // A skipped item is not kept, so nothing about it holds the message or asks for an answer in a crosswalk.
        if (skipped)
            return new InterfaceMappedItem { Values = values, Problems = [], Unmatched = [], Skipped = true };

        foreach (var field in type.Fields.Where(f => !values[f.Key].Answered
                                                     && (f.Required || (f.RequiredWith is { } with && values[with].Answered))))
            if (problems.All(p => p.Field != field.Key))
                problems.Add(new(InterfaceMappingProblemKind.RequiredFieldMissing, field.Key, $"{field.Name} is required and came out empty."));

        return new InterfaceMappedItem { Values = values, Problems = problems, Unmatched = unmatched, Skipped = false };
    }

    /// <summary>What becomes of a message of <paramref name="type"/> whose items came out as <paramref name="items"/> (D9).</summary>
    public static InterfaceMappingVerdict Decide(InterfaceMessageType type, IReadOnlyList<InterfaceMappedItem> items)
    {
        if (items.Count == 0)
            return new(InterfaceHeldCause.Unreadable, false, "It held no item to map.", "No item read.");

        var itemsText = items.Count == 1 ? "1 item" : $"{items.Count} items";
        var problems = items.SelectMany(i => i.Problems).ToList();
        foreach (var kind in new[] { InterfaceMappingProblemKind.UnmatchedCode, InterfaceMappingProblemKind.RequiredFieldMissing, InterfaceMappingProblemKind.ValueNotRead })
        {
            var these = problems.Where(p => p.Kind == kind).ToList();
            if (these.Count == 0)
                continue;
            var fields = FieldNames(type, these.Select(p => p.Field));
            var (cause, reason) = kind switch
            {
                InterfaceMappingProblemKind.UnmatchedCode => (InterfaceHeldCause.UnmatchedCode,
                    $"{Count(these.Count, "code")} in {fields} {(these.Count == 1 ? "has" : "have")} no answer in the crosswalk yet; "
                    + "the values are on the connection's unmatched list."),
                InterfaceMappingProblemKind.RequiredFieldMissing => (InterfaceHeldCause.RequiredFieldMissing,
                    $"{fields} {(these.Select(p => p.Field).Distinct().Count() == 1 ? "is" : "are")} required and came out empty in "
                    + $"{Count(items.Count(i => i.Problems.Any(p => p.Kind == kind)), "item")}."),
                _ => (InterfaceHeldCause.ValueNotRead, string.Join(" ", these.Select(p => p.Reason).Distinct().Take(3))),
            };
            return new(cause, false, reason, $"{itemsText} read; held for {fields}.");
        }

        var answered = FieldNames(type, items.Where(i => !i.Skipped).SelectMany(i => i.Values.Where(v => v.Value.Answered).Select(v => v.Key)));
        if (items.All(i => i.Skipped))
            return new(null, true, "A crosswalk answer said to skip it.", $"{itemsText} read and skipped.");
        var kept = items.Count(i => !i.Skipped);
        return new(null, false, string.Empty,
            $"{(kept == items.Count ? itemsText : $"{kept} of {itemsText}")} mapped: {(answered.Length == 0 ? "no field" : answered)}.");
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static string FieldNames(InterfaceMessageType type, IEnumerable<string> keys)
    {
        var set = keys.ToHashSet(StringComparer.Ordinal);
        return string.Join(", ", type.Fields.Where(f => set.Contains(f.Key)).Select(f => f.Name));
    }

    private abstract record Made
    {
        public sealed record Value(InterfaceMappedValue Mapped) : Made;
        public sealed record NotRead(string Reason) : Made;
        public sealed record NoAnswer(string TheirValue) : Made;
        public sealed record Skip : Made;
    }

    private static Made Make(
        InterfaceMessageField field, InterfaceMappingChange change, IReadOnlyDictionary<string, string?> item,
        InterfaceCrosswalkBook crosswalks, TimeZoneInfo agencyZone)
    {
        string Their(string name) => item.TryGetValue(name, out var v) ? v?.Trim() ?? string.Empty : string.Empty;

        if (change is InterfaceCrosswalkChange crosswalk)
            return Crosswalk(field, Their(crosswalk.From), crosswalks);
        if (change is InterfaceDateTimeChange dateTime)
        {
            var text = Their(dateTime.From);
            if (text.Length == 0)
                return new Made.Value(InterfaceMappedValue.Empty);
            var zone = dateTime.TimeZoneId is { } id && AgencyTimeZone.TryFind(id, out var chosen) ? chosen : agencyZone;
            return ReadInstant(text, dateTime.Pattern, zone) is { } instant
                ? new Made.Value(new(instant.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), InterfaceValueState.Given))
                : new Made.NotRead("not a date and time in the pattern chosen, or out of range");
        }
        if (change is InterfaceUnitsChange units)
        {
            var text = Their(units.From);
            if (text.Length == 0)
                return new Made.Value(InterfaceMappedValue.Empty);
            return Convert(text, units.Conversion) is { } number
                ? Checked(field, number.ToString(CultureInfo.InvariantCulture))
                : new Made.NotRead("not a measure in the units chosen");
        }

        var value = change switch
        {
            InterfaceCopyChange copy => Their(copy.From),
            InterfaceCombineChange combine => string.Join(combine.Separator, combine.From.Select(Their).Where(v => v.Length > 0)),
            InterfaceSplitChange split => Split(Their(split.From), split),
            InterfaceCaseAndSpacingChange tidy => Tidy(Their(tidy.From), tidy),
            InterfaceConstantChange constant => constant.From is { } from && Their(from) is { Length: > 0 } theirs ? theirs : constant.Value.Trim(),
            _ => string.Empty,
        };
        return value.Length == 0 ? new Made.Value(InterfaceMappedValue.Empty) : Checked(field, value);
    }

    private static Made Crosswalk(InterfaceMessageField field, string theirValue, InterfaceCrosswalkBook crosswalks)
    {
        if (theirValue.Length == 0)
            return new Made.Value(InterfaceMappedValue.Empty);
        if (InterfaceCrosswalkEntry.MatchKeyOf(theirValue) is not { } theirKey)
            return new Made.NotRead($"a code is at most {InterfaceCrosswalkEntry.TheirValueMaxLength} characters, with no control character");
        var list = field.CodeList!;
        return crosswalks.Find(list.Key, theirValue) switch
        {
            null or { Disposition: InterfaceCrosswalkDisposition.NoneYet } => new Made.NoAnswer(theirValue),
            { Disposition: InterfaceCrosswalkDisposition.MapTo, OurValue: var ours } => list.Ours(ours) is { } code
                ? new Made.Value(new(code, InterfaceValueState.Given) { TheirKey = theirKey })
                : new Made.NotRead("the crosswalk's answer is not one of our codes"),
            { Disposition: InterfaceCrosswalkDisposition.Unknown } => new Made.Value(new(null, InterfaceValueState.Unknown) { TheirKey = theirKey }),
            { Disposition: InterfaceCrosswalkDisposition.NotRecorded } => new Made.Value(new(null, InterfaceValueState.NotRecorded) { TheirKey = theirKey }),
            _ => new Made.Skip(), // Skip this message; for an import project, reject the row.
        };
    }

    /// <summary>A value checked against its field: a code must be one of ours, a number in range, text within its length.</summary>
    private static Made Checked(InterfaceMessageField field, string value) => field.Kind switch
    {
        InterfaceFieldKind.Code => field.CodeList?.Ours(value) is { } code
            ? new Made.Value(new(code, InterfaceValueState.Given))
            : new Made.NotRead("not one of our codes (use a crosswalk to translate the source's)"),
        InterfaceFieldKind.WholeNumber => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n < (field.Minimum ?? int.MinValue) || n > (field.Maximum ?? int.MaxValue)
                ? new Made.NotRead($"a number outside {field.Minimum} to {field.Maximum}")
                : new Made.Value(new(n.ToString(CultureInfo.InvariantCulture), InterfaceValueState.Given))
            : new Made.NotRead("not a whole number"),
        _ => value.Length > field.MaxLength
            ? new Made.NotRead($"longer than {field.MaxLength} characters")
            : new Made.Value(new(value, InterfaceValueState.Given)),
    };

    /// <summary>The part or the characters a split takes, trimmed; empty when the value has no such part.</summary>
    public static string Split(string value, InterfaceSplitChange split)
    {
        if (value.Length == 0)
            return value;
        if (split.Separator is { Length: > 0 } separator && split.Part is { } part)
        {
            var parts = value.Split(separator, StringSplitOptions.None);
            return part <= parts.Length ? parts[part - 1].Trim() : string.Empty;
        }
        var start = (split.Start ?? 1) - 1;
        if (start >= value.Length)
            return string.Empty;
        return value.Substring(start, Math.Min(split.Length ?? 0, value.Length - start)).Trim();
    }

    /// <summary>Case and spacing: punctuation and symbols out first, then spaces collapsed, then the case.</summary>
    public static string Tidy(string value, InterfaceCaseAndSpacingChange tidy)
    {
        if (tidy.RemovePunctuation)
            value = new string(value.Where(c => !char.IsPunctuation(c) && !char.IsSymbol(c)).ToArray());
        if (tidy.CollapseSpaces)
            value = Spaces.Replace(value, " ");
        value = value.Trim();
        return tidy.Case switch
        {
            InterfaceLetterCase.Upper => value.ToUpperInvariant(),
            InterfaceLetterCase.Lower => value.ToLowerInvariant(),
            InterfaceLetterCase.Title => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.ToLowerInvariant()),
            _ => value,
        };
    }

    /// <summary>A measure in our unit, rounded to a whole number half away from zero; null when it cannot be read or is negative.</summary>
    public static int? Convert(string text, InterfaceUnitConversion conversion)
    {
        text = text.Trim();
        switch (conversion)
        {
            case InterfaceUnitConversion.FeetAndInchesToInches:
                if (text.Length == 3 && text.All(char.IsAsciiDigit))
                {
                    // 510: five feet ten. Two digits alone could be feet and inches or inches, so they are not read.
                    var inches = (text[1] - '0') * 10 + (text[2] - '0');
                    return inches < 12 ? (text[0] - '0') * 12 + inches : null;
                }
                if (text.Length == 1 && char.IsAsciiDigit(text[0]))
                    return (text[0] - '0') * 12;
                var match = FeetAndInches.Match(text);
                if (!match.Success)
                    return null;
                var feet = int.Parse(match.Groups["feet"].Value, CultureInfo.InvariantCulture);
                var more = match.Groups["inches"].Success ? int.Parse(match.Groups["inches"].Value, CultureInfo.InvariantCulture) : 0;
                return more < 12 ? feet * 12 + more : null;
            case InterfaceUnitConversion.CentimetersToInches:
                return Number(text, "cm") is { } cm ? Rounded(cm / 2.54m) : null;
            case InterfaceUnitConversion.KilogramsToPounds:
                return Number(text, "kg") is { } kg ? Rounded(kg * 2.20462262185m) : null;
            default:
                return null;
        }
    }

    private static decimal? Number(string text, string unit)
    {
        if (text.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
            text = text[..^unit.Length].TrimEnd();
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 100_000m ? n : null;
    }

    private static int Rounded(decimal value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>
    /// <paramref name="text"/> read with <paramref name="pattern"/> as an instant (UTC): with its own offset when it has one,
    /// otherwise in <paramref name="zone"/> (the repeated hour as the first, a skipped one as the clock read after it moved
    /// on). Null when it does not fit the pattern or falls outside <see cref="EarliestYear"/> to <see cref="LatestYear"/>.
    /// </summary>
    public static DateTime? ReadInstant(string text, InterfaceDatePattern pattern, TimeZoneInfo zone)
    {
        text = text.Trim();
        DateTime? utc = null;
        switch (pattern)
        {
            case InterfaceDatePattern.Iso8601:
                if (DateTimeOffset.TryParseExact(text, IsoWithOffset, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
                    utc = withOffset.UtcDateTime;
                else if (DateTime.TryParseExact(text, IsoInUtc, CultureInfo.InvariantCulture,
                             DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var inUtc))
                    utc = inUtc;
                else if (DateTime.TryParseExact(text, IsoLocal, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                    utc = ToUtc(local, zone);
                break;
            case InterfaceDatePattern.MonthDayYear24Hour:
                utc = Local(text, MonthDayYear24, zone);
                break;
            case InterfaceDatePattern.MonthDayYear12Hour:
                utc = Local(text, MonthDayYear12, zone);
                break;
            case InterfaceDatePattern.Compact:
                utc = Local(text, Compact, zone);
                break;
            case InterfaceDatePattern.UnixSeconds:
                // Nine or ten digits only (March 1973 to 2286, then the year check): a shorter run of digits is a clock
                // time (1430) or a date (20261221), never an instant in the early 1970s.
                if (text.Length is 9 or 10 && text.All(char.IsAsciiDigit)
                    && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                    utc = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                break;
        }
        return utc is { Year: >= EarliestYear and <= LatestYear } ? DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc) : null;
    }

    private static DateTime? Local(string text, string[] formats, TimeZoneInfo zone) =>
        DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) ? ToUtc(local, zone) : null;

    /// <summary>A wall-clock time in <paramref name="zone"/> as UTC: the first of a repeated hour; a skipped hour as the clock read after.</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        if (zone.IsInvalidTime(local))
            // In the hour skipped when daylight saving starts: read with the offset before the change, which is the time the
            // clock showed once it moved on (2:30 a.m. becomes 3:30 a.m. daylight time).
            return DateTime.SpecifyKind(local - zone.GetUtcOffset(local.AddDays(-1)), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>The first <paramref name="max"/> characters of <paramref name="value"/>, with an ellipsis when cut.</summary>
    internal static string Shortened(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    internal static string Plain(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }
}
