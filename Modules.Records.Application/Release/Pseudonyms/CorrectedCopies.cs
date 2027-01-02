using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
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
/// else's only where the report has that person besides the victim, and everything the records know tells the two apart (<see cref="CanBe"/>). In
/// every other case it stays the victim's, and is withheld (fails closed).
/// </para>
/// </summary>
internal sealed class CorrectedCopies
{
    private static readonly CorrectedCopies None = new(new Dictionary<Guid, ReleaseDecideReads.NameFacts>(), new Dictionary<Guid, Guid>(), [], NicknameTable.Empty);

    private readonly IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> _names;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly IReadOnlyList<Said> _said;
    private readonly NicknameTable _nicknames;

    private CorrectedCopies(IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> names, IReadOnlyDictionary<Guid, Guid> survivorOf, IReadOnlyList<Said> said, NicknameTable nicknames)
    {
        _names = names;
        _survivorOf = survivorOf;
        _said = said;
        _nicknames = nicknames;
    }

    /// <summary>What a report, a field contact, an arrest or a citation says of the person it names.</summary>
    /// <param name="RecordId">
    /// The arrest or citation whose copy it is. Null for an entry on a report or a contact, which counts as the person's it names, whatever record it was
    /// made from, and for the state's numbers of an arrest, which came with the fingerprints and so are of whoever the arrest names now, not of whoever it was made of.
    /// </param>
    private sealed record Said(Guid? RecordId, Guid Person, Guid? MadeFrom, string? Last, string? First, string? Middle, DateTime? Born, IReadOnlyList<string> Numbers);

    /// <summary>A protected person on the report, and the arrests and citations on it that name them, whose copies are asked about.</summary>
    /// <param name="HasPseudonym">False for somebody a release copy withholds for another reason: a child of whom nothing is known makes nobody else doubtful.</param>
    public sealed record ProtectedPerson(Guid Person, bool HasPseudonym, IReadOnlyCollection<(Guid Id, ReleaseDecideReads.SnapshotFacts Copy)> Records);

    /// <summary>Whom a copy is of when it is not of the person its record names.</summary>
    /// <param name="LeftToVictim">
    /// The copy without what the other person's own record has too, their date of birth and phones. Whatever else it has can have been typed for the victim
    /// before the record was corrected, so it is withheld as theirs: another date of birth of the other person's too, which may have been taken from this
    /// very arrest. Its addresses always are.
    /// </param>
    public sealed record SomebodyElse(Guid Person, ReleaseDecideReads.SnapshotFacts LeftToVictim);

    /// <summary>
    /// Reads whom the copies of <paramref name="records"/> were made from, where the record names another person now, and everything the agency's records
    /// say of them and of <paramref name="people"/>, whatever report it is on. Reads nothing where no record names another person.
    /// </summary>
    /// <param name="people">Everybody protected on the reports the records are on.</param>
    /// <param name="records">The arrests and citations that name one of them.</param>
    public static async Task<CorrectedCopies> LoadAsync(
        IApplicationDbContext db, Guid jurisdictionId, IEnumerable<Guid> people, IEnumerable<(Guid? NameId, ReleaseDecideReads.SnapshotFacts? Copy)> records,
        CancellationToken cancellationToken)
    {
        var sources = records.Where(r => r.NameId is not null && r.Copy?.SourceNameId is { } source && source != r.NameId).Select(r => r.Copy!.SourceNameId!.Value).ToHashSet();
        if (sources.Count == 0)
            return None;

        // Both sides with every record merged into theirs, however long ago: a merge leaves behind the numbers it did not take.
        var access = db.Access;
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, people.Concat(sources).Distinct().ToList(), cancellationToken);
        var ids = names.Keys.ToHashSet();
        for (var batch = ids.ToList(); batch.Count > 0;)
            batch = (await db.Names.AsNoTracking().ReadToDecide(access)
                    .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id).ToListAsync(cancellationToken))
                .Where(ids.Add).ToList();
        if (ids.Count > names.Count)
            (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, ids.ToList(), cancellationToken);
        Guid Person(Guid id) => survivorOf.GetValueOrDefault(id, id);

        var said = new List<Said>();
        foreach (var x in await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                     .Where(x => ids.Contains(x.NameId) && x.Snapshot != null)
                     .Select(x => new { x.NameId, x.Snapshot!.LastOrBusinessName, x.Snapshot.FirstName, x.Snapshot.MiddleName, x.Snapshot.DateOfBirth })
                     .ToListAsync(cancellationToken))
            said.Add(new(null, Person(x.NameId), null, x.LastOrBusinessName, x.FirstName, x.MiddleName, x.DateOfBirth, []));
        // A two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
        foreach (var x in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                     .SelectMany(c => c.Persons, (c, p) => p)
                     .Where(p => p.NameId != null && ids.Contains(p.NameId.Value) && p.Snapshot != null)
                     .Select(p => new { NameId = p.NameId!.Value, p.Snapshot!.LastOrBusinessName, p.Snapshot.FirstName, p.Snapshot.MiddleName, p.Snapshot.DateOfBirth })
                     .ToListAsync(cancellationToken))
            said.Add(new(null, Person(x.NameId), null, x.LastOrBusinessName, x.FirstName, x.MiddleName, x.DateOfBirth, []));
        var onRecords = (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => a.NameId != null && ids.Contains(a.NameId.Value))
                .Select(a => new { a.Id, NameId = a.NameId!.Value }).ToListAsync(cancellationToken)).ToDictionary(a => a.Id, a => a.NameId);
        var onCitations = (await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => c.DefendantNameId != null && ids.Contains(c.DefendantNameId.Value))
                .Select(c => new { c.Id, NameId = c.DefendantNameId!.Value }).ToListAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.NameId);
        foreach (var (id, copy) in (await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, onRecords.Keys.ToList(), cancellationToken))
                     .Concat(await ReleaseDecideReads.CitationSnapshotsAsync(db, access, onCitations.Keys.ToList(), cancellationToken)))
            said.Add(new(id, Person(onRecords.TryGetValue(id, out var nameId) ? nameId : onCitations[id]), copy.SourceNameId is { } source ? Person(source) : null,
                copy.LastOrBusinessName, copy.FirstName, copy.MiddleName, copy.DateOfBirth, copy.Numbers));
        var arrestIds = onRecords.Keys.ToList();
        foreach (var x in await db.ArrestTrackings.AsNoTracking()
                     .Where(t => arrestIds.Contains(t.ArrestId) && (t.StateIdNumber != null || t.StateTrackingNumber != null))
                     .Select(t => new { t.ArrestId, t.StateIdNumber, t.StateTrackingNumber }).ToListAsync(cancellationToken))
            said.Add(new(null, Person(onRecords[x.ArrestId]), null, null, null, null, null, ReleaseDecideReads.NumbersOf([x.StateIdNumber, x.StateTrackingNumber]).ToList()));

        // Each pair is asked about from the side of whoever a copy was made from.
        var others = sources.Select(Person).ToHashSet();
        var nicknames = await NicknameLookup.LoadForAsync(db, jurisdictionId,
            others.Where(names.ContainsKey).SelectMany(o => NamesOf(names[o]))
                .Concat(said.Where(s => others.Contains(s.Person) || (s.MadeFrom is { } madeFrom && others.Contains(madeFrom))).Select(s => (s.Last, s.First, s.Middle))).SelectMany(GivenWords), cancellationToken);
        return new CorrectedCopies(names, survivorOf, said, nicknames);
    }

    /// <summary>True where no arrest or citation was asked about that names another person than its copy was made from.</summary>
    public bool IsEmpty => _names.Count == 0;

    /// <summary>The arrests and citations of <paramref name="people"/> whose copy is of somebody else, and of whom.</summary>
    /// <param name="people">Everybody on the report who is protected: a copy that can be of any of them is left as it was.</param>
    /// <param name="onReport">Everybody the report has by an entry or a record of their own that stands, each by the name record they were merged into.</param>
    public IReadOnlyDictionary<Guid, SomebodyElse> OfOthers(IReadOnlyCollection<ProtectedPerson> people, IReadOnlySet<Guid> onReport)
    {
        var others = new Dictionary<Guid, Guid>();
        if (IsEmpty)
            return new Dictionary<Guid, SomebodyElse>();
        foreach (var victim in people)
            foreach (var (id, copy) in victim.Records)
                if (copy.SourceNameId is { } source && Person(source) is var other && other != victim.Person && onReport.Contains(other))
                    others[id] = other;

        // A copy that turns out to be a victim's tells more of the victim, which another copy may share: again until nothing changes.
        for (var before = -1; before != others.Count;)
        {
            before = others.Count;
            foreach (var victim in people)
                foreach (var (id, copy) in victim.Records)
                    if (others.TryGetValue(id, out var other)
                        && (!NamesTheirRecord(copy, other) || people.Any(p => p.Person != other && CanBe(p, FactsOf(p, other, others), FactsOf(other, p.Person, copy)))))
                        others.Remove(id);
        }
        return people.SelectMany(p => p.Records).Where(r => others.ContainsKey(r.Id))
            .ToDictionary(r => r.Id, r => new SomebodyElse(others[r.Id], LeftToVictim(_names[others[r.Id]], r.Copy)));
    }

    private static ReleaseDecideReads.SnapshotFacts LeftToVictim(ReleaseDecideReads.NameFacts other, ReleaseDecideReads.SnapshotFacts copy)
    {
        var phones = other.Phones.Select(MatchNormalizer.Phone).ToHashSet(StringComparer.Ordinal);
        return copy with
        {
            DateOfBirth = copy.DateOfBirth?.Date == other.DateOfBirth?.Date ? null : copy.DateOfBirth,
            Phones = copy.Phones.Where(p => !phones.Contains(MatchNormalizer.Phone(p))).ToList(),
        };
    }

    /// <summary>
    /// True when the copy still names the person it was made of by their own record: an identified person's with a date of birth, neither deleted nor
    /// renamed since, and nothing typed over the name. Otherwise nobody can say whose name it is.
    /// </summary>
    private bool NamesTheirRecord(ReleaseDecideReads.SnapshotFacts copy, Guid person) =>
        _names.GetValueOrDefault(person) is { IsUnidentified: false, IsDeleted: false } name && copy.NameType != NameTypes.Business && name.NameType != NameTypes.Business
        && !string.IsNullOrWhiteSpace(copy.FirstName) && GivenWords((copy.LastOrBusinessName, copy.FirstName, null)).Any() && BirthsOf(name).Any()
        && NamesOf(name).Any(n => Key(n.Last) == Key(copy.LastOrBusinessName) && Key(n.First) == Key(copy.FirstName)
            && (string.IsNullOrWhiteSpace(copy.MiddleName) || Key(n.Middle) == Key(copy.MiddleName)));

    /// <summary>
    /// True unless everything tells whoever a copy was made of from the protected person: they share nothing (<see cref="ShareAnything"/>), and somebody with a
    /// pseudonym is identified, with a first name and a date of birth on their own name record. One that only another record gives them can be a stranger's,
    /// copied onto an arrest that was corrected to them, and would tell nothing of them.
    /// </summary>
    private bool CanBe(ProtectedPerson person, Facts ofPerson, Facts ofOther) =>
        ShareAnything(ofPerson, ofOther)
        || (person.HasPseudonym && !(_names.GetValueOrDefault(person.Person) is { IsUnidentified: false } name && BirthsOf(name).Any() && NamesOf(name).SelectMany(GivenWords).Any()));

    /// <summary>
    /// True when anything known of two people can be of one: a given name of the one is, sounds like, is within or is short for a given name of the other,
    /// or is their surname; a date of birth is the same but for a slip of the keys; or a number is. The surnames decide nothing: people with the
    /// same one can be husband and wife, and one person can have had two.
    /// </summary>
    private bool ShareAnything(Facts one, Facts other) =>
        one.Given.Any(a => other.Given.Any(b => AreAlike(a, b))) || one.Given.Overlaps(other.Surnames) || other.Given.Overlaps(one.Surnames)
        || one.Births.Any(a => other.Births.Any(b => DateOfBirthComparer.Compare(a, b) != DateOfBirthComparison.Different))
        || one.Numbers.Overlaps(other.Numbers);

    private sealed record Facts(HashSet<string> Given, HashSet<string> Surnames, HashSet<DateTime> Births, HashSet<string> Numbers);

    /// <summary>
    /// A protected person by their name record and by everything that is of them, to compare with <paramref name="other"/>: of the arrests and citations on
    /// the report that name them, those whose copy is left with them.
    /// </summary>
    private Facts FactsOf(ProtectedPerson person, Guid other, IReadOnlyDictionary<Guid, Guid> ofOthers)
    {
        var asked = person.Records.Select(r => r.Id).ToHashSet();
        return FactsOf(_names.GetValueOrDefault(person.Person),
            _said.Where(s => s.RecordId is { } id && asked.Contains(id) ? !ofOthers.ContainsKey(id) : IsOf(s, person.Person, other)));
    }

    /// <summary>Whoever a copy was made from, by their name record, the copy and everything that is of them, to compare with <paramref name="victim"/>.</summary>
    private Facts FactsOf(Guid person, Guid victim, ReleaseDecideReads.SnapshotFacts copy) => FactsOf(_names.GetValueOrDefault(person),
        _said.Where(s => IsOf(s, person, victim))
            .Append(new Said(null, person, null, copy.LastOrBusinessName, copy.FirstName, copy.MiddleName, copy.DateOfBirth, copy.Numbers)));

    /// <summary>
    /// Whether something said counts for <paramref name="person"/> beside <paramref name="other"/>: whoever it names, except that a copy which was made of the
    /// one and names the other now is of the one it was made of. A copy made of either that names a third person is left out: what that
    /// person's report says is not read when this one is asked about alone.
    /// </summary>
    private static bool IsOf(Said said, Guid person, Guid other) =>
        said.Person == person ? said.MadeFrom != other : said.Person == other && said.MadeFrom == person;

    private static Facts FactsOf(ReleaseDecideReads.NameFacts? name, IEnumerable<Said> said)
    {
        var all = said.ToList();
        var names = all.Select(s => (s.Last, s.First, s.Middle)).Concat(name is null ? [] : NamesOf(name)).ToList();
        return new(names.SelectMany(GivenWords).ToHashSet(StringComparer.Ordinal), names.SelectMany(n => Words(n.Last)).ToHashSet(StringComparer.Ordinal),
            all.Select(s => s.Born).OfType<DateTime>().Select(d => d.Date).Concat(name is null ? [] : BirthsOf(name)).ToHashSet(),
            all.SelectMany(s => s.Numbers).Concat(name?.Numbers ?? []).Select(Bare).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>A number without the state's letters and the zeros it may be written with ("TX05551234" and "5551234").</summary>
    private static string Bare(string number)
    {
        var digits = number.Length > 2 && number[..2].All(char.IsAsciiLetter) && number[2..].All(char.IsAsciiDigit) ? number[2..] : number;
        return digits.TrimStart('0') is { Length: > 0 } bare ? bare : number;
    }

    private Guid Person(Guid nameId) => _survivorOf.GetValueOrDefault(nameId, nameId);

    private static IEnumerable<DateTime> BirthsOf(ReleaseDecideReads.NameFacts name) =>
        name.OtherDatesOfBirth.Concat(name.DateOfBirth is { } born ? [born] : []).Select(d => d.Date);

    /// <summary>
    /// Two given names that can be of one person. The sound is compared with the first letter coded like the others ("Kristina" and "Christina"). A word that
    /// the letters A to Z cannot write is like any other: nobody here can say how it is written in them.
    /// </summary>
    private bool AreAlike(string a, string b) =>
        !IsPlain(a) || !IsPlain(b) || IsWithin(a, b) || IsWithin(b, a)
        || (a.Length > 1 && b.Length > 1 && Soundex.Encode("A" + a) == Soundex.Encode("A" + b)) || _nicknames.AreEquivalent(a, b);

    private static bool IsPlain(string word) => word.All(char.IsAsciiLetterUpper);

    /// <summary>One begins the other ("A" of "Alma"), or is part of it ("Andre" of "DeAndre").</summary>
    private static bool IsWithin(string part, string word) => word.StartsWith(part, StringComparison.Ordinal) || (part.Length > 2 && word.Contains(part, StringComparison.Ordinal));

    private static IEnumerable<(string? Last, string? First, string? Middle)> NamesOf(ReleaseDecideReads.NameFacts name) =>
        name.Aliases.Select(a => ((string?)a.Last, a.First, a.Middle)).Prepend((name.LastOrBusinessName, name.FirstName, name.MiddleName));

    /// <summary>
    /// The words of the first and middle names; a name that has no first name may hold it anywhere. None of what is written where nobody knows it
    /// ("Unknown Male", "FNU", "Jane Doe").
    /// </summary>
    private static IEnumerable<string> GivenWords((string? Last, string? First, string? Middle) name) =>
        Words(name.Last).Contains("DOE")
            ? []
            : Words(string.IsNullOrWhiteSpace(name.First) ? $"{name.Last} {name.Middle}" : $"{name.First} {name.Middle}")
                .Where(w => !PrintPseudonyms.PlaceholderWords.Contains(w) && !NotGiven.Contains(w));

    /// <summary>What police write for a first, middle or last name that is not known or that there is none of.</summary>
    internal static readonly IReadOnlySet<string> NotGiven = new HashSet<string>(StringComparer.Ordinal) { "FNU", "MNU", "LNU", "UNK", "UNKN", "NFN", "NMN", "NMI", "NLN", "NONE" };

    /// <summary>Each word that has a letter, without accents or apostrophes; one with a letter that has no form in A to Z as it is written.</summary>
    private static IEnumerable<string> Words(string? value) =>
        PrintPseudonyms.Words(value).Where(w => w.Any(char.IsLetter)).Select(w => MatchNormalizer.Name(w) is { } plain && plain.Length == LettersOf(w) ? plain : w);

    /// <summary>How many letters a word has, however its accents are written.</summary>
    private static int LettersOf(string word) => word.Normalize(System.Text.NormalizationForm.FormD).Count(char.IsLetter);

    private static string Key(string? value) => PrintPseudonyms.NameKey(value ?? "");
}
