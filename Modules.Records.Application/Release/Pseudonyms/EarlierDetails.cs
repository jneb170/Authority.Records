using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.History;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// What the records of one person said of them before (roadmap 1.29, D17): a name since changed, a phone, an address or a date of birth, one that was typed wrong
/// included, since an old narrative has the name as it was typed. Read only to find a protected person's words in a text and to withhold what leads to them; who asks
/// whether somebody was a juvenile, or whether two people are one, never gets it: they read <see cref="Copies.ReleaseDecideReads.NameFacts"/>, which has none of this. A birth date once
/// typed as a child's would make an adult a juvenile for good.
/// </summary>
/// <remarks>
/// Three places hold it: the past values of the records and of their detail rows (<c>IndexFacts</c>); the detail rows that were removed; and the records merged into
/// theirs, which keep what the merge did not take. What came only through a merge that was undone is somebody else's and is left out. Values a closed or sealed
/// report gave count too, as they do for the present ones: what protects must not get weaker because a report is closed.
/// </remarks>
/// <param name="Names">None that only stands for somebody whom nobody had identified ("Unknown Male", "Jane Doe").</param>
/// <param name="Addresses">The locations' words on the day each was kept: one may read otherwise now.</param>
internal sealed record EarlierDetails(
    IReadOnlyList<EarlierName> Names, IReadOnlyList<DateTime> Births, IReadOnlyList<string> Phones,
    IReadOnlyList<Guid> LocationIds, IReadOnlyList<string> Addresses)
{
    public static readonly EarlierDetails None = new([], [], [], [], []);

    /// <summary>How many merges are followed back, as <see cref="PrintPseudonyms"/> follows them; a longer chain is a data fault and stops there.</summary>
    private const int MaxMerges = 10;

    private static readonly IReadOnlySet<string> PhoneProperties = new HashSet<string>(StringComparer.Ordinal) { nameof(Name.PrimaryPhone), nameof(Name.WorkPhone), nameof(Name.OtherPhone) };

    private static readonly List<IndexFactField> Fields = IndexFactCatalog.Fields.Where(f => f.Protects && Reads(f)).ToList();
    private static readonly List<string> OwnFields = Fields.Where(f => !f.IsOfItem).Select(f => f.Key).ToList();
    private static readonly List<string> RowFields = Fields.Where(f => f.IsOfItem).Select(f => f.Key).ToList();
    private static readonly List<string> OwnHomes = Fields.Where(f => !f.IsOfItem && IsHome(f)).Select(f => f.Key).ToList();
    private static readonly List<string> RowHomes = Fields.Where(f => f.IsOfItem && IsHome(f)).Select(f => f.Key).ToList();

    private static bool IsHome(IndexFactField field) => field.Parts.Any(p => p.Kind == IndexFactPartKind.Place);

    /// <summary>Whether a field's past values are given here: a name, a phone, a date of birth or an address.</summary>
    internal static bool Reads(IndexFactField field) => IsHome(field)
        || field.Parts.Any(p => p.Property is nameof(Name.LastOrBusinessName) or nameof(Name.DateOfBirth) || PhoneProperties.Contains(p.Property));

    /// <summary>Every name record that stands for each of <paramref name="people"/>, with the one of them it stands for: their own, and all merged into it at any link of a chain.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> RecordsOfAsync(IApplicationDbContext db, IEnumerable<Guid> people, CancellationToken cancellationToken)
    {
        var personOf = people.Distinct().ToDictionary(id => id);
        var batch = personOf.Keys.ToList();
        for (var hops = 0; batch.Count > 0 && hops < MaxMerges; hops++)
        {
            var into = batch;
            batch = [];
            foreach (var merged in await db.Names.AsNoTracking().ReadToDecide(db.Access)
                         .Where(n => n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                         .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken))
                if (personOf.TryAdd(merged.Id, personOf[merged.Into]))
                    batch.Add(merged.Id);
        }
        return personOf;
    }

    /// <summary>What these records said before, by person; nobody of whom nothing else was ever recorded.</summary>
    /// <param name="personOf">Every name record that stands for each person, with the person (<see cref="RecordsOfAsync"/>).</param>
    public static async Task<IReadOnlyDictionary<Guid, EarlierDetails>> ReadAsync(
        IApplicationDbContext db, IReadOnlyDictionary<Guid, Guid> personOf, CancellationToken cancellationToken)
    {
        if (personOf.Count == 0)
            return new Dictionary<Guid, EarlierDetails>();
        var access = db.Access;
        var records = personOf.Keys.ToList();
        var found = new Dictionary<Guid, Found>();
        Found Of(Guid record) => found.TryGetValue(personOf[record], out var theirs) ? theirs : found[personOf[record]] = new Found();

        // The records that were merged into theirs, as they stand.
        var retired = personOf.Where(r => r.Key != r.Value).Select(r => r.Key).ToList();
        if (retired.Count > 0)
            foreach (var n in await db.Names.AsNoTracking().ReadToDecide(access).Where(n => retired.Contains(n.Id))
                         .Select(n => new
                         {
                             n.Id, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth, n.PrimaryPhone, n.WorkPhone, n.OtherPhone, n.PrimaryLocationId, n.SecondaryLocationId,
                         }).ToListAsync(cancellationToken))
            {
                var theirs = Of(n.Id);
                theirs.AddName(n.LastOrBusinessName, n.FirstName, n.MiddleName);
                theirs.AddBirth(n.DateOfBirth);
                foreach (var phone in new[] { n.PrimaryPhone, n.WorkPhone, n.OtherPhone })
                    theirs.AddPhone(phone);
                foreach (var location in new[] { n.PrimaryLocationId, n.SecondaryLocationId })
                    theirs.AddHome(location, null);
            }

        // The detail rows, removed ones too. A two-argument SelectMany keeps the queries free of APPLY, which SQLite can't run.
        var names = db.Names.AsNoTracking();
        var aliases = await names.ReadToDecide(access).Where(n => records.Contains(n.Id))
            .SelectMany(n => n.Aliases, (n, a) => new { a.Id, NameId = n.Id, a.LastOrBusinessName, a.FirstName, a.MiddleName }).ToListAsync(cancellationToken);
        var births = await names.ReadToDecide(access).Where(n => records.Contains(n.Id))
            .SelectMany(n => n.AdditionalDatesOfBirth, (n, d) => new { d.Id, NameId = n.Id, d.DateOfBirth }).ToListAsync(cancellationToken);
        var addresses = await names.ReadToDecide(access).Where(n => records.Contains(n.Id))
            .SelectMany(n => n.Addresses, (n, a) => new { a.Id, NameId = n.Id, a.LocationId }).ToListAsync(cancellationToken);

        // The name and the birth date of somebody whose record was merged with theirs by mistake: its undoing took the two rows off, and left them on this record.
        var ofOthers = await db.NameMerges.AsNoTracking().Where(m => records.Contains(m.SurvivorNameId) && m.UnmergedAtUtc != null)
            .SelectMany(m => m.Entries, (m, e) => new { e.Kind, e.ItemId })
            .Where(e => (e.Kind == NameMergeEntryKinds.AddedAlias || e.Kind == NameMergeEntryKinds.AddedDateOfBirth) && e.ItemId != null)
            .Select(e => e.ItemId!.Value).ToHashSetAsync(cancellationToken);
        var recordOf = new Dictionary<Guid, Guid>();
        foreach (var a in aliases.Where(a => !ofOthers.Contains(a.Id)))
        {
            recordOf[a.Id] = a.NameId;
            Of(a.NameId).AddName(a.LastOrBusinessName, a.FirstName, a.MiddleName);
        }
        foreach (var b in births.Where(b => !ofOthers.Contains(b.Id)))
        {
            recordOf[b.Id] = b.NameId;
            Of(b.NameId).AddBirth(b.DateOfBirth);
        }
        foreach (var a in addresses)
        {
            recordOf[a.Id] = a.NameId;
            Of(a.NameId).AddHome(a.LocationId, null);
        }

        // Their past values. A row's are read by the row, which a merge moves, and not by the record they were typed on.
        var facts = await db.IndexFacts.AsNoTracking()
            .Where(f => records.Contains(f.SubjectId) && OwnFields.Contains(f.Field) && f.ItemId == null && f.UndoneAtUtc == null)
            .Select(f => new { RecordId = f.SubjectId, f.Field, f.Value, f.Label }).ToListAsync(cancellationToken);
        var rows = recordOf.Keys.ToList();
        if (rows.Count > 0)
            facts.AddRange((await db.IndexFacts.AsNoTracking()
                    .Where(f => f.ItemId != null && rows.Contains(f.ItemId.Value) && RowFields.Contains(f.Field) && f.UndoneAtUtc == null)
                    .Select(f => new { RecordId = f.ItemId!.Value, f.Field, f.Value, f.Label }).ToListAsync(cancellationToken))
                .Select(f => f with { RecordId = recordOf[f.RecordId] }));
        foreach (var fact in facts.Where(f => f.Value is not null))
            Of(fact.RecordId).AddFact(IndexFactCatalog.Find(MasterIndexTypes.Name, fact.Field)!, fact.Value!, fact.Label);

        return found.ToDictionary(f => f.Key, f => f.Value.ToDetails());
    }

    /// <summary>The locations that these records, or one of their address rows, had before, by record: those that a past value names alone.</summary>
    public static async Task<IReadOnlyList<(Guid NameId, Guid LocationId)>> HomesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return [];
        var own = await db.IndexFacts.AsNoTracking()
            .Where(f => records.Contains(f.SubjectId) && OwnHomes.Contains(f.Field) && f.ItemId == null && f.UndoneAtUtc == null && f.Value != null)
            .Select(f => new { NameId = f.SubjectId, f.Field, f.Value }).ToListAsync(cancellationToken);
        var ofRows = await (
            from n in db.Names.AsNoTracking().ReadToDecide(db.Access)
            from a in n.Addresses
            join f in db.IndexFacts.AsNoTracking() on (Guid?)a.Id equals f.ItemId
            where records.Contains(n.Id) && RowHomes.Contains(f.Field) && f.UndoneAtUtc == null && f.Value != null
            select new { NameId = n.Id, f.Field, f.Value }).ToListAsync(cancellationToken);
        return own.Concat(ofRows).Select(f => (f.NameId, At: IndexFactCatalog.Find(MasterIndexTypes.Name, f.Field)!.PlaceIn(f.Value)))
            .Where(f => f.At is not null).Select(f => (f.NameId, f.At!.Value)).Distinct().ToList();
    }

    private sealed class Found
    {
        private readonly HashSet<EarlierName> _names = [];
        private readonly HashSet<DateTime> _births = [];
        private readonly HashSet<string> _phones = new(StringComparer.Ordinal);
        private readonly HashSet<Guid> _locations = [];
        private readonly HashSet<string> _addresses = new(StringComparer.Ordinal);

        public void AddName(string? last, string? first, string? middle)
        {
            var name = new EarlierName(last, first, middle);
            if (!name.IsNobodys)
                _names.Add(name);
        }

        public void AddBirth(DateTime? birth)
        {
            if (birth is { } day)
                _births.Add(day.Date);
        }

        public void AddPhone(string? phone)
        {
            if (!string.IsNullOrWhiteSpace(phone))
                _phones.Add(phone.Trim());
        }

        public void AddHome(Guid? location, string? words)
        {
            if (location is { } id)
                _locations.Add(id);
            if (!string.IsNullOrWhiteSpace(words))
                _addresses.Add(words);
        }

        public void AddFact(IndexFactField field, string value, string? label)
        {
            if (IsHome(field))
            {
                AddHome(field.PlaceIn(value), field.PlaceLabelIn(label));
                return;
            }
            var parts = field.PartsOf(value, null);
            AddName(parts.GetValueOrDefault(nameof(Name.LastOrBusinessName)), parts.GetValueOrDefault(nameof(Name.FirstName)), parts.GetValueOrDefault(nameof(Name.MiddleName)));
            if (DateTime.TryParseExact(parts.GetValueOrDefault(nameof(Name.DateOfBirth)), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var born))
                AddBirth(born);
            foreach (var phone in parts.Where(p => PhoneProperties.Contains(p.Key)))
                AddPhone(phone.Value);
        }

        public EarlierDetails ToDetails() => new([.. _names], [.. _births], [.. _phones], [.. _locations], [.. _addresses]);
    }
}

/// <summary>A name that a person's records had before, as it was typed.</summary>
internal sealed record EarlierName(string? Last, string? First, string? Middle)
{
    private static readonly HashSet<string> Doe = new(StringComparer.Ordinal) { "DOE", "ROE" };
    private static readonly HashSet<string> OfDoe = new(StringComparer.Ordinal) { "JANE", "JOHN", "JANIE", "JOHNNY" };

    /// <summary>It says of nobody who they are ("Unknown Male", "FNU LNU", "Jane Doe").</summary>
    public bool IsNobodys => Parts is (null, null, null);

    /// <summary>
    /// The parts that are somebody's by themselves. What a record was called until somebody knew who it was ("Unknown", "Male", "Doe") is not among them: it would take every
    /// "unknown" and every "male" out of the texts for good, which nobody could undo. A surname that is such a word ("Child") is found only in the whole name.
    /// </summary>
    public (string? Last, string? First, string? Middle) Parts
    {
        get
        {
            var isDoe = Doe.Overlaps(PrintPseudonyms.Words(Last));
            if (!isDoe && !new[] { Last, First, Middle }.SelectMany(PrintPseudonyms.Words).Any(StandsForNobody))
                return (Kept(Last, IsNoWord), Kept(First, IsNoWord), Kept(Middle, IsNoWord));
            bool SaysNothing(string word) => StandsForNobody(word) || PrintPseudonyms.DescribingWords.Contains(word) || IsNoWord(word)
                || (isDoe && (Doe.Contains(word) || OfDoe.Contains(word)));
            return (Kept(Last, SaysNothing), Kept(First, SaysNothing), Kept(Middle, SaysNothing));
        }
    }

    private static string? Kept(string? part, Func<string, bool> saysNothing) => PrintPseudonyms.Words(part).All(saysNothing) ? null : part;

    private static bool IsNoWord(string word) => !word.Any(char.IsLetter);

    private static bool StandsForNobody(string word) => PrintPseudonyms.PlaceholderWords.Contains(word) || CorrectedCopies.NotGiven.Contains(word);
}
