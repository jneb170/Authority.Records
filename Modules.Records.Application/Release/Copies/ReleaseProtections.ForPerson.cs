using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Release.Copies;

// What is withheld from a paper that is about one named person and goes to somebody who is not a criminal justice agency (roadmap 1.20 PR 7c-2): the copy of a
// sealed record under an inspection order. A release copy decides itself whom it protects, on one report, and refuses the report of a juvenile who was arrested. This
// paper is about such a juvenile, over all the records on an order, so whom it protects is decided before (CourtOrderPrivateCopyPeople) and only what
// finds them in a text is shared.
internal sealed partial class ReleaseProtections
{
    /// <summary>Somebody on the records and everything that is recorded of them, on their name records and in every copy a record made.</summary>
    /// <param name="Names">Each name they are written by, with whether it is a business's (<see cref="NameTypes"/>).</param>
    /// <param name="Shown">
    /// What stands in a text in the place of their name: a victim's pseudonym, or what the paper calls them; null for somebody of whom nothing is said.
    /// </param>
    public sealed record PersonFacts(
        IReadOnlyList<(string? NameType, string? Last, string? First, string? Middle)> Names, IReadOnlyList<DateTime?> Births, IReadOnlyList<string?> Phones,
        IReadOnlyList<string> Addresses, IReadOnlyList<Guid> LocationIds, string? Shown = null)
    {
        /// <summary>
        /// What their name records said before (roadmap 1.29, D17): withheld where a text has it, and no part of <see cref="CanBe"/>, of <see cref="HasNameOf"/> or of an age.
        /// </summary>
        public EarlierDetails Before { get; init; } = EarlierDetails.None;

        /// <summary>These with the dates of birth, the telephone numbers and the addresses of before, for the texts alone.</summary>
        public PersonFacts WithDetailsBefore() => this with
        {
            Births = [.. Births, .. Before.Births], Phones = [.. Phones, .. Before.Phones], Addresses = [.. Addresses, .. Before.Addresses],
            LocationIds = [.. LocationIds, .. Before.LocationIds],
        };

        /// <summary>These with what else is known of the same person.</summary>
        public PersonFacts And(PersonFacts more) => this with
        {
            Names = [.. Names, .. more.Names], Births = [.. Births, .. more.Births], Phones = [.. Phones, .. more.Phones], Addresses = [.. Addresses, .. more.Addresses],
            LocationIds = [.. LocationIds, .. more.LocationIds],
        };

        /// <summary>True when the two share a name and no date of birth tells them apart. A first name or a date of birth that one of them lacks tells nothing.</summary>
        public bool CanBe(PersonFacts other) => ByName(this).CanBe(ByName(other));

        /// <summary>Whether they have a first and last name of <paramref name="other"/>'s, whoever they are: a text that has it names both.</summary>
        public bool HasNameOf(PersonFacts other) => Names.Any(a => other.Names.Any(b =>
            Key(a.Last) is { Length: > 0 } last && last == Key(b.Last) && Key(a.First) is { Length: > 0 } first && first == Key(b.First)));

        private static string Key(string? value) => PrintPseudonyms.NameKey(FoldAccents(value) ?? string.Empty);
    }

    private static NamedPerson ByName(PersonFacts facts) => new([.. Spelled(facts).Select(n => (n.Last, n.First, n.Middle))], facts.Births);

    // Of those who are named: a paper that gives nothing but their role and their name withholds the rest wherever it is typed.
    private readonly List<ProtectedTerm> _termsOfNamed = [];

    /// <param name="withheld">Whose name is withheld, with everything else that is recorded of them.</param>
    /// <param name="named">
    /// Whose name stays, and nothing else. A word of it that is a withheld name's too stays only for whoever the paper gives by name beside its texts, as on a release copy:
    /// "Petra Harbinger struck [Victim]" would tell that the victim is a Harbinger.
    /// </param>
    /// <param name="person">Whom the paper is about: their name, birth, telephone number and address stay.</param>
    /// <param name="officers">The officers whom the paper can name.</param>
    /// <param name="numbers">Every number that is withheld, whosever it is.</param>
    public static async Task<ReleaseProtections> ForPersonAsync(
        IApplicationDbContext db, IReadOnlyCollection<PersonFacts> withheld, IReadOnlyCollection<(PersonFacts Facts, bool IsGiven)> named, PersonFacts person,
        IEnumerable<string> officers, IEnumerable<(string Value, ReleaseSpanKind Kind)> numbers, CancellationToken cancellationToken)
    {
        var result = new ReleaseProtections();

        // A word that somebody else has too is withheld with nothing in its place, whoever that is: nobody reads a text again to tell the two apart here.
        var hidden = withheld.Select(ByName).ToList();
        result.AddOthers([ByName(person), .. named.Where(n => n.IsGiven).Select(n => ByName(n.Facts))], result._wordsOfFormer, hidden);
        var notGiven = named.Where(n => !n.IsGiven).Select(n => ByName(n.Facts)).ToList();
        result.AddOthers(notGiven, result._wordsOfFormer, alsoWithheld: notGiven);
        result.AddOfficers(officers.Where(name => !string.IsNullOrWhiteSpace(name)).SelectMany(Spelled).Distinct(), result._wordsOfFormer);

        var homes = new Dictionary<Guid, List<PersonFacts>>();
        void LivesAt(PersonFacts facts)
        {
            foreach (var location in facts.LocationIds.Distinct())
                (homes.TryGetValue(location, out var there) ? there : homes[location] = []).Add(facts);
        }
        foreach (var known in withheld)
        {
            var facts = known.WithDetailsBefore();
            foreach (var (nameType, last, first, middle) in Spelled(facts))
            {
                result.AddPersonTerms(nameType, last, first, middle, facts.Shown);
                if (nameType != NameTypes.Business)
                    result.AddWholeNames(last, first, facts.Shown);
            }
            // The names they had before. One that the person the paper is about has can be there only by mistake, and their own name stays.
            var former = facts with { Names = [.. facts.Before.Names.Select(n => (facts.Names.FirstOrDefault().NameType, n.Last, n.First, n.Middle))] };
            var beside = former.Names.Count == 0 ? [] : withheld.Where(other => !ReferenceEquals(other, known)).Select(other => WordsOf(ByName(other))).ToList();
            foreach (var (nameType, last, first, middle) in Spelled(former with { Names = [.. former.Names.Where(n => !(former with { Names = [n] }).HasNameOf(person))] }))
            {
                var name = new EarlierName(last, first, middle);
                result.AddFormerNames(nameType, [name], beside);
                if (nameType != NameTypes.Business && name.Parts is { Last: { } surname } parts)
                    result.AddWholeNames(surname, parts.First, pseudonym: null, term => AsFormer(term, beside));
            }
            foreach (var birth in facts.Births.Distinct())
                result.AddBirth(birth, under: null);
            foreach (var phone in facts.Phones.Distinct())
                result.AddPhone(phone, under: null);
            foreach (var line in facts.Addresses.SelectMany(AddressLines.Of).SelectMany(Spelled).Distinct())
            {
                result.AddTerms([line], null);
                result._protectedStreetLines[PrintPseudonyms.NormaliseStreet(line)] = null;
            }
            // The place itself, whatever its text: a home with no words that find it has no line below.
            foreach (var location in facts.LocationIds)
                result._protectedAddressIds[location] = null;
            LivesAt(facts);
        }

        // The rest of what is recorded of those who are named goes on a list of its own, which a place is not compared with.
        var rest = new ReleaseProtections();
        foreach (var facts in named.Select(n => n.Facts.WithDetailsBefore()))
        {
            foreach (var birth in facts.Births.Distinct())
                rest.AddBirth(birth, under: null);
            foreach (var phone in facts.Phones.Distinct())
                rest.AddPhone(phone, under: null);
            rest.AddTerms(facts.Addresses.SelectMany(AddressLines.Of).SelectMany(Spelled).Distinct(), null);
            LivesAt(facts);
        }
        foreach (var (location, line) in await ReleaseDecideReads.StreetLinesAsync(db, db.Access, homes.Keys.ToList(), cancellationToken))
            if (result._protectedAddressIds.ContainsKey(location))
            {
                result.AddTerms(Spelled(line), null);
                foreach (var spelled in Spelled(line))
                    result._protectedStreetLines[PrintPseudonyms.NormaliseStreet(spelled)] = null;
            }
            else
                rest.AddTerms(Spelled(line), null);
        result._termsOfNamed.AddRange(rest.TermsButNames);

        foreach (var (value, kind) in numbers)
            result.AddIdentifier(value, kind);
        return result;
    }

    /// <summary>
    /// Forms of a name that are found whole and never by a word of theirs: "Mc Hollow" and "O Hollow" of McHollow and O'Hollow, whose second word is mostly something else,
    /// and "Wrenna Lee" of Wrenna Lee Garza, whose first last name is too short to be looked for alone.
    /// </summary>
    /// <param name="former"><inheritdoc cref="AddPersonTerms" path="/param[@name='former']"/></param>
    private void AddWholeNames(string? last, string? first, string? pseudonym, Func<ProtectedTerm, ProtectedTerm>? former = null)
    {
        var typed = ReleaseSpanFinder.FoldApostrophes((last ?? string.Empty).Trim());
        var apart = SplitSurname.Match(typed) is { Success: true } split ? $"{split.Groups[1].Value} {split.Groups[2].Value}" : null;
        var shortOnes = PrintPseudonyms.AllWordsWithin(typed).Where(word => word.Length < 4).Select(word => Full(first, null, word));
        var splits = TypedApart(typed).ToList();
        // And "O'Hollow" of OHollow, whose first part is a letter.
        string?[] aparts = [apart, .. splits.Select(parts => string.Join(' ', parts)), .. splits.Where(parts => parts[0].Length == 1).Select(parts => string.Join('\'', parts))];
        var whole = TermsOf([.. aparts, .. aparts.Select(a => Full(first, null, a)), .. shortOnes], pseudonym, under: null).ToList();
        // With a hyphen, only as it stands: a name's pattern would also look for each side of it by itself, and "De" or "La" is in every text.
        var hyphened = splits.Select(parts => string.Join('-', parts)).ToList();
        whole.AddRange(TermsOf([.. hyphened, .. hyphened.Select(h => Full(first, null, h))], pseudonym, under: null).Select(term => term with { IsExact = true }));
        if (former is not null)
            whole = [.. whole.Select(former)];
        Names.AddRange(whole);
        WholeNames.AddRange(whole);
    }

    private static readonly string[] Particles =
        ["de la", "de los", "de las", "van der", "van den", "van de", "del", "de", "di", "da", "du", "la", "le", "van", "von", "mac", "san", "fitz"];

    /// <summary>
    /// The two or more words that a last name of one word can be typed as: parted at each capital inside it ("DeHollow", "HollowTree"), and behind a particle
    /// that it begins with, whatever its capitals ("Delaholl"). They are looked for only as a whole, so a split that nobody writes takes nothing out of a text.
    /// </summary>
    private static IEnumerable<string[]> TypedApart(string last)
    {
        if (!last.All(char.IsLetter))
            yield break;
        var at = Enumerable.Range(1, Math.Max(0, last.Length - 2))
            .Where(i => char.IsUpper(last[i]) && char.IsLower(last[i + 1]) && (i == 1 || char.IsLower(last[i - 1]))).Prepend(0).Append(last.Length).ToList();
        if (at.Count > 2)
            yield return at.Zip(at.Skip(1), (from, to) => last[from..to]).ToArray();
        foreach (var particle in Particles)
        {
            var joined = particle.Replace(" ", string.Empty);
            if (last.Length - joined.Length >= 3 && last.StartsWith(joined, StringComparison.OrdinalIgnoreCase))
                yield return [.. particle.Split(' '), last[joined.Length..]];
        }
    }

    // "MacDonald" by its capital: a Mack or a Macy has no second word.
    private static readonly System.Text.RegularExpressions.Regex SplitSurname =
        new(@"^(Mc|MC|mc|Mac(?=\p{Lu})|[OoDdLl](?='))'?(\p{L}{3,})$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    /// <summary>
    /// The names in the text that are a protected person's. In its plain stretches (<see cref="ReleaseElement.PlainStretches"/>) no word that is only part of
    /// a name; and where a text has any, whole names are looked for between its commas, since "205 S Carroll, Denton, TX" does not name Carroll Denton.
    /// </summary>
    public ReleaseNameFinds NamesIn(string text, StateProfile state, IReadOnlyList<(int Start, int End)> plain)
    {
        ReleaseNameFinds Find(string part, IEnumerable<ProtectedTerm> terms) => ReleaseSpanFinder.FindNames(part, state, terms, NamesOfOthers, IsProtectedWord);
        var names = Find(text, plain.Count == 0 ? Names : NameWords);
        if (plain.Count > 0)
        {
            names = names.Where(span => !plain.Any(p => p.Start <= span.Start && span.End <= p.End));
            var at = 0;
            foreach (var part in text.Split(','))
            {
                names = names.With(Find(part, WholeNames).Where(_ => true, by: at));
                at += part.Length + 1;
            }
        }
        return names.Settled();
    }

    /// <summary>
    /// What a paper about one person withholds of a text whatever anybody marked in it (<see cref="ForPersonAsync"/>), in order and apart from each other. A word of
    /// a withheld name stays only inside the whole name of the person, of somebody who is named or of an officer.
    /// </summary>
    /// <param name="plain">The stretches of a place that are its street or its city; none in a text that somebody wrote.</param>
    public IReadOnlyList<ReleaseSpan> WithheldIn(string text, StateProfile state, IReadOnlyList<(int Start, int End)>? plain = null)
    {
        var names = NamesIn(text, state, plain ?? []);
        var spans = names.Theirs.Concat(names.Shared).Concat(ReleaseSpanFinder.Find(text, state, plain is null ? TermsButNames.Concat(_termsOfNamed) : TermsButNames, Identifiers));
        // "Nunez" for Núñez, and the other way round: the two texts are of one length, so what is found in one is at the same place in the other.
        return ReleaseSpanFinder.Merge(FoldAccents(text) is var folded && folded != text ? spans.Concat(WithheldIn(folded, state, plain)) : spans);
    }

    /// <summary>Whether a typed address is that of somebody whose name is withheld.</summary>
    public bool IsProtectedAddress(string? address) =>
        AddressLines.Of(address).SelectMany(Spelled).Any(line => _protectedStreetLines.ContainsKey(PrintPseudonyms.NormaliseStreet(line)));

    /// <summary>
    /// Whether somebody was certainly of <paramref name="age"/> or older on every one of <paramref name="on"/>, by every date of birth there is, or by an estimate
    /// where there is none. No date of birth and no estimate that settles it is no.
    /// </summary>
    public static bool WasOfAge(IReadOnlyCollection<DateTime?> births, IReadOnlyCollection<DateTime?> on, int? estimatedLow, int? estimatedHigh, int age) =>
        AgeStatus(births, on, estimatedLow, estimatedHigh, age) == Age.Over;

    /// <summary>Whether every record of it says that it is a business (<see cref="IsBusiness"/>).</summary>
    public static bool IsBusinessOnly(string? copiedType, ReleaseDecideReads.NameFacts? name) => IsBusiness(copiedType, name);

    /// <summary>
    /// A value with each accented letter as the plain one, letter for letter, so that a place in the one is the same place in the other: "Dang" for Đặng, "Sorensen" for
    /// Sørensen. Null stays null. An accent that is typed as a character of its own stays, and so does a letter that is written as two without it (æ, ß).
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    internal static string? FoldAccents(string? value)
    {
        return value is null || value.All(char.IsAscii) ? value : string.Create(value.Length, value, static (plain, typed) =>
        {
            for (var i = 0; i < typed.Length; i++)
                plain[i] = Plain(typed[i]);
        });

        static char Plain(char c)
        {
            if (char.IsAscii(c) || char.IsSurrogate(c))
                return c;
            // A stroke through a letter is no accent to Unicode, and nobody types it who has not got the key.
            if (Struck.IndexOf(c) is >= 0 and var struck)
                return Unstruck[struck];
            var parts = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
            return parts.Length > 1 && parts.Skip(1).All(mark => char.GetUnicodeCategory(mark) == System.Globalization.UnicodeCategory.NonSpacingMark) ? parts[0] : c;
        }
    }

    private const string Struck = "\u0110\u0111\u00D0\u00F0\u00D8\u00F8\u0141\u0142\u0126\u0127\u0166\u0167\u0131";
    private const string Unstruck = "DdDdOoLlHhTti";

    /// <summary>A value as recorded and, where it has accents, without them.</summary>
    private static IEnumerable<string> Spelled(string value) => new[] { value, FoldAccents(value) }.Distinct();

    /// <summary>
    /// The names as recorded and, where they have accents, without them; each with its last name also in one word, "OHollow" and "Delacruz". None of nobody
    /// (<see cref="IsNobodys"/>).
    /// </summary>
    private static IEnumerable<(string? NameType, string? Last, string? First, string? Middle)> Spelled(PersonFacts facts) =>
        facts.Names.Where(n => !IsNobodys(n.Last, n.First, n.Middle))
            .SelectMany(n => new[] { n, n with { Last = FoldAccents(n.Last), First = FoldAccents(n.First), Middle = FoldAccents(n.Middle) } })
            .SelectMany(n => n.NameType == NameTypes.Business ? [n] : new[] { n, n with { Last = InOneWord(n.Last) } }).Distinct();

    /// <summary>A last name without the spaces, the hyphens and the apostrophes in it.</summary>
    internal static string? InOneWord(string? last) =>
        string.IsNullOrWhiteSpace(last) || last.All(char.IsLetterOrDigit) ? last : string.Concat(last.Where(char.IsLetterOrDigit)) is { Length: > 0 } joined ? joined : last;

    /// <summary>
    /// What stands in the place of a name nobody knows ("Unknown Suspect", "Baby Boy"): it names nobody, and each of its words stands in every other text. One word is that
    /// only where it says that the name is not known, since a Boy or a Child can be somebody.
    /// </summary>
    private static bool IsNobodys(string? last, string? first, string? middle)
    {
        var words = new[] { last, first, middle }.SelectMany(PrintPseudonyms.Words).ToList();
        return words.Count > 0 && words.All(w => w == "SUSPECT" || PrintPseudonyms.PlaceholderWords.Contains(w))
            && (words.Count > 1 || words[0] is "UNKNOWN" or "UNIDENTIFIED" or "SUSPECT");
    }
}
