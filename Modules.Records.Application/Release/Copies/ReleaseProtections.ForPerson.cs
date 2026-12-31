using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Printing;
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
        foreach (var facts in withheld)
        {
            foreach (var (nameType, last, first, middle) in Spelled(facts))
                result.AddPersonTerms(nameType, last, first, middle, facts.Shown);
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
        foreach (var (facts, _) in named)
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
    /// A value with each accented letter as the plain one, letter for letter, so that a place in the one is the same place in the other. Null stays null. An accent
    /// that is typed as a character of its own stays.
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
            var parts = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
            return parts.Length > 1 && parts.Skip(1).All(mark => char.GetUnicodeCategory(mark) == System.Globalization.UnicodeCategory.NonSpacingMark) ? parts[0] : c;
        }
    }

    /// <summary>A value as recorded and, where it has accents, without them.</summary>
    private static IEnumerable<string> Spelled(string value) => new[] { value, FoldAccents(value) }.Distinct();

    /// <summary>The names as recorded and, where they have accents, without them.</summary>
    private static IEnumerable<(string? NameType, string? Last, string? First, string? Middle)> Spelled(PersonFacts facts) =>
        facts.Names.SelectMany(n => new[] { n, (n.NameType, FoldAccents(n.Last), FoldAccents(n.First), FoldAccents(n.Middle)) }).Distinct();
}
