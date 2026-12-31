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
        IReadOnlyList<string> Addresses, IReadOnlyList<Guid> LocationIds, string? Shown = null);

    // Of those who are named: a paper that gives nothing but their role and their name withholds the rest wherever it is typed.
    private readonly List<ProtectedTerm> _termsOfNamed = [];

    /// <param name="withheld">Whose name is withheld, with everything else that is recorded of them.</param>
    /// <param name="named">Whose name stays, and nothing else.</param>
    /// <param name="person">Whom the paper is about: their name, birth, telephone number and address stay.</param>
    /// <param name="officers">The officers whom the paper can name.</param>
    /// <param name="numbers">Every number that is withheld, whosever it is.</param>
    public static async Task<ReleaseProtections> ForPersonAsync(
        IApplicationDbContext db, IReadOnlyCollection<PersonFacts> withheld, IReadOnlyCollection<PersonFacts> named, PersonFacts person,
        IEnumerable<string> officers, IEnumerable<(string Value, ReleaseSpanKind Kind)> numbers, CancellationToken cancellationToken)
    {
        var result = new ReleaseProtections();
        static NamedPerson Of(PersonFacts facts) => new([.. facts.Names.Select(n => (n.Last, n.First, n.Middle))], facts.Births);

        // A word that somebody else has too is withheld with nothing in its place, whoever that is: nobody reads a text again to tell the two apart here.
        var hidden = withheld.Select(Of).ToList();
        result.AddOthers([Of(person), .. named.Select(Of)], result._wordsOfFormer, hidden);
        result.AddOfficers(officers.Where(name => !string.IsNullOrWhiteSpace(name)), result._wordsOfFormer);

        var homes = new Dictionary<Guid, List<PersonFacts>>();
        void LivesAt(PersonFacts facts)
        {
            foreach (var location in facts.LocationIds.Distinct())
                (homes.TryGetValue(location, out var there) ? there : homes[location] = []).Add(facts);
        }
        foreach (var facts in withheld)
        {
            foreach (var (nameType, last, first, middle) in facts.Names.Distinct())
                result.AddPersonTerms(nameType, last, first, middle, facts.Shown);
            foreach (var birth in facts.Births.Distinct())
                result.AddBirth(birth, under: null);
            foreach (var phone in facts.Phones.Distinct())
                result.AddPhone(phone, under: null);
            foreach (var line in facts.Addresses.SelectMany(AddressLines.Of).Distinct())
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
        foreach (var facts in named)
        {
            foreach (var birth in facts.Births.Distinct())
                rest.AddBirth(birth, under: null);
            foreach (var phone in facts.Phones.Distinct())
                rest.AddPhone(phone, under: null);
            rest.AddTerms(facts.Addresses.SelectMany(AddressLines.Of).Distinct(), null);
            LivesAt(facts);
        }
        foreach (var (location, line) in await ReleaseDecideReads.StreetLinesAsync(db, db.Access, homes.Keys.ToList(), cancellationToken))
            if (result._protectedAddressIds.ContainsKey(location))
            {
                result.AddTerms([line], null);
                result._protectedStreetLines[PrintPseudonyms.NormaliseStreet(line)] = null;
            }
            else
                rest.AddTerms([line], null);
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
        return ReleaseSpanFinder.Merge(names.Theirs.Concat(names.Shared)
            .Concat(ReleaseSpanFinder.Find(text, state, plain is null ? TermsButNames.Concat(_termsOfNamed) : TermsButNames, Identifiers)));
    }

    /// <summary>Whether a typed address is that of somebody whose name is withheld.</summary>
    public bool IsProtectedAddress(string? address) =>
        AddressLines.Of(address).Any(line => _protectedStreetLines.ContainsKey(PrintPseudonyms.NormaliseStreet(line)));

    /// <summary>
    /// Whether somebody was certainly of <paramref name="age"/> or older on every one of <paramref name="on"/>, by every date of birth there is, or by an estimate
    /// where there is none. No date of birth and no estimate that settles it is no.
    /// </summary>
    public static bool WasOfAge(IReadOnlyCollection<DateTime?> births, IReadOnlyCollection<DateTime?> on, int? estimatedLow, int? estimatedHigh, int age) =>
        AgeStatus(births, on, estimatedLow, estimatedHigh, age) == Age.Over;

    /// <summary>Whether every record of it says that it is a business (<see cref="IsBusiness"/>).</summary>
    public static bool IsBusinessOnly(string? copiedType, ReleaseDecideReads.NameFacts? name) => IsBusiness(copiedType, name);
}
