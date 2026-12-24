using System.Globalization;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Finds the whole names of people whom nothing protects in a text that a release copy prints (roadmap 1.19, "Shared surnames"). What is found can
/// stay on the copy with a protected person's surname in it, so whatever could be anything else than that name is not found.
/// </summary>
internal static class ReleaseWholeNames
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The names in the text, in order. Where one is inside another only the longer is found: "Michael Garcia" in "John Michael Garcia" is the father, not
    /// the son. So each begins and ends behind the one before.
    /// </summary>
    /// <param name="text">The text with its apostrophes folded (<see cref="ReleaseSpanFinder.FoldApostrophes"/>).</param>
    /// <param name="others">The names, first name first.</param>
    /// <param name="isTheirs">Whether a word is part of a protected person's name.</param>
    public static List<ReleaseWholeName> Find(string text, IEnumerable<string> others, Func<string, bool> isTheirs)
    {
        var found = new List<ReleaseWholeName>();
        foreach (var name in others.Distinct(StringComparer.OrdinalIgnoreCase)
                     .SelectMany(name => Pattern(name).Matches(text).Select(m => new ReleaseWholeName(m.Index, m.Index + m.Length, name)))
                     .Where(name => IsWrittenAsName(text, name))
                     .OrderBy(name => name.Start).ThenByDescending(name => name.End))
            if (found.Count == 0 || name.End > found[^1].End)
                found.Add(name);
        found.RemoveAll(name => IsInLongerName(text, name, isTheirs));
        return found;
    }

    /// <summary>Those of <paramref name="names"/> (as <see cref="Find"/> gives them) that have a part of the stretch in them.</summary>
    public static IReadOnlyList<ReleaseWholeName> Over(List<ReleaseWholeName> names, int start, int end)
    {
        // The first that ends behind the start of the stretch: a text can hold a name ten thousand times.
        var (low, high) = (0, names.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (names[middle].End > start)
                high = middle;
            else
                low = middle + 1;
        }
        var over = new List<ReleaseWholeName>();
        for (; low < names.Count && names[low].Start < end; low++)
            over.Add(names[low]);
        return over;
    }

    /// <summary>
    /// The name as it is given, any case, on one line with nothing but spaces between its words (and the full stop of an initial or an abbreviation): "I
    /// spoke to John. Garcia left" is not his name. A figure typed onto its end is no part of it ("John Garcia2"), as in the search for a protected person's, and "12May Garcia"
    /// and "15MIN GARCIA" are a date and a time before the surname.
    /// </summary>
    private static Regex Pattern(string name)
    {
        var parts = ReleaseSpanFinder.FoldApostrophes(name).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var words = parts.Select(word => word.TrimEnd('.') is var bare && (bare.Length == 1 || bare.Length < word.Length) ? Regex.Escape(bare) + @"\.?" : Regex.Escape(word));
        return new Regex($@"(?<![\p{{L}}\p{{M}}]|\p{{L}}-){ReleaseSpanFinder.NoFigureBefore(parts[0], isKept: true)}{string.Join(@"\p{Zs}{1,3}", words)}"
            + $@"{ReleaseSpanFinder.NoFigureBehind(parts[^1], isKept: true)}(?![\p{{L}}\p{{M}}]|-\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    }

    // A preposition before a place or a month, in which "Austin Garcia" can be the city and somebody else ("in 2026Austin Garcia was struck").
    private static readonly Regex BeforePlaceOrTime = new(
        @"(?<!\p{L})(?:in|near|around|outside|from|to|toward|towards|through|at|of|for|leaving|visiting|since|until|till|by|before|after|during|last|next|this|early|late|mid|every)\s+\p{N}*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

    /// <summary>
    /// "He began to chase Garcia" does not name Chase Garcia, nor "in the van Garcia owns" Van Garcia: each word begins with a capital or none does (but for the
    /// particles of a surname). Where all or none of the letters are capitals, that tells nothing, and a name with an ordinary word in it is not told from
    /// the sentence.
    /// </summary>
    private static bool IsWrittenAsName(string text, ReleaseWholeName name)
    {
        var words = text[name.Start..name.End].Split([' ', '\u00A0', '-', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where((word, i) => char.IsLetter(word[0]) && (i == 0 || !Particles.Contains(word))).ToList();
        if (words.Select(word => char.IsUpper(word[0])).Distinct().Count() > 1)
            return false;
        if (!IsMixed(text, name) && words.Any(word => NamesThatAreWords.IsWord(word) || Particles.Contains(word)))
            return false;
        return !(words.Count > 0 && NamesThatAreWords.IsPlaceOrMonth(words[0]) && BeforePlaceOrTime.IsMatch(text[Math.Max(0, name.Start - 20)..name.Start]));
    }

    private static bool IsMixed(string text, ReleaseWholeName name) =>
        !char.IsLower(text[name.Start]) && text.AsSpan(name.Start, name.End - name.Start).ContainsAnyInRange('a', 'z');

    private const string Alias =
        @"(?:[afn]\W{0,2}k\W{0,2}a|alias|(?:also |formerly |previously |now |better |otherwise )?known as|(?:also )?goes by(?: the name(?: of)?)?|n[e\u00E9]e)";

    private static readonly Regex AliasBefore = new($@"[,;\s(\[""\u201C]*(?<!\p{{L}}){Alias}[\s.:""\u201C]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex AliasBehind = new($@"\G[,;\s(\[""\u201C\u201D]*(?<!\p{{L}}){Alias}(?!\p{{L}})[.:]?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

    /// <summary>
    /// The name can be the end or the beginning of a protected person's own, longer than the record has it: "John Garcia" in "Luis John Garcia",
    /// where Luis Garcia has no middle name on file. So it is where one of their words, or an initial, stands before or behind it, with no more
    /// between than particles ("Maria del Carmen Garcia"), words for an alias and two other names. In a text all in capitals any word before it can be a
    /// name, and none behind it but their own: "JOHN GARCIA STRUCK MARIA GARCIA".
    /// </summary>
    private static bool IsInLongerName(string text, ReleaseWholeName name, Func<string, bool> isTheirs)
    {
        var isSmall = char.IsLower(text[name.Start]);
        var isMixed = IsMixed(text, name);
        var (start, end) = (name.Start, name.End);
        while (start > 0 && char.IsNumber(text[start - 1]))
            start--;
        while (end < text.Length && char.IsNumber(text[end]))
            end++;
        // "Luis (John Garcia)": all that the brackets hold.
        if (start > 0 && end < text.Length && text[start - 1] is '(' or '[' && text[end] is ')' or ']')
            (start, end) = (start - 1, end + 1);
        var from = Math.Max(0, start - 40);
        if (AliasBefore.Match(text[from..start]) is { Success: true } before)
            start = from + before.Index;
        if (AliasBehind.Match(text, end) is { Success: true } behind)
            end = behind.Index + behind.Length;
        return Reaches(-1, start, word => isSmall || char.IsUpper(word[0])) || Reaches(1, end, word => isMixed && char.IsUpper(word[0]));

        bool Reaches(int step, int at, Func<string, bool> canBeName)
        {
            for (var (names, any, isBehindWord) = (0, false, false); NextWord(text, at, step, any) is var (word, next, hasStop, isFigured); any = true)
            {
                if (word.Length == 1)
                {
                    // "JOHN GARCIA A 35 YEAR OLD MALE" and "I saw John Garcia I then left" are no initials, unless one of their words is next.
                    if (step > 0 && !hasStop && !isBehindWord && word is "A" or "I")
                    {
                        (at, isBehindWord) = (next, true);
                        continue;
                    }
                    // "Garcia y Lopez".
                    if (isSmall || hasStop || char.IsUpper(word[0]))
                        return true;
                }
                // "Maria's Uncle John Garcia"; "Maria Garcia Lopez's car" is one name.
                var isPossessive = word.EndsWith("'s", StringComparison.OrdinalIgnoreCase);
                var isAbbreviated = hasStop && AbbreviatedParticles.Contains(word);
                if (step < 0 && (isPossessive || (hasStop && !isAbbreviated)))
                    return false;
                if (isTheirs(isPossessive ? word[..^2] : word))
                    return true;
                // A figure parts them where it is typed onto any other word: "Suspect1 John Garcia", "John Garcia 35yo".
                if (isBehindWord || isFigured || (hasStop && !isAbbreviated) || (!Particles.Contains(word) && (!canBeName(word) || ++names > 2)))
                    return false;
                at = step > 0 && hasStop ? next + 1 : next;
            }
            return false;
        }
    }

    /// <summary>
    /// The word next to a place in the text, before it or behind it, whatever joins the two: spaces, one line break, a hyphen or dash of any kind, a slash,
    /// quotation marks, a character nobody sees. Null where something parts them: a figure by itself, a comma or another mark that ends a clause, an empty line, the
    /// dash or star of a list's next line, a label or a code ("S1", "W/M"). Brackets join past the first word, and before that where they hold a word by itself ("Garcia (Lopez)", "Luis
    /// (JJ) John Garcia"). A full stop behind the word is told, and a figure typed onto the near end of it ("Luis2 John Garcia").
    /// </summary>
    private static (string Word, int Next, bool HasStop, bool IsFigured)? NextWord(string text, int at, int step, bool withBrackets)
    {
        bool Has(int i) => step > 0 ? i < text.Length : i > 0;
        char At(int i) => step > 0 ? text[i] : text[i - 1];
        static bool IsOfWord(char c) => char.IsLetter(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
        var (from, breaks, hasStop, hasDash, isFigured) = (at, 0, false, false, false);
        for (; Has(at) && !IsOfWord(At(at)); at += step)
        {
            var c = At(at);
            if (char.IsDigit(c))
            {
                while (Has(at + step) && char.IsDigit(At(at + step)))
                    at += step;
                if (!Has(at + step) || !IsOfWord(At(at + step)))
                    return null;
                isFigured = true;
                continue;
            }
            var isDash = char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation || c is '\u2212' or '*' or '\u2022' or '\u00B7';
            if (c == '\n')
            {
                // Backwards the dash of the line comes first.
                if (++breaks > 1 || (step < 0 && hasDash))
                    return null;
            }
            else if (isDash)
            {
                if (step > 0 && breaks > 0)
                    return null;
                hasDash = true;
            }
            else if (c == '.' && step < 0)
                hasStop = true;
            else if (c is '(' or '[')
            {
                if (!withBrackets && (step < 0 || !HoldsOneWord(text, at)))
                    return null;
            }
            // "Garcia's car".
            else if (c == '\'' && step > 0 && at == from)
                return null;
            else if (c is ',' or ';' or ':' or '!' or '?' or '&' or '+' or '=' or '|' or '.' or '\u2026')
                return null;
        }
        var end = at;
        while (Has(at) && (IsOfWord(At(at)) || At(at) is '\'' or '-'))
            at += step;
        var word = (step > 0 ? text[end..at] : text[at..end]).Trim('\'', '-');
        // A figure typed onto a whole word makes no label of it: "Lopez2", "12/01/26Luis".
        if (word.Length == 1 && (isFigured || (Has(at) && (char.IsDigit(At(at)) || At(at) == '/'))))
            return null;
        return word.Length == 0 ? null : (word, at, hasStop || (step > 0 && Has(at) && At(at) == '.'), isFigured);
    }

    private static bool HoldsOneWord(string text, int bracket)
    {
        var close = text.AsSpan(bracket + 1).IndexOfAny(')', ']');
        // "John Garcia (S)" is the suspect.
        return close is > 0 and <= 40 && text.AsSpan(bracket + 1, close).Trim() is { Length: > 1 } held && !held.ContainsAny(' ', '\n', '\t');
    }

    // Small words inside a name, or between two of the same person's.
    private static readonly HashSet<string> Particles = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "del", "della", "la", "las", "le", "los", "el", "al", "da", "das", "do", "dos", "di", "du", "y", "e", "van", "von", "vander", "den", "der", "ter",
        "ten", "san", "santa", "santo", "st", "ste", "sta", "sto", "bin", "binti", "ibn", "abu", "mc", "mac",
        "aka", "alias", "nee", "n\u00E9e",
    };

    private static readonly HashSet<string> AbbreviatedParticles = new(StringComparer.OrdinalIgnoreCase) { "st", "ste", "sta", "sto" };
}

/// <summary>Names that are also something else in a sentence, for a text whose capitals do not tell which.</summary>
internal static class NamesThatAreWords
{
    /// <summary>A word that can stand before or behind a surname and not be a name: "HE BEGAN TO CHASE GARCIA", "WILL GARCIA CALL", "MARIA WHITE FEMALE".</summary>
    public static bool IsWord(string name) => Words.Contains(name);

    /// <summary>"In Austin Garcia was struck", "in May Garcia moved out".</summary>
    public static bool IsPlaceOrMonth(string name) => PlacesAndMonths.Contains(name);

    private static readonly HashSet<string> Words = new((
        // Verbs.
        "bill bob buck carry carrie case cash chance chase chip clay cole cook curt don dot drew frank gene grace grant guard harry hope hunt jack jimmy josh kit " +
        "lance love mark may miles nick pat patrick peg pierce price push rich rip rob rush seek skip sue stew stone tag tip trace trip tuck wade ward will wish " +
        "faith joy trust honor guy barb pierre park spring fall snow rain spike blaze " +
        // Titles and what somebody is or does.
        "angel baby baker bishop boss boy buddy butler captain carpenter carter chief child christian cooper cop deacon dean doc doctor duke earl earnest " +
        "ernest farmer fisher forester gunner hunter judge junior justice king knight lady major male marshal marshall mason mayor mister noble officer page parker " +
        "pope porter prince princess queen sargent sawyer sergeant sexton shepherd sheriff sister smith son sonny squire tailor taylor tanner tucker turner tyler usher " +
        "victor walker warden weaver woman young youngblood " +
        // Descriptions.
        "big black blue brown gay good goode gray grey green happy hardy high little long low merry misty new old quick red round sandy sharp short small " +
        "stormy strong stout sunny swift true white wise best early late moody rocky dusty lucky sly olive amber ginger hazel violet " +
        // Things, places and times.
        "ash banks bell berry birch branch bridge bridges brook brooks bush church cliff colt court crystal daisy dale dawn day days fern field fields ford forest " +
        "forrest fox frost gates glen hall hand hart head heath heather hill hills holly house iris ivy jade lake lamb lane law lawn lily lodge max mercedes " +
        "moon noon ocean opal pearl penny pond pool power powers ray reed ridge river rivers robin rock rose ruby sage star street sky storm summer summers " +
        "temple tower trinity wall walls way weeks wells west north south east winter winters wolf wood woods wren autumn april august june march january " +
        "monday tuesday wednesday thursday friday saturday sunday art aspen bay beach bliss charity destiny harmony liberty melody mercy patience prudence serenity")
        .Split(' '), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> PlacesAndMonths = new((
        "january february march april may june july august september october november december summer autumn winter spring " +
        "austin dallas houston tyler denton allen irving bryan marshall henderson katy temple laredo abilene arlington garland frisco plano mckinney lewis lewisville " +
        "aubrey celina anna melissa howe sherman denison wylie sachse rowlett forney terrell ennis italy paris london orlando phoenix savannah charlotte madison jackson " +
        "lincoln cleveland brooklyn victoria carolina virginia georgia dakota montana nevada arizona florida indiana louisiana india china kenya chelsea sydney florence " +
        "sienna siena vienna boston memphis reno troy holland israel jordan chad trenton camden kingston chester lancaster windsor devon milan milano verona roma rome " +
        "geneva odessa helena augusta aurora santiago diego francisco antonio angelo marcos worth christi america asia africa alexandria athens berlin bristol " +
        "cairo carson dayton easton everett fairfax fargo galveston hampton hudson kent logan macon mesa nashville norman raleigh salem trent valencia waco cody")
        .Split(' '), StringComparer.OrdinalIgnoreCase);
}
