using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Nicknames;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// The arrests and citations that were made of somebody else by mistake and then corrected to a victim who has a pseudonym (roadmap 1.19, "Follow-up:
/// an arrest corrected to the victim"). Correcting the name leaves the record's own copy of the person as it was, so the copy is still the other
/// person's: taken for one of the victim's names, it would show that person as the victim.
/// <para>
/// The copy can as well be of the victim under a former name, made from a second record of theirs that nobody has merged. So it counts as somebody
/// else's only where the report has that person besides the victim, and everything the records know tells the two apart (<see cref="IsKnownApart"/>). In
/// every other case it stays the victim's, and is withheld (fails closed).
/// </para>
/// </summary>
internal sealed class CorrectedCopies
{
    private static readonly CorrectedCopies None = new(new Dictionary<Guid, ReleaseDecideReads.NameFacts>(), new Dictionary<Guid, Guid>(), NicknameTable.Empty);

    private readonly IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> _sources;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly NicknameTable _nicknames;

    private CorrectedCopies(
        IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> sources, IReadOnlyDictionary<Guid, Guid> survivorOf, NicknameTable nicknames)
    {
        _sources = sources;
        _survivorOf = survivorOf;
        _nicknames = nicknames;
    }

    /// <summary>What is known of a person apart from the copies that are asked about.</summary>
    public sealed record Known(
        IReadOnlyCollection<(string? Last, string? First, string? Middle)> Names, IReadOnlyCollection<DateTime?> Births,
        IReadOnlyCollection<string> Numbers, bool IsUnidentified);

    /// <summary>A protected person on the report, and the arrests and citations that name them, whose copies are asked about.</summary>
    /// <param name="Known">What their name record and the report's entries say of them, without <paramref name="Records"/>.</param>
    public sealed record ProtectedPerson(Guid Person, Known Known, IReadOnlyCollection<(Guid Id, ReleaseDecideReads.SnapshotFacts Copy)> Records);

    /// <summary>Whom a copy is of when it is not of the person its record names.</summary>
    /// <param name="LeftToVictim">
    /// The copy without what the other person's own record has too, their date of birth and phones. Whatever else it has can have been typed for the victim
    /// before the record was corrected, so it is withheld as theirs. Its addresses always are.
    /// </param>
    public sealed record SomebodyElse(Guid Person, ReleaseDecideReads.SnapshotFacts LeftToVictim);

    /// <summary>Reads whom the copies of <paramref name="records"/> were made from, where the record names another person now. Reads nothing where none does.</summary>
    public static async Task<CorrectedCopies> LoadAsync(
        IApplicationDbContext db, Guid jurisdictionId, IEnumerable<(Guid? NameId, ReleaseDecideReads.SnapshotFacts? Copy)> records,
        CancellationToken cancellationToken)
    {
        var moved = records.Where(r => r.NameId is not null && r.Copy?.SourceNameId is { } source && source != r.NameId).Select(r => r.Copy!).ToList();
        if (moved.Count == 0)
            return None;
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, db.Access, moved.Select(c => c.SourceNameId!.Value).Distinct().ToList(), cancellationToken);
        var nicknames = await NicknameLookup.LoadForAsync(
            db, jurisdictionId, names.Values.SelectMany(NamesOf).Concat(moved.Select(NameOf)).SelectMany(GivenWords), cancellationToken);
        return new CorrectedCopies(names, survivorOf, nicknames);
    }

    /// <summary>True where no arrest or citation was asked about that names another person than its copy was made from.</summary>
    public bool IsEmpty => _sources.Count == 0;

    /// <summary>The arrests and citations of <paramref name="people"/> whose copy is of somebody else, and of whom.</summary>
    /// <param name="people">Everybody on the report who is protected: a copy that can be of any of them is left as it was.</param>
    /// <param name="person">The person a name record stands for, through its merges.</param>
    /// <param name="onReport">Everybody the report has by an entry or a record of their own that stands.</param>
    public IReadOnlyDictionary<Guid, SomebodyElse> OfOthers(IReadOnlyCollection<ProtectedPerson> people, Func<Guid, Guid> person, IReadOnlySet<Guid> onReport)
    {
        var others = new Dictionary<Guid, Guid>();
        if (IsEmpty)
            return new Dictionary<Guid, SomebodyElse>();
        foreach (var (victim, _, records) in people)
            foreach (var (id, copy) in records)
                if (copy.SourceNameId is { } source && person(_survivorOf.GetValueOrDefault(source, source)) is var other && other != victim && onReport.Contains(other))
                    others[id] = other;

        // A copy that turns out to be a victim's tells more of the victim, which another copy may share: again until nothing changes.
        for (var before = -1; before != others.Count;)
        {
            before = others.Count;
            var now = people.Select(p => (p.Person, p.Known.IsUnidentified, Facts: FactsOf(p.Known, p.Records.Where(r => !others.ContainsKey(r.Id)).Select(r => r.Copy).ToList()))).ToList();
            foreach (var (victim, _, records) in people)
                foreach (var (id, copy) in records)
                    if (others.TryGetValue(id, out var other) && !(IsKnownApart(now.Single(p => p.Person == victim), copy)
                            && now.All(p => p.Person == victim || p.Person == other || !ShareAnything(p.Facts, FactsOf(copy)))))
                        others.Remove(id);
        }
        return people.SelectMany(p => p.Records).Where(r => others.ContainsKey(r.Id))
            .ToDictionary(r => r.Id, r => new SomebodyElse(others[r.Id], LeftToVictim(r.Copy)));
    }

    private ReleaseDecideReads.SnapshotFacts LeftToVictim(ReleaseDecideReads.SnapshotFacts copy)
    {
        var other = SourceOf(copy)!;
        var phones = other.Phones.Select(MatchNormalizer.Phone).ToHashSet(StringComparer.Ordinal);
        return copy with
        {
            DateOfBirth = copy.DateOfBirth is { } born && BirthsOf(other).Contains(born.Date) ? null : copy.DateOfBirth,
            Phones = copy.Phones.Where(p => !phones.Contains(MatchNormalizer.Phone(p))).ToList(),
        };
    }

    /// <summary>
    /// True when nothing leaves it open that the copy is of the victim. It names the person it was made from as their own record does; both records are
    /// of identified people whose given names and dates of birth are known; and the two share nothing (<see cref="ShareAnything"/>).
    /// </summary>
    private bool IsKnownApart((Guid Person, bool IsUnidentified, Facts Facts) victim, ReleaseDecideReads.SnapshotFacts copy)
    {
        if (SourceOf(copy) is not { } other || victim.IsUnidentified || other.IsUnidentified || copy.NameType == NameTypes.Business || other.NameType == NameTypes.Business)
            return false;
        // Typed over since, or the record was renamed: nobody can say whose name it is.
        if (string.IsNullOrWhiteSpace(copy.FirstName) || !NamesOf(other).Any(n => Key(n.Last) == Key(copy.LastOrBusinessName) && Key(n.First) == Key(copy.FirstName)))
            return false;
        var facts = FactsOf(copy);
        return victim.Facts.Given.Count > 0 && facts.Given.Count > 0 && victim.Facts.Births.Count > 0 && BirthsOf(other).Any() && !ShareAnything(victim.Facts, facts);
    }

    /// <summary>
    /// True when anything known of two people can be of one: a given name of the one is, sounds like, begins or is short for a given name of the other,
    /// or is their surname; a date of birth is the same but for a slip of the keys; or a number is. The surnames decide nothing: people with the
    /// same one can be husband and wife, and one person can have had two.
    /// </summary>
    private bool ShareAnything(Facts one, Facts other) =>
        one.Given.Any(a => other.Given.Any(b => AreAlike(a, b))) || one.Given.Overlaps(other.Surnames) || other.Given.Overlaps(one.Surnames)
        || one.Births.Any(a => other.Births.Any(b => DateOfBirthComparer.Compare(a, b) != DateOfBirthComparison.Different))
        || one.Numbers.Overlaps(other.Numbers);

    private sealed record Facts(HashSet<string> Given, HashSet<string> Surnames, HashSet<DateTime> Births, HashSet<string> Numbers);

    /// <summary>A protected person, with the copies that are theirs.</summary>
    private static Facts FactsOf(Known known, IReadOnlyCollection<ReleaseDecideReads.SnapshotFacts> copies) => FactsOf(
        known.Names.Concat(copies.Select(NameOf)), known.Births.Concat(copies.Select(c => c.DateOfBirth)), known.Numbers.Concat(copies.SelectMany(c => c.Numbers)));

    /// <summary>Whoever the copy was made from, by their own record and the copy together.</summary>
    private Facts FactsOf(ReleaseDecideReads.SnapshotFacts copy) => SourceOf(copy) is { } other
        ? FactsOf(NamesOf(other).Append(NameOf(copy)), BirthsOf(other).Select(d => (DateTime?)d).Append(copy.DateOfBirth), other.Numbers.Concat(copy.Numbers))
        : FactsOf([NameOf(copy)], [copy.DateOfBirth], copy.Numbers);

    private static Facts FactsOf(IEnumerable<(string? Last, string? First, string? Middle)> names, IEnumerable<DateTime?> births, IEnumerable<string> numbers)
    {
        var all = names.ToList();
        return new(all.SelectMany(GivenWords).ToHashSet(StringComparer.Ordinal), all.SelectMany(n => Words(n.Last)).ToHashSet(StringComparer.Ordinal),
            births.OfType<DateTime>().Select(d => d.Date).ToHashSet(), numbers.ToHashSet(StringComparer.Ordinal));
    }

    private ReleaseDecideReads.NameFacts? SourceOf(ReleaseDecideReads.SnapshotFacts copy) =>
        copy.SourceNameId is { } source ? _sources.GetValueOrDefault(_survivorOf.GetValueOrDefault(source, source)) : null;

    private static IEnumerable<DateTime> BirthsOf(ReleaseDecideReads.NameFacts name) =>
        name.OtherDatesOfBirth.Concat(name.DateOfBirth is { } born ? [born] : []).Select(d => d.Date);

    private static (string? Last, string? First, string? Middle) NameOf(ReleaseDecideReads.SnapshotFacts copy) => (copy.LastOrBusinessName, copy.FirstName, copy.MiddleName);

    private bool AreAlike(string a, string b) =>
        a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)
        || (a.Length > 1 && b.Length > 1 && Soundex.Encode(a) == Soundex.Encode(b)) || _nicknames.AreEquivalent(a, b);

    private static IEnumerable<(string? Last, string? First, string? Middle)> NamesOf(ReleaseDecideReads.NameFacts name) =>
        name.Aliases.Select(a => ((string?)a.Last, a.First, a.Middle)).Prepend((name.LastOrBusinessName, name.FirstName, name.MiddleName));

    /// <summary>The words of the first and middle names; a name that has no first name may hold it anywhere.</summary>
    private static IEnumerable<string> GivenWords((string? Last, string? First, string? Middle) name) =>
        Words(string.IsNullOrWhiteSpace(name.First) ? $"{name.Last} {name.Middle}" : $"{name.First} {name.Middle}");

    /// <summary>Each word without accents or apostrophes; one in another alphabet as it is written.</summary>
    private static IEnumerable<string> Words(string? value) =>
        PrintPseudonyms.Words(value).Select(w => MatchNormalizer.Name(w) is { Length: > 0 } plain ? plain : w);

    private static string Key(string? value) => PrintPseudonyms.NameKey(value ?? "");
}
