using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>A part of a free text that a release copy withholds (D15): start and length in the text as it was reviewed.</summary>
/// <param name="ReasonCode">One of <see cref="ReleaseReasons"/>.</param>
/// <param name="Replacement">For a pseudonym victim's name, the pseudonym; otherwise null (the placeholder is printed).</param>
/// <param name="Mandatory">Found by the system; the clerk cannot remove it.</param>
public sealed record ReleaseSpan(int Start, int Length, string ReasonCode, string? Replacement, bool Mandatory)
{
    public int End => Start + Length;
}

/// <summary>Something the record knows about a protected person, looked for in free text (D15).</summary>
/// <param name="Text">A name, alias, full name, street line or phone number as recorded.</param>
/// <param name="IsPhone">Matched by its digits, whatever the separators.</param>
/// <param name="Replacement">The pseudonym, for a pseudonym victim's names; null otherwise.</param>
/// <param name="IsExact">
/// Matched as written, word for word (any case, any run of spaces, a comma with or without spaces), and never by its
/// parts: a hyphenated word is not split. The internal prints' names (roadmap 1.19 PR 6).
/// </param>
/// <param name="IsDate">
/// <paramref name="Text"/> is a date of birth, <c>yyyy-MM-dd</c>, found whole in the forms a narrative writes it: month,
/// day and year with slashes, hyphens or dots (leading zeros either way, a two- or four-digit year), year first, and in
/// words ("June 1, 1980", "Jun. 1st 1980", "1 June 1980", "the 1st of June, 1980"); never by its parts (roadmap 1.27).
/// </param>
/// <param name="IsShared">
/// A word of the victim's name that someone else on the record also carries (a suspect who shares her surname). It is
/// replaced by <see cref="PseudonymText.Withheld"/>, never the pseudonym, so the other person's acts are not put on the
/// pseudonym, and it is kept where it is part of one of that person's full names (<see cref="PseudonymText.Substitute"/>'s
/// kept phrases). Roadmap 1.27, the owner's ruling on #508. A release copy withholds it without the pseudonym too, but for one inside a longer
/// name of the victim's, and leaves it in somebody else's full name only where the copy gives that name anyway (<see cref="ReleaseNameFinds"/>).
/// </param>
/// <param name="WithheldUnder">
/// The code of the reason a release copy withholds it under when that is not a protected person's (an order of nondisclosure,
/// 3.3 D26); null for theirs.
/// </param>
/// <param name="IsVehicleNumber">
/// The plate, VIN or owner-applied number of a victim's vehicle (<see cref="ReleaseSpanFinder.VehicleNumberPatterns"/>): matched by its
/// letters and digits, whatever stands between them. Roadmap 1.27, the owner's ruling of 23 December 2026.
/// </param>
/// <param name="IsFormer">
/// A name, or a part of one, a phone, a street line or a date of birth that only the history of the victim's records has (roadmap 1.29, D17). It can be somebody else's who was typed on the
/// victim's record by mistake, whether the report knows of them or not, so it is replaced as <paramref name="IsShared"/> is, never by the pseudonym.
/// But nobody else is known to have it, so a text that gives it does tell of the victim.
/// </param>
/// <param name="IsOfNowButMiddle">
/// A former whole name whose first and last name they have now, so that only a middle name sets it apart, which does not tell two people apart: a holder's correction replaces the
/// parts of now in it, as where their record never had that middle name.
/// </param>
public sealed record ProtectedTerm(
    string Text, bool IsPhone, string? Replacement, bool IsExact = false, bool IsDate = false, bool IsShared = false, string? WithheldUnder = null,
    bool IsVehicleNumber = false, bool IsFormer = false, bool IsOfNowButMiddle = false)
{
    /// <summary>In a text it can be about somebody else.</summary>
    public bool CanBeAnothers => IsShared || IsFormer;
}

/// <summary>Somebody's whole name in a text, and the name as it was looked for.</summary>
public sealed record ReleaseWholeName(int Start, int End, string Name);

/// <summary>
/// Where a text has the names of protected persons (<see cref="ReleaseSpanFinder.FindNames"/>). A word that is theirs and somebody else's too says
/// whose it is only inside a whole name, so each is told apart from the others.
/// </summary>
/// <param name="Theirs">Their names, with the pseudonym where they have one.</param>
/// <param name="Shared">A word that somebody else has too, standing by itself (<see cref="ProtectedTerm.IsShared"/>).</param>
/// <param name="InOthersNames">What stands in somebody else's whole name ("Garcia" in "John Garcia"), with each such name.</param>
public sealed record ReleaseNameFinds(
    IReadOnlyList<ReleaseSpan> Theirs, IReadOnlyList<ReleaseSpan> Shared, IReadOnlyList<(ReleaseSpan Span, IReadOnlyList<ReleaseWholeName> Names)> InOthersNames)
{
    /// <summary>These and others of the same text.</summary>
    public ReleaseNameFinds With(ReleaseNameFinds more) =>
        new([.. Theirs, .. more.Theirs], [.. Shared, .. more.Shared], [.. InOthersNames, .. more.InOthersNames]);

    /// <summary>Only the finds that <paramref name="counts"/> says yes to, each moved on by <paramref name="by"/> characters.</summary>
    public ReleaseNameFinds Where(Func<ReleaseSpan, bool> counts, int by = 0)
    {
        ReleaseSpan Moved(ReleaseSpan span) => span with { Start = span.Start + by };
        return new(Theirs.Where(counts).Select(Moved).ToList(), Shared.Where(counts).Select(Moved).ToList(),
            InOthersNames.Where(find => counts(find.Span)).Select(find => (Moved(find.Span),
                (IReadOnlyList<ReleaseWholeName>)find.Names.Select(name => name with { Start = name.Start + by, End = name.End + by }).ToList())).ToList());
    }

    /// <summary>Without what is only a part of a longer name of theirs: merged with it, it would take the pseudonym off that.</summary>
    public ReleaseNameFinds Settled()
    {
        // By where each begins, how far the names that begin there or before reach: a text can hold a name ten thousand times.
        var names = Theirs.OrderBy(name => name.Start).ToList();
        var starts = names.Select(name => name.Start).ToArray();
        var reach = new int[names.Count];
        for (var i = 0; i < names.Count; i++)
            reach[i] = Math.Max(names[i].End, i == 0 ? 0 : reach[i - 1]);
        bool IsApart(ReleaseSpan word)
        {
            var last = Array.BinarySearch(starts, word.Start + 1);
            if (last < 0)
                last = ~last;
            while (last > 0 && starts[last - 1] > word.Start)
                last--;
            return last == 0 || reach[last - 1] < word.End;
        }
        return this with { Shared = Shared.Where(IsApart).ToList(), InOthersNames = InOthersNames.Where(find => IsApart(find.Span)).ToList() };
    }
}

/// <summary>
/// Finds what a release copy must withhold from a free text whatever the clerk decides (D15): every whole-word,
/// case-insensitive occurrence of a protected person's recorded names, aliases and full name (a figure typed onto it or not), street line and phone; every
/// recorded licence, ID and social security number of anyone on the record, and every plate and VIN of a vehicle on it (Texas:
/// Gov't Code 552.130); and the patterns of social security numbers, e-mail addresses (552.137), card numbers passing the Luhn
/// check (552.136) and VINs passing their check digit. It errs
/// toward withholding: a suspect who shares a victim's first name is withheld too. It cannot find nicknames,
/// misspellings, relatives or a description that identifies a child; the clerk's review confirmation says so.
/// </summary>
public static class ReleaseSpanFinder
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    // Run together or with up to two spaces, hyphens or dots; or with something in both places, up to three together: spaces, dashes or minuses of
    // any kind, characters nobody sees and dots, since "123 - 45 - 6789" is written so and a word processor makes its hyphens dashes. In one
    // place alone those would take a number and a time for one ("#10234 - 2230 hrs"): only its shape says what the number is.
    private static readonly Regex SocialSecurityPattern = new(
        @"(?<!\d)\d{3}(?:[- .]{0,2}\d{2}[- .]{0,2}|[\p{Zs}\p{Pd}\p{Cf}\u2212.]{1,3}\d{2}[\p{Zs}\p{Pd}\p{Cf}\u2212.]{1,3})\d{4}(?!\d)",
        RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex EmailPattern = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, Timeout);
    // 17 characters without I, O or Q, run together or with hyphens, also right behind "VIN"; some barcodes put an I before them.
    // NormalizeVin and the check digit decide.
    private static readonly Regex VinPattern = new(@"(?<=(?<![A-Za-z0-9])(?:VIN)?)I?[A-HJ-NPR-Z0-9](?:[\p{Pd}\p{Cf}]?[A-HJ-NPR-Z0-9]){16}(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    // A run of digits with up to two spaces, dots, dashes or minuses of any kind or characters nobody sees between them, or a dash with a space
    // on each side ("4111 \u2013 1111", as a word processor leaves it); card numbers are looked for inside it (CardSpans).
    private static readonly Regex DigitRun = new(
        @"(?<!\d)\d(?:(?:[\p{Zs}\p{Pd}\p{Cf}\u2212.]{0,2}|\p{Zs}[\p{Pd}\u2212]\p{Zs})\d)*(?!\d)", RegexOptions.CultureInvariant, Timeout);

    /// <param name="identifiers">
    /// Recorded licence, state ID and social security numbers of anyone on the record, and the plates and VINs of its vehicles, each with
    /// its kind (<see cref="ReleaseSpanKind.LicenceOrId"/>, <see cref="ReleaseSpanKind.SocialSecurity"/> or
    /// <see cref="ReleaseSpanKind.VehicleNumber"/>), so it is looked for as it is written and the copy cites the right section for it.
    /// </param>
    public static IReadOnlyList<ReleaseSpan> Find(
        string text, StateProfile state, IEnumerable<ProtectedTerm> protectedTerms, IEnumerable<(string Value, ReleaseSpanKind Kind)> identifiers)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<ReleaseSpan>();
        if (text.Length == 0)
            return found;

        // Nobody else's names are known here: a word that is somebody else's too is withheld wherever it is.
        var names = FindNames(text, state, protectedTerms, [], _ => false).Settled();
        found.AddRange(names.Theirs.Concat(names.Shared));

        // Curly and modifier apostrophes read as straight ones, character for character, so a span found in the folded
        // text has the same start and length in the text itself.
        var search = FoldApostrophes(text);
        foreach (var (identifier, kind) in identifiers.Where(i => !string.IsNullOrWhiteSpace(i.Value))
                     .DistinctBy(i => (i.Value.Trim().ToUpperInvariant(), i.Kind)))
        {
            var code = ReleaseReasons.IdentifierFor(state, kind is ReleaseSpanKind.SocialSecurity or ReleaseSpanKind.VehicleNumber ? kind : ReleaseSpanKind.LicenceOrId).Code;
            foreach (var pattern in IdentifierPatterns(identifier, kind))
                foreach (Match m in pattern.Matches(search))
                    found.Add(new ReleaseSpan(m.Index, m.Length, code, null, Mandatory: true));
        }

        var ssnCode = ReleaseReasons.IdentifierFor(state, ReleaseSpanKind.SocialSecurity).Code;
        foreach (Match m in SocialSecurityPattern.Matches(text))
            found.Add(new ReleaseSpan(m.Index, m.Length, ssnCode, null, Mandatory: true));

        var emailCode = ReleaseReasons.IdentifierFor(state, ReleaseSpanKind.Email).Code;
        foreach (Match m in EmailPattern.Matches(text))
            found.Add(new ReleaseSpan(m.Index, m.Length, emailCode, null, Mandatory: true));

        var vinCode = ReleaseReasons.IdentifierFor(state, ReleaseSpanKind.VehicleNumber).Code;
        found.AddRange(Vins(text).Select(vin => new ReleaseSpan(vin.Index, vin.Length, vinCode, null, Mandatory: true)));

        var cardCode = ReleaseReasons.IdentifierFor(state, ReleaseSpanKind.Card).Code;
        foreach (Match m in DigitRun.Matches(text))
            foreach (var (start, length) in CardSpans(m))
                found.Add(new ReleaseSpan(start, length, cardCode, null, Mandatory: true));

        return Merge(found);
    }

    /// <summary>
    /// Where the text has what the record knows of protected persons, their names above all, and whose a word is that somebody else has too: in
    /// "John Garcia, Maria's husband" the surname is his, and in "Maria Garcia" hers.
    /// </summary>
    /// <param name="others">
    /// Whole names of people whom nothing protects, first name first, as a text writes them. None may be a name that a protected person could be
    /// written by, and "Garcia, John" is none: in "he struck Ms. Garcia, John ran" the surname is somebody else's.
    /// </param>
    /// <param name="isTheirs">Whether a word is part of a protected person's name: "John Garcia" in "Luis John Garcia" can be Luis's.</param>
    public static ReleaseNameFinds FindNames(
        string text, StateProfile state, IEnumerable<ProtectedTerm> terms, IEnumerable<string> others, Func<string, bool> isTheirs)
    {
        ArgumentNullException.ThrowIfNull(text);
        var search = FoldApostrophes(text);
        var finds = new List<(ReleaseSpan Span, bool IsShared)>();
        foreach (var term in terms.DistinctBy(t => (t.Text.Trim().ToUpperInvariant(), t.IsPhone, t.Replacement, t.WithheldUnder, t.IsExact, t.IsShared)))
            foreach (var pattern in TermPatterns(term))
                foreach (Match m in pattern.Matches(search))
                    finds.Add((new ReleaseSpan(m.Index, m.Length, ReleaseReasons.SystemFor(state, term.WithheldUnder).Code, term.Replacement, Mandatory: true), term.IsShared));
        var whole = finds.Count == 0 ? [] : ReleaseWholeNames.Find(search, others, isTheirs);
        var sharedAt = finds.Where(find => find.IsShared).Select(find => find.Span.Start).ToHashSet();

        var (theirs, shared, inOthers) = (new List<ReleaseSpan>(), new List<ReleaseSpan>(), new List<(ReleaseSpan, IReadOnlyList<ReleaseWholeName>)>());
        foreach (var (span, isShared) in finds)
        {
            // A name's pattern takes the full stop behind it.
            var (start, end) = (span.Start, span.Length > 1 && search[span.End - 1] == '.' ? span.End - 1 : span.End);
            var over = ReleaseWholeNames.Over(whole, start, end);
            var around = over.Where(name => name.Start <= start && end <= name.End && name.End - name.Start > end - start).ToList();
            if (around.Count > 0)
            {
                inOthers.Add((span with { Replacement = null }, around));
                continue;
            }
            // "Garcia, Maria" that begins in "John Garcia", and "Garcia. Maria" that ends in "Maria Reyes": what is left of it is hers, and the rest is in
            // the other's name. It is told here, since a word of a compound name of hers that they have too is not looked for by itself.
            var before = over.LastOrDefault(name => name.Start < start && name.End < end);
            var behind = over.FirstOrDefault(name => name.Start > start && name.End > end);
            if (before is null && behind is null)
            {
                (isShared ? shared : theirs).Add(span);
                continue;
            }
            if (before is not null)
            {
                inOthers.Add((span with { Length = before.End - start, Replacement = null }, [before]));
                for (start = before.End; start < end && !char.IsLetterOrDigit(search[start]);)
                    start++;
            }
            if (behind is not null)
            {
                inOthers.Add((span with { Start = behind.Start, Length = end - behind.Start, Replacement = null }, [behind]));
                for (end = behind.Start; end > start && !char.IsLetterOrDigit(search[end - 1]);)
                    end--;
            }
            if (start >= end)
                continue;
            // Without the rest, a surname that somebody else has is only that.
            var isWord = isShared || sharedAt.Contains(start);
            (isWord ? shared : theirs).Add(span with
            {
                Start = start, Length = (behind is null ? span.End : end) - start, Replacement = isWord ? null : span.Replacement,
            });
        }
        return new ReleaseNameFinds(theirs, shared, inOthers);
    }

    /// <summary>
    /// The text has one of the recorded numbers in it, or a VIN: it is no plain value then, whatever it reads as. The other patterns do not
    /// count, since a ZIP code of nine digits looks like a social security number.
    /// </summary>
    public static bool HoldsNumber(string text, IEnumerable<(string Value, ReleaseSpanKind Kind)> identifiers) =>
        Vins(text).Any() || HoldsRecorded(text, identifiers);

    /// <summary>The text has one of the recorded numbers in it.</summary>
    public static bool HoldsRecorded(string text, IEnumerable<(string Value, ReleaseSpanKind Kind)> identifiers) =>
        identifiers.Where(i => !string.IsNullOrWhiteSpace(i.Value)).Any(i => IdentifierPatterns(i.Value, i.Kind).Any(p => p.IsMatch(text)));

    private static IEnumerable<Regex> IdentifierPatterns(string identifier, ReleaseSpanKind kind) =>
        kind is ReleaseSpanKind.VehicleNumber ? VehicleNumberPatterns(identifier).Concat(NamedPlatePatterns(identifier))
        : CharactersPattern(identifier) is { } characters ? [characters] : [];

    /// <summary>The VINs in the text that pass their check digit, with a letter in them, as nearly every VIN has and another long number has not.</summary>
    private static IEnumerable<Match> Vins(string text) =>
        VinPattern.Matches(text).Where(run => VehicleNumbers.NormalizeVin(run.Value) is { } vin && vin.Any(char.IsAsciiLetter) && VehicleNumbers.IsConforming(vin));

    /// <summary>
    /// Spans in order with no overlaps: overlapping or touching spans become one, which keeps a mandatory span's reason
    /// over a clerk's and a replacement only when every span merged into it carried the same one.
    /// </summary>
    public static IReadOnlyList<ReleaseSpan> Merge(IEnumerable<ReleaseSpan> spans)
    {
        var result = new List<ReleaseSpan>();
        foreach (var span in spans.Where(s => s.Length > 0).OrderBy(s => s.Start).ThenByDescending(s => s.Length))
        {
            if (result.Count > 0 && span.Start <= result[^1].End)
            {
                var last = result[^1];
                var end = Math.Max(last.End, span.End);
                var mandatory = last.Mandatory || span.Mandatory;
                var reason = last.Mandatory || !span.Mandatory ? last.ReasonCode : span.ReasonCode;
                var replacement = last.Replacement is not null && last.Replacement == span.Replacement ? last.Replacement : null;
                result[^1] = new ReleaseSpan(last.Start, end - last.Start, reason, replacement, mandatory);
            }
            else
                result.Add(span);
        }
        return result;
    }

    /// <summary>
    /// The text as a release copy prints it: each span replaced by its pseudonym in brackets or by
    /// <c>[Withheld: citation]</c>. Spans must be merged first.
    /// </summary>
    public static string Apply(string text, IReadOnlyList<ReleaseSpan> merged, Func<string, string> printedCitation)
    {
        var builder = new StringBuilder(text.Length);
        var at = 0;
        foreach (var span in merged)
        {
            if (span.Start < at || span.End > text.Length)
                throw new ArgumentException("Spans must be merged and inside the text.", nameof(merged));
            builder.Append(text, at, span.Start - at);
            builder.Append(span.Replacement is { } pseudonym ? $"[{pseudonym}]" : $"[Withheld: {printedCitation(span.ReasonCode)}]");
            at = span.End;
        }
        builder.Append(text, at, text.Length - at);
        return builder.ToString();
    }

    /// <summary>
    /// How a protected term is looked for: a name or street line as whole words, a point by its numbers, a phone by its digits, a
    /// vehicle's number by its letters and digits. Match them against
    /// the text with its apostrophes folded (<see cref="FoldApostrophes"/>), as <see cref="Find"/> does.
    /// </summary>
    public static IEnumerable<Regex> TermPatterns(ProtectedTerm term) =>
        term.IsPhone ? PhonePatterns(term.Text)
        : term.IsDate ? DatePatterns(term.Text)
        : term.IsVehicleNumber ? VehicleNumberPatterns(term.Text)
        : term.IsExact ? ExactPattern(FoldApostrophes(term.Text))
        : GeoCoordinates.TryRead(term.Text, out var latitude, out var longitude) ? PointPatterns(term.Text, latitude, longitude)
        : NamePatterns(FoldApostrophes(term.Text));

    /// <summary>
    /// A term word for word, as <see cref="ProtectedTerm.IsExact"/> says, a figure typed onto a word or not (<see cref="Phrase"/>); nothing for a
    /// term too short to look for.
    /// </summary>
    /// <param name="isKept">The term is somebody else's whole name, which stays (<see cref="Phrase"/>).</param>
    public static IEnumerable<Regex> ExactPattern(string term, bool isKept = false)
    {
        var parts = term.Split(',').Select(p => p.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length > 0).ToArray();
        // A lone initial ("J." or "J") is too short to look for: it would match every other initial.
        if (parts.Length == 0 || (parts.Length == 1 && parts[0].Length == 1 && parts[0][0].Trim('.').Length < 2))
            yield break;
        yield return Phrase(parts.SelectMany(words => words.Select((word, i) => (i == 0 ? Comma : @"\s+", word))).ToList(), isKept: isKept);
    }

    /// <summary>Curly and modifier apostrophes as straight ones, character for character, so positions are unchanged.</summary>
    public static string FoldApostrophes(string value) =>
        value.Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u02BC', '\'').Replace('`', '\'');

    /// <summary>
    /// A name or street line as whole words, any case, any run of spaces or commas between them, a word's closing full
    /// stop optional ("Ln." also matches "Ln,"), a figure typed onto one or not (<see cref="Phrase"/>); and each part of a
    /// one-word hyphenated name on its own ("Garcia-Lopez" also matches "Garcia"). A street line (its first word starts with
    /// a digit, the house number) is found in its other written forms instead (<see cref="StreetPattern"/>), and not with a
    /// figure typed onto it. Nothing for a term too short to look for.
    /// </summary>
    private static IEnumerable<Regex> NamePatterns(string term)
    {
        var words = term.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.')).Where(w => w.Length > 0).ToArray();
        if (words.Length == 0 || (words.Length == 1 && words[0].Length < 2))
            yield break;
        if (words.Length > 1 && char.IsAsciiDigit(words[0][0]))
        {
            yield return StreetPattern(words);
            yield break;
        }
        yield return WholeWords(words);
        if (words.Length == 1 && words[0].Contains('-'))
            foreach (var part in words[0].Split('-', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length >= 2))
                yield return WholeWords([part]);
    }

    /// <summary>
    /// A street line in the forms it is written (roadmap 1.27, the owner's ruling on #508): each street type, direction,
    /// ordinal and unit word also as its other form ("Ln" and "Lane", "N" and "North", "1st" and "First", "Apt" and
    /// "Apartment"); a direction, a closing street type and a unit with what follows it may be left out ("4418 Larkspur"
    /// finds "4418 N Larkspur Ln Apt 2"'s house). The house number and at least one other word are always needed.
    /// </summary>
    private static Regex StreetPattern(string[] words)
    {
        const string Gap = @"\.?[\s,]+";
        var unitAt = Array.FindIndex(words, 1, w => UnitWords.Contains(w.ToUpperInvariant()));
        var end = unitAt < 0 ? words.Length : unitAt;
        if (end < 2)
            return WholeWords(words);
        // Optional: a direction anywhere, and the street type closing the street, but only while another word is left.
        var optional = new bool[end];
        for (var i = 1; i < end; i++)
            optional[i] = Directions.ContainsKey(words[i].ToUpperInvariant())
                || (i == end - 1 && StreetTypes.ContainsKey(words[i].ToUpperInvariant()));
        if (Enumerable.Range(1, end - 1).All(i => optional[i]))
            Array.Clear(optional);

        // A direction the stored line does not have may be written all the same, before the street or after its type
        // ("4418 W Larkspur Ln" for a stored "4418 Larkspur Ln").
        // Only after a space, so a following initial or another street after a comma or full stop is not taken along
        // ("Ln. S. Smith", "Ln, E 5th St").
        var anyDirection = $@"(?:\s+(?:{string.Join('|', Directions.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape))}))?";
        var body = new StringBuilder(Forms(words[0]));
        if (!Directions.ContainsKey(words[1].ToUpperInvariant()))
            body.Append(anyDirection);
        for (var i = 1; i < end; i++)
        {
            var piece = Gap + Forms(words[i]);
            body.Append(optional[i] ? $"(?:{piece})?" : piece);
        }
        if (!Directions.ContainsKey(words[end - 1].ToUpperInvariant()))
            body.Append(anyDirection);
        if (unitAt >= 0)
            body.Append("(?:").Append(string.Concat(words[unitAt..].Select(w => Gap + Forms(w)))).Append(")?");
        body.Append(@"\.?");
        return new Regex($@"(?<![\p{{L}}\p{{N}}]){body}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

        static string Forms(string word)
        {
            var upper = word.ToUpperInvariant();
            var forms = StreetTypes.GetValueOrDefault(upper) ?? Directions.GetValueOrDefault(upper) ?? Ordinals.GetValueOrDefault(upper)
                ?? UnitForms.GetValueOrDefault(upper) ?? [upper];
            return forms.Length == 1 ? Regex.Escape(word) : $"(?:{string.Join('|', forms.OrderByDescending(f => f.Length).Select(Regex.Escape))})";
        }
    }

    /// <summary>
    /// A home known by its point (roadmap 1.12): the text itself, as any other line is found, and its numbers however many decimals they
    /// are written with: more than the point is kept to ("30.2671531"), closing zeros ("30.26720"), or fewer, cut or rounded, down to four
    /// (about 11 m; a point recorded with fewer is found as it was recorded). Either number can come first, with zeros before it
    /// ("097.7431"), and the signs, a degree sign, a hemisphere, a label, a line end or a map link's "%2C" can stand between them
    /// ("Lat 30.2672\nLong -97.7431", "30.2672° N, 97.7431° W"): two such numbers are no coincidence. Where they are so round that they
    /// could be ("30.5, -97"), only a pair that reads as a point is found: with its signs, or with both hemispheres, each after or before
    /// its number ("30.5 N, 97 W", "N 30.5 / W 97").
    /// </summary>
    private static IEnumerable<Regex> PointPatterns(string term, double latitude, double longitude)
    {
        // A run of spaces counts as one, and nothing here can be read in two ways, so no text makes the search slow.
        const string Near = @"(?>\s+|%[0-9A-F]{2}|![34]d|[^\d\s]){1,60}?";
        const string Label = @"(?:(?:LAT(?:ITUDE)?|LON(?:GITUDE|G)?|LNG)(?>[\s.:=]+))?";
        // A masculine ordinal is typed for a degree sign.
        const string Degree = @"(?:(?>\s*)(?:[\u00b0\u00ba]|DEG(?:REES?)?\.?))?";
        const string Beside = Degree + @"(?:(?>\s*)(?:NORTH|SOUTH|EAST|WEST|[NSEW])(?!\p{L}))?\.?(?>[\s,;/|]+)" + Label;
        const string Between = @"(?>[\s,.;/|\u2013\u2014-]*)(?:AND(?>\s+))?" + Label;

        foreach (var asWritten in NamePatterns(term))
            yield return asWritten;
        var (lat, latDecimals) = DegreeForms(latitude);
        var (lng, lngDecimals) = DegreeForms(longitude);
        var isTelling = latDecimals + lngDecimals >= GeoCoordinates.Decimals;
        var ofLatitude = latitude < 0 ? "S(?:OUTH)?" : "N(?:ORTH)?";
        var ofLongitude = longitude < 0 ? "W(?:EST)?" : "E(?:AST)?";
        yield return Pair((latitude, lat, ofLatitude), (longitude, lng, ofLongitude));
        yield return Pair((longitude, lng, ofLongitude), (latitude, lat, ofLatitude));

        // The digits before it are another number's, unless they end a link's "%20".
        Regex Pair((double Degrees, string Forms, string Hemisphere) first, (double Degrees, string Forms, string Hemisphere) second) => new(
            @"(?:(?<!\d)|(?<=%[0-9A-F]{2}))"
            + (isTelling ? $"[-+]?0*{first.Forms}{Near}0*{second.Forms}"
                : $"(?:{Sign(first.Degrees)}0*{first.Forms}{Beside}{Sign(second.Degrees)}0*{second.Forms}"
                    + $@"|{InHemisphere(first.Forms, first.Hemisphere)}{Between}{InHemisphere(second.Forms, second.Hemisphere)}(?!\p{{L}}))"),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

        static string Sign(double degrees) => degrees < 0 ? @"[-\u2212\u2013]" : @"\+?";
        static string InHemisphere(string forms, string hemisphere) =>
            $@"(?:(?<!\p{{L}}){hemisphere}(?>[\s.:]*)0*{forms}{Degree}|0*{forms}{Degree}(?>\s*){hemisphere}(?!\p{{L}}))";
    }

    /// <summary>The ways one of a point's numbers is written, without its sign, and how many decimals it is recorded with.</summary>
    private static (string Forms, int Decimals) DegreeForms(double degrees)
    {
        const int Kept = GeoCoordinates.Decimals;
        const int Fewest = 4;
        const long One = 1_000_000; // the kept decimals of one degree
        var value = (long)Math.Round(Math.Abs(GeoCoordinates.Round(degrees)) * One);
        var decimals = Kept;
        for (var rest = value; decimals > 0 && rest % 10 == 0; rest /= 10)
            decimals--;

        // Every further decimal that still rounds to it.
        var forms = new List<string> { $@"{Written(value, Kept)}(?:[0-5]\d*)?" };
        if (value > 0)
            forms.Add($@"{Written(value - 1, Kept)}[5-9]\d*");
        for (var count = Math.Min(Fewest, decimals); count < Kept; count++)
        {
            var step = (long)Math.Pow(10, Kept - count);
            forms.Add(Written(value / step * step, count));
            forms.Add(Written((value + step / 2) / step * step, count));
        }
        // A full stop and a digit after a whole number are its decimals; after decimals they begin the next sentence ("-97.7431.2 adults").
        return ($@"(?:{string.Join('|', forms.Distinct().Select(f => f + (f.Contains('.') ? @"(?!\d)" : @"(?!\.?\d)")))})", decimals);

        static string Written(long value, int count) =>
            count == 0 ? $"{value / One}" : $@"{value / One}\.{(value % One).ToString("D6", System.Globalization.CultureInfo.InvariantCulture)[..count]}";
    }

    /// <summary>Each form of a word looked up by any one of them: <c>"LANE"</c> and <c>"LN"</c> both give both.</summary>
    private static IReadOnlyDictionary<string, string[]> FormsOf(params string[][] groups) =>
        groups.SelectMany(g => g.Select(f => (Form: f, Group: g))).ToDictionary(x => x.Form, x => x.Group, StringComparer.Ordinal);

    /// <summary>The common street types (USPS Publication 28, appendix C1), each with its usual abbreviations.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> StreetTypes = FormsOf(
        ["STREET", "ST", "STR"], ["AVENUE", "AVE", "AV"], ["LANE", "LN"], ["DRIVE", "DR"], ["ROAD", "RD"],
        ["BOULEVARD", "BLVD"], ["COURT", "CT"], ["CIRCLE", "CIR"], ["PLACE", "PL"], ["TERRACE", "TER", "TERR"],
        ["PARKWAY", "PKWY"], ["HIGHWAY", "HWY"], ["TRAIL", "TRL"], ["WAY", "WY"], ["SQUARE", "SQ"], ["LOOP", "LP"],
        ["COVE", "CV"], ["CROSSING", "XING"], ["EXPRESSWAY", "EXPY"], ["FREEWAY", "FWY"], ["PIKE", "PK"], ["PLAZA", "PLZ"],
        ["POINT", "PT"], ["RIDGE", "RDG"], ["RUN"], ["PATH"], ["ALLEY", "ALY"], ["BEND", "BND"], ["CREEK", "CRK"],
        ["GROVE", "GRV"], ["HEIGHTS", "HTS"], ["HILL", "HL"], ["HOLLOW", "HOLW"], ["LANDING", "LNDG"], ["MEADOWS", "MDWS"],
        ["PARK"], ["PASS"], ["SPRINGS", "SPGS"], ["SUMMIT", "SMT"], ["VALLEY", "VLY"], ["VIEW", "VW"], ["VISTA", "VIS"]);

    private static readonly IReadOnlyDictionary<string, string[]> Directions = FormsOf(
        ["NORTH", "N"], ["SOUTH", "S"], ["EAST", "E"], ["WEST", "W"],
        ["NORTHEAST", "NE"], ["NORTHWEST", "NW"], ["SOUTHEAST", "SE"], ["SOUTHWEST", "SW"]);

    private static readonly IReadOnlyDictionary<string, string[]> Ordinals = FormsOf(
        ["1ST", "FIRST"], ["2ND", "SECOND"], ["3RD", "THIRD"], ["4TH", "FOURTH"], ["5TH", "FIFTH"],
        ["6TH", "SIXTH"], ["7TH", "SEVENTH"], ["8TH", "EIGHTH"], ["9TH", "NINTH"], ["10TH", "TENTH"]);

    private static readonly IReadOnlyDictionary<string, string[]> UnitForms = FormsOf(
        ["APARTMENT", "APT"], ["SUITE", "STE"], ["UNIT"], ["BUILDING", "BLDG"], ["LOT"], ["SPACE", "SPC"], ["ROOM", "RM"]);

    private static readonly IReadOnlySet<string> UnitWords = UnitForms.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// A date of birth (<c>yyyy-MM-dd</c>) in the forms <see cref="ProtectedTerm.IsDate"/> lists, each matched whole: a
    /// time, another date, a lone year or a lone day is never touched. Nothing for text that is not a date.
    /// </summary>
    private static IEnumerable<Regex> DatePatterns(string iso)
    {
        if (!DateOnly.TryParseExact(iso.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
            yield break;
        static string Padded(int value) => value < 10 ? $"0?{value}" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var month = Padded(date.Month);
        var day = Padded(date.Day);
        var year = date.Year.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var monthName = MonthNames[date.Month - 1];
        var named = $"(?:{string.Join('|', monthName.Select(m => m.Length > 4 || m == "JUNE" || m == "JULY" ? m : m + @"\.?"))})";
        var dayWord = $@"{day}(?:st|nd|rd|th)?";
        // Between the day and the year: a comma, a space or "of" ("June 1st of 1980").
        const string Gap = @"(?:\s*,\s*|\s+)(?:of\s+)?";
        // A letter beside a figure is no part of the date: a name typed onto it ("6/1/1980Luis"), a label ("DOB6/1/1980"), or the time
        // of a year-first one ("1980-06-01T00:00").
        const string Before = @"(?<!\p{N})";
        // After a four-digit year anything but a digit may follow (a range, "6/1/1980-6/2/1980"); after a
        // two-digit year not another separator and digit ("6/1/80/2" is something else).
        const string After = @"(?!\p{N})";
        const string AfterShortYear = @"(?!\p{N}|[/.\-]\d)";
        var options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        // Month, day and year with one separator throughout; year, month and day.
        yield return new Regex($@"{Before}{month}(?<sep>[/.\-]){day}\k<sep>(?:{year}{After}|{year[2..]}{AfterShortYear})", options, Timeout);
        yield return new Regex($@"{Before}{year}(?<sep>[/.\-]){month}\k<sep>{day}{After}", options, Timeout);
        // "June 1, 1980", "Jun. 1st 1980", "June 1st of 1980"; "1 June 1980", "the 1st of June, 1980".
        yield return new Regex($@"{Before}{named}\s+{dayWord}{Gap}{year}{After}", options, Timeout);
        yield return new Regex($@"{Before}{dayWord}\s+(?:of\s+)?{named}{Gap}{year}{After}", options, Timeout);
        // Day, month and year run together or with one hyphen, dot or slash throughout: "1-Jun-1980", "01JUN1980".
        yield return new Regex($@"{Before}{day}(?<sep>[\-./]?){named}\k<sep>{year}{After}", options, Timeout);
    }

    /// <summary>Each month's name and its abbreviations, longest first.</summary>
    private static readonly string[][] MonthNames =
    [
        ["JANUARY", "JAN"], ["FEBRUARY", "FEB"], ["MARCH", "MAR"], ["APRIL", "APR"], ["MAY"], ["JUNE", "JUN"],
        ["JULY", "JUL"], ["AUGUST", "AUG"], ["SEPTEMBER", "SEPT", "SEP"], ["OCTOBER", "OCT"], ["NOVEMBER", "NOV"], ["DECEMBER", "DEC"],
    ];

    private static Regex WholeWords(IEnumerable<string> words) => Phrase(words.Select(word => (@"\.?[\s,]+", word)).ToList(), @"\.?");

    private const string Comma = @"\s*,\s*";

    /// <summary>
    /// The words, each with what stands between it and the one before, where no letter is beside them. A figure typed onto a letter is no part of the
    /// word, which is found without it ("Garcia2", "12/01/26Luis", "Luis2 Garcia"), unless it makes something else of the word (<see cref="NoFigureBefore"/>,
    /// <see cref="NoFigureBehind"/>) or stands beside a comma or a full stop, which can part two people
    /// ("John Garcia2, Maria"): each word is then found by itself.
    /// </summary>
    /// <param name="end">What the last word can take with it.</param>
    /// <param name="isKept">
    /// The words are somebody else's whole name, which stays. A figure can only be typed onto the end of it ("John Garcia2"): before it or inside it, it can be
    /// a call sign, a day or a list's ("told 2John Garcia ran"). Nor at the end where that is a first name ("Ms. Garcia, John2 ran") or a month.
    /// </param>
    private static Regex Phrase(IReadOnlyList<(string Between, string Word)> words, string end = "", bool isKept = false)
    {
        string Join(string between, char left, char right)
        {
            if (isKept || between == Comma)
                return between;
            var (behind, before) = (!char.IsNumber(left), !char.IsNumber(right));
            return $"(?:{between}{(behind ? @"|\p{N}+\s+" + (before ? @"\p{N}*" : "") : "")}{(before ? @"|\s+\p{N}+" : "")})";
        }
        var body = new StringBuilder(isKept ? @"(?<!\p{N})" : "");
        for (var i = 0; i < words.Count; i++)
        {
            var (between, word) = words[i];
            if (i > 0)
                body.Append(Join(between, words[i - 1].Word[^1], word[0]));
            body.Append(isKept ? Regex.Escape(word) : NoFigureBefore(word) + Regex.Escape(word) + NoFigureBehind(word));
        }
        if (isKept && (IsMonth(words[^1].Word) || words.Skip(1).Any(word => word.Between == Comma)))
            body.Append(@"(?!\p{N})");
        return new Regex($@"(?<!\p{{L}}){body}{end}(?!\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    }

    /// <summary>
    /// The figure that may not stand right before a word, since the two are something else than the word: any before one that begins with a figure itself
    /// ("4418" in "14418"); the day before a month ("12MAY2026"), but not the end of a date or a time ("12/01/26May", "0200May", "14:00May") or a label
    /// ("V1May"); and any before what a figure counts (<see cref="Counted"/>: "5miles", "15MIN"), unless that is written as a name ("26Miles") or stands
    /// behind a whole date in figures ("12/01/26MIN").
    /// </summary>
    private static string NoFigureBefore(string word) =>
        char.IsNumber(word[0]) ? @"(?<!\p{N})"
        : IsMonth(word) ? @"(?<!(?<![\p{L}\p{N}#]|\p{N}[/.\-:])\p{N}{1,2})"
        : Counted.Contains(word) ? @"(?:(?<!\p{N})|(?<=\p{N}[/.\-]\p{N}{1,2}[/.\-]\p{N}{2,4})|(?=(?-i:\p{Lu}\p{Ll})))"
        : "";

    /// <summary>
    /// The same right behind a word: any behind one that ends with a figure ("FM 544" in "FM 5441"); and behind a month the year, a counted day or a day with
    /// its year ("May2026", "May5th", "May5, 2026"), but not a time ("May2015hrs").
    /// </summary>
    private static string NoFigureBehind(string word)
    {
        const string Year = @"(?:19|20)\d\d(?!\p{N}|h(?:(?:ou)?rs?)?(?!\p{L}))";
        return char.IsNumber(word[^1]) ? @"(?!\p{N})"
            : IsMonth(word) ? $@"(?!{Year}|\d{{1,2}}(?:(?:st|nd|rd|th)(?!\p{{L}})|(?:\s*,\s*|\s+){Year}))"
            : "";
    }

    internal static bool IsMonth(string word) => MonthNames.Any(names => names.Contains(word, StringComparer.OrdinalIgnoreCase));

    /// <summary>What is written right behind a figure and is also a name, or a part of one with a hyphen ("St-Pierre"): "1st", "8oz", "5.2ng", "18wheeler".</summary>
    private static readonly HashSet<string> Counted = new((
        "st nd rd th am pm min mins sec secs hr hrs mo mos yr yrs yo day days week weeks in ft foot yd yard yards mi mile miles mm cm km oz lb lbs pound pounds " +
        "gal cal ga gr mg kg ml pack packs round rounds door way story lane lanes block blocks page pages man ton tons gauge ball ng wheeler wheelers").Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A phone number by its digits, with any spaces, hyphens, dots, slashes or brackets between them: as recorded, without
    /// a leading country code 1, and a ten-digit number also by its last seven digits (the local number written alone).
    /// </summary>
    private static IEnumerable<Regex> PhonePatterns(string value)
    {
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 7)
            yield break;
        var forms = new List<string> { digits };
        if (digits.Length == 11 && digits[0] == '1')
            forms.Add(digits[1..]);
        if (forms[^1].Length == 10)
            forms.Add(forms[^1][3..]);
        foreach (var form in forms.Distinct())
        {
            var body = string.Join(@"[\s\-\.\(\)/]*", form.Select(d => d.ToString()));
            // An area code's opening bracket goes with the number ("(512) 555-0147"), so no stray "(" is left before it.
            var bracket = form.Length == 10 ? @"(?:\(\s*)?" : "";
            yield return new Regex($@"(?<!\d){bracket}{body}(?!\d)", RegexOptions.CultureInvariant, Timeout);
        }
    }

    /// <summary>
    /// What may stand between two characters of a number: a space, a hyphen, dash or minus of any kind (a word processor's among them), a
    /// character nobody sees (\p{Cf}), a dot, a slash, an underscore, or the star or bullet typed for the emblem on a plate.
    /// </summary>
    private const string Separator = @"[\s\p{Pd}\p{Cf}\u2212./_*\u00B7\u2022]";

    private static readonly string AnyState = string.Join('|', UsStates.All.Select(s => s.Code));

    /// <summary>What a vehicle's number may be run into: "VIN1HG...", "LPABC1234", or the state in front of a plate ("TXABC1234").</summary>
    private static readonly string VehicleLead = $"VIN|LP|LIC|TAG|PLATE|{AnyState}";

    /// <summary>
    /// A licence, ID or social security number, or a vehicle's, by its letters and digits, any case, with what <see cref="Separator"/> says
    /// between them and no other letter or digit before or after; a vehicle's can also be run into its <see cref="VehicleLead"/> or state.
    /// </summary>
    private static Regex? CharactersPattern(string value, bool ofVehicle = false)
    {
        var chars = value.Where(char.IsAsciiLetterOrDigit).ToArray();
        if (chars.Length < 4)
            return null;
        var body = string.Join($"{Separator}*", chars);
        const string Before = "(?<![A-Za-z0-9])";
        const string After = "(?![A-Za-z0-9])";
        // The lead is looked for once the number is found: in front of it, it would be tried at every character of the text.
        return new Regex(ofVehicle ? $"{body}(?=(?:{AnyState})?{After})(?<={Before}(?:{VehicleLead})?{body})" : Before + body + After,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    }

    /// <summary>
    /// A vehicle's number as <see cref="CharactersPattern"/> finds it ("ABC-1234", "abc 1234", "TXABC1234", "ABC1234TX"). One of letters alone (a personal plate,
    /// HOPE) is also a word, so it is found only as a plate is written: in capitals, with nothing between them. Nothing for a number of
    /// fewer than four characters, which would match too much else.
    /// </summary>
    public static IEnumerable<Regex> VehicleNumberPatterns(string value)
    {
        if (CharactersPattern(value, ofVehicle: true) is not { } pattern)
            yield break;
        yield return value.Any(char.IsAsciiDigit)
            ? pattern
            : new Regex($@"(?<![A-Za-z0-9]){new string(value.Where(char.IsAsciiLetter).ToArray()).ToUpperInvariant()}(?![A-Za-z0-9])",
                RegexOptions.CultureInvariant, Timeout);
    }

    /// <summary>
    /// A plate that <see cref="VehicleNumberPatterns"/> cannot look for everywhere, since it is also a word (HOPE) or too short ("4U2"): in
    /// any case, where the text says that it is a plate ("plate number hope", "TX L/P 4U2", "TXLP 4U2"), within three words before it. One of letters
    /// alone also in capitals with a space or a hyphen in it ("BIG DOG"). Nothing for a plate of fewer than
    /// <see cref="VehicleNumbers.MinimumPlateMatchLength"/> characters, or for any other number.
    /// </summary>
    private static IEnumerable<Regex> NamedPlatePatterns(string value)
    {
        var chars = value.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray();
        if (chars.Length < VehicleNumbers.MinimumPlateMatchLength || (chars.Length >= 4 && chars.Any(char.IsAsciiDigit)))
            yield break;
        var said = $@"(?<=(?<![\p{{L}}\p{{N}}])(?:plates?|tags?|licen[sc]e|lic|(?:{AnyState})?l[./]?pn?|registration|reg)(?:[^\p{{L}}\p{{N}}]+[\p{{L}}\p{{N}}]+){{0,3}}[^\p{{L}}\p{{N}}]+)";
        yield return new Regex($@"{said}{string.Join($"{Separator}*", chars)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (chars.Length >= 4)
            yield return new Regex($@"(?<![A-Za-z0-9]){string.Join($"{Separator}?", chars)}(?![A-Za-z0-9])", RegexOptions.CultureInvariant, Timeout);
    }

    /// <summary>
    /// The card numbers in a run of digits: from every start at the run's start or after a separator, the longest 13 to
    /// 19 digits passing the Luhn check that end at the run's end or before a separator. Every start is tried, so a card
    /// written next to its security code or expiry ("4111 1111 1111 1111 123"), or after another number that happens to
    /// pass the check with part of it, is still found whole; overlapping finds are merged, withholding more, not less.
    /// </summary>
    private static IEnumerable<(int Start, int Length)> CardSpans(Match run)
    {
        // Read once: each read of it copies the whole run.
        var text = run.Value;
        var positions = new List<int>();
        for (var i = 0; i < text.Length; i++)
            if (char.IsAsciiDigit(text[i]))
                positions.Add(i);
        var digits = positions.Select(i => text[i] - '0').ToArray();
        bool CanStart(int d) => d == 0 || positions[d] - positions[d - 1] > 1;
        bool CanEnd(int d) => d == digits.Length - 1 || positions[d + 1] - positions[d] > 1;
        // A spaced dash can stand between any two groups of a card ("4111 1111 1111 \u2013 1111"), and between two numbers: "2026-00001234 \u2013 2230",
        // "512-555-0147 \u2013 512-555-0148". With one in it, it is no card where it begins with a zero, a one or a year, as no bank's card does, or where a
        // group before the last has fewer than four digits. Counted up to each digit: the spaced dashes, and the short groups that end before it.
        var (spacedDashes, shortGroups, group) = (new int[digits.Length], new int[digits.Length], 0);
        for (var d = 1; d < digits.Length; d++)
        {
            (spacedDashes[d], shortGroups[d]) = (spacedDashes[d - 1] + (positions[d] - positions[d - 1] > 3 ? 1 : 0), shortGroups[d - 1]);
            if (!CanStart(d))
                continue;
            if (d - group < 4)
                shortGroups[d]++;
            group = d;
        }
        bool IsTwoNumbers(int from, int to) =>
            spacedDashes[to] > spacedDashes[from] &&
            (digits[from] <= 1 || (digits[from] == 2 && digits[from + 1] == 0) || shortGroups[to] > shortGroups[from]);

        for (var first = 0; first < digits.Length; first++)
        {
            if (!CanStart(first))
                continue;
            for (var count = Math.Min(19, digits.Length - first); count >= 13; count--)
            {
                var last = first + count - 1;
                if (!CanEnd(last) || IsTwoNumbers(first, last) || !PassesLuhn(digits.AsSpan(first, count)))
                    continue;
                yield return (run.Index + positions[first], positions[last] - positions[first] + 1);
                break;
            }
        }
    }

    private static bool PassesLuhn(ReadOnlySpan<int> digits)
    {
        if (digits.Length is < 13 or > 19)
            return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
        }
        return sum % 10 == 0;
    }
}
