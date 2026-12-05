using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing;

/// <summary>
/// The victim pseudonyms in force on incidents, for the 1.7 prints and exports (roadmap 1.19 PR 6, decision D26; Texas:
/// Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1), which have the agency substitute the pseudonym for the
/// victim's name on all its reports, files and records). Every copy that leaves the system shows only the pseudonym: an
/// output that ties a person to an incident on which they have one, whatever role it lists them in (the incident's own
/// persons, a linked arrest's or citation's person, a filing's defendant), prints the pseudonym in place of the name and
/// withholds their date of birth, address and telephone number; its free text has their recorded names, aliases, phones
/// and street line replaced (<see cref="PseudonymText"/>). The pseudonym itself is shown only to a caller who can see the
/// incident it is recorded on, as the screens show it; anyone else gets <see cref="NameWithheld"/> and no notice.
/// </summary>
/// <remarks>
/// A protective check must not get weaker because the caller can see less, so everything here is read through
/// <c>ReadToDecide</c>: a printer who cannot read names or a deleted involvement still has the pseudonym substituted. A
/// person is matched by their name record, resolved through merges (a pseudonym recorded on a name later merged into
/// another protects the survivor, and every name merged into it). The values read decide and are never printed; only the
/// pseudonym, which is public by design, reaches the output. Substitution follows the pseudonym in force: one withdrawn
/// (recorded in error) substitutes nothing.
/// </remarks>
internal sealed class PrintPseudonyms
{
    /// <summary>Nothing to substitute: no incident given, or none with a pseudonym in force.</summary>
    public static readonly PrintPseudonyms None = new(new Dictionary<Guid, Dictionary<Guid, Victim>>(), new Dictionary<Guid, Guid>());

    private readonly IReadOnlyDictionary<Guid, Dictionary<Guid, Victim>> _byIncident;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;

    private PrintPseudonyms(IReadOnlyDictionary<Guid, Dictionary<Guid, Victim>> byIncident, IReadOnlyDictionary<Guid, Guid> survivorOf)
    {
        _byIncident = byIncident;
        _survivorOf = survivorOf;
    }

    /// <summary>
    /// A victim with a pseudonym in force: what a row prints for their name (the pseudonym, or <see cref="NameWithheld"/>
    /// when the caller cannot see the incident it is recorded on), and what the record knows of their name, phone and street.
    /// </summary>
    internal sealed record Victim(Guid Person, string NameCell, bool ShowsPseudonym, IReadOnlyList<ProtectedTerm> Terms);

    /// <summary>
    /// What replaces a pseudonym victim's name for a caller who cannot see the incident the pseudonym is recorded on: the
    /// screens show the pseudonym only to readers of that incident (D26), so an output does not either.
    /// </summary>
    public const string NameWithheld = "Name withheld";

    /// <summary>No incident in the set has a pseudonym in force.</summary>
    public bool IsEmpty => _byIncident.Count == 0;

    /// <summary>How many merges are followed back from a victim's name; a longer chain is a data fault and stops there.</summary>
    private const int MaxMerges = 10;

    /// <summary>
    /// Reads the pseudonyms in force on <paramref name="incidentIds"/>. Each victim's name is resolved forward to the name
    /// it was merged into and back to every name merged into that, so a row naming any of them is matched.
    /// </summary>
    public static async Task<PrintPseudonyms> LoadAsync(
        IApplicationDbContext db, IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken)
    {
        var ids = incidentIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return None;
        var access = db.Access;
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(x.OwnerId) && x.WithdrawnAtUtc == null)
            .Select(x => new { x.OwnerId, x.InvolvementId, x.NameId, x.Pseudonym })
            .ToListAsync(cancellationToken);
        if (pseudonyms.Count == 0)
            return None;

        // Every involvement on those incidents, unlinked and deleted ones included: the current name of the victim's
        // involvement, and every copy the report made of the person (the name as reported may differ from the index's).
        var withPseudonyms = pseudonyms.Select(x => x.OwnerId).Distinct().ToList();
        var involvements = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && withPseudonyms.Contains(x.OwnerId))
            .Select(x => new
            {
                x.Id, x.OwnerId, x.NameId,
                Last = x.Snapshot == null ? null : x.Snapshot.LastOrBusinessName,
                First = x.Snapshot == null ? null : x.Snapshot.FirstName,
                Middle = x.Snapshot == null ? null : x.Snapshot.MiddleName,
                Address = x.Snapshot == null ? null : x.Snapshot.Address,
                Phone = x.Snapshot == null ? null : x.Snapshot.Phone,
            })
            .ToListAsync(cancellationToken);

        var allNames = pseudonyms.Select(x => x.NameId).Concat(involvements.Select(x => x.NameId)).Distinct().ToList();
        var (names, forward) = await ReleaseDecideReads.NamesAsync(db, access, allNames, cancellationToken);
        var survivorOf = forward.ToDictionary(x => x.Key, x => x.Value);
        Guid Person(Guid nameId) => survivorOf.GetValueOrDefault(nameId, nameId);

        // Back from each victim's name to every name merged into it, however long ago: a linked arrest, citation or
        // filing may still name one of them, and free text may still spell the person as one of them.
        var victimPeople = pseudonyms.Select(x => Person(x.NameId))
            .Concat(involvements.Where(i => pseudonyms.Any(x => x.InvolvementId == i.Id)).Select(i => Person(i.NameId)))
            .Distinct().ToList();
        var mergedNames = new List<(Guid Person, string Last, string? First, string? Middle)>();
        var frontier = victimPeople;
        for (var round = 0; round < MaxMerges && frontier.Count > 0; round++)
        {
            var batch = frontier;
            var merged = await db.Names.AsNoTracking().ReadToDecide(access)
                .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value, n.LastOrBusinessName, n.FirstName, n.MiddleName })
                .ToListAsync(cancellationToken);
            frontier = [];
            foreach (var name in merged.Where(n => n.Id != n.Into && !survivorOf.ContainsKey(n.Id) && !victimPeople.Contains(n.Id)))
            {
                survivorOf[name.Id] = Person(name.Into);
                mergedNames.Add((Person(name.Into), name.LastOrBusinessName, name.FirstName, name.MiddleName));
                frontier.Add(name.Id);
            }
        }

        // The pseudonym itself is shown only on an output about an incident the caller can see, as the screens show it.
        var visible = (await db.Incidents.AsNoTracking().WhereVisibleTo(access)
            .Where(i => withPseudonyms.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();

        var byIncident = new Dictionary<Guid, Dictionary<Guid, Victim>>();
        foreach (var incident in pseudonyms.GroupBy(x => x.OwnerId))
        {
            var shows = visible.Contains(incident.Key);
            var victims = new Dictionary<Guid, Victim>();
            foreach (var pseudonym in incident)
            {
                // The pseudonym's own name, and the involvement's name today (re-pointed or merged since), both stand for the victim.
                var people = new HashSet<Guid> { Person(pseudonym.NameId) };
                if (involvements.FirstOrDefault(x => x.Id == pseudonym.InvolvementId) is { } current)
                    people.Add(Person(current.NameId));
                var replacement = shows ? pseudonym.Pseudonym : NameWithheld;
                foreach (var person in people)
                {
                    var terms = new List<ProtectedTerm>();
                    if (names.GetValueOrDefault(person) is { } name)
                    {
                        AddName(terms, name.LastOrBusinessName, name.FirstName, name.MiddleName, replacement);
                        foreach (var alias in name.Aliases)
                            AddName(terms, alias.Last, alias.First, alias.Middle, replacement);
                        foreach (var phone in name.Phones)
                            AddPhone(terms, phone);
                    }
                    foreach (var other in mergedNames.Where(m => m.Person == person))
                        AddName(terms, other.Last, other.First, other.Middle, replacement);
                    foreach (var copy in involvements.Where(x => x.OwnerId == incident.Key && Person(x.NameId) == person))
                    {
                        AddName(terms, copy.Last, copy.First, copy.Middle, replacement);
                        AddPhone(terms, copy.Phone);
                        // The street part of the address the report copied ("4418 Larkspur Ln, Austin, TX" → "4418 Larkspur Ln").
                        if (copy.Address?.Split(',')[0].Trim() is { Length: > 0 } street)
                            terms.Add(new ProtectedTerm(street, IsPhone: false, Replacement: null));
                    }
                    // Two pseudonyms in force for one person on one incident cannot happen (one per involvement, and the
                    // person's involvements are merged); the first stands.
                    victims.TryAdd(person, new Victim(person, shows ? PseudonymSubstitution.Named(pseudonym.Pseudonym) : NameWithheld, shows, terms));
                }
            }
            byIncident[incident.Key] = victims;
        }

        return new PrintPseudonyms(byIncident, survivorOf);
    }

    /// <summary>
    /// The incidents each arrest is linked to, its primary incident included, whatever the caller can see: an output about
    /// the arrest still ties its people to them.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, List<Guid>>> IncidentsOfArrestsAsync(
        IApplicationDbContext db, IEnumerable<Guid> arrestIds, CancellationToken cancellationToken)
    {
        var ids = arrestIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        if (ids.Count == 0)
            return result;
        var primaries = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => ids.Contains(a.Id) && a.PrimaryIncidentId != null)
            .Select(a => new { a.Id, IncidentId = a.PrimaryIncidentId!.Value })
            .ToListAsync(cancellationToken);
        var links = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => ids.Contains(l.ArrestId))
            .Select(l => new { Id = l.ArrestId, l.IncidentId })
            .ToListAsync(cancellationToken);
        foreach (var link in primaries.Concat(links))
            result[link.Id].Add(link.IncidentId);
        return result;
    }

    /// <summary>The incidents each citation is linked to, whatever the caller can see, as <see cref="IncidentsOfArrestsAsync"/> reads them.</summary>
    public static async Task<IReadOnlyDictionary<Guid, List<Guid>>> IncidentsOfCitationsAsync(
        IApplicationDbContext db, IEnumerable<Guid> citationIds, CancellationToken cancellationToken)
    {
        var ids = citationIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        if (ids.Count == 0)
            return result;
        var links = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => ids.Contains(l.CitationId))
            .Select(l => new { Id = l.CitationId, l.IncidentId })
            .ToListAsync(cancellationToken);
        foreach (var link in links)
            result[link.Id].Add(link.IncidentId);
        return result;
    }

    /// <summary>What to substitute on an output about <paramref name="incidentIds"/>: every victim with a pseudonym on any of them.</summary>
    public PseudonymSubstitution For(IEnumerable<Guid?> incidentIds)
    {
        if (IsEmpty)
            return PseudonymSubstitution.Nothing;
        var victims = new Dictionary<Guid, Victim>();
        foreach (var id in incidentIds.OfType<Guid>().Distinct())
            if (_byIncident.TryGetValue(id, out var onIncident))
                foreach (var (person, victim) in onIncident)
                    victims.TryAdd(person, victim);
        return victims.Count == 0 ? PseudonymSubstitution.Nothing : new PseudonymSubstitution(victims, _survivorOf);
    }

    /// <inheritdoc cref="For(IEnumerable{Guid?})"/>
    public PseudonymSubstitution For(Guid? incidentId) => For([incidentId]);

    private static void AddName(List<ProtectedTerm> terms, string? last, string? first, string? middle, string pseudonym)
    {
        foreach (var value in new[] { last, first, middle, Full(first, middle, last), Full(first, null, last) })
            if (!string.IsNullOrWhiteSpace(value))
                terms.Add(new ProtectedTerm(value.Trim(), IsPhone: false, pseudonym));
    }

    private static void AddPhone(List<ProtectedTerm> terms, string? phone)
    {
        if (!string.IsNullOrWhiteSpace(phone))
            terms.Add(new ProtectedTerm(phone.Trim(), IsPhone: true, Replacement: null));
    }

    private static string? Full(string? first, string? middle, string? last) =>
        string.IsNullOrWhiteSpace(last) || string.IsNullOrWhiteSpace(first)
            ? null
            : string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
}

/// <summary>
/// The substitution one output makes (<see cref="PrintPseudonyms.For(IEnumerable{Guid?})"/>): a person's pseudonym by their
/// name record, and free text with the victims' names replaced.
/// </summary>
internal sealed class PseudonymSubstitution
{
    public static readonly PseudonymSubstitution Nothing = new(new Dictionary<Guid, PrintPseudonyms.Victim>(), new Dictionary<Guid, Guid>());

    private readonly IReadOnlyDictionary<Guid, PrintPseudonyms.Victim> _victims;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly IReadOnlyList<ProtectedTerm> _terms;

    internal PseudonymSubstitution(IReadOnlyDictionary<Guid, PrintPseudonyms.Victim> victims, IReadOnlyDictionary<Guid, Guid> survivorOf)
    {
        _victims = victims;
        _survivorOf = survivorOf;
        _terms = victims.Values.SelectMany(v => v.Terms).ToList();
    }

    /// <summary>What a row prints for a pseudonym victim's date of birth, address or telephone number.</summary>
    public const string WithheldCell = "Withheld";

    /// <summary>A pseudonym as a row prints it in place of the name, marked so nobody takes it for the name.</summary>
    public static string Named(string pseudonym) => $"{pseudonym} (pseudonym)";

    /// <summary>
    /// A pseudonym the caller may see replaced a victim's name on the output, so a print carries the pseudonym notice. An
    /// output whose only protected victims are on incidents hidden from the caller says nothing of a pseudonym.
    /// </summary>
    public bool ShowsPseudonym => _victims.Values.Any(v => v.ShowsPseudonym);

    /// <summary>
    /// What a row prints in place of the name of the person <paramref name="nameId"/> names, resolved through merges: their
    /// pseudonym, marked, or <see cref="PrintPseudonyms.NameWithheld"/>; null when they have no pseudonym here.
    /// </summary>
    public string? NameCell(Guid? nameId) =>
        nameId is { } id && _victims.TryGetValue(_survivorOf.GetValueOrDefault(id, id), out var victim) ? victim.NameCell : null;

    /// <summary>The text with the victims' names, phones and street lines replaced; null stays null.</summary>
    public string? Text(string? text) => text is null || _terms.Count == 0 ? text : PseudonymText.Substitute(text, (IReadOnlyCollection<ProtectedTerm>)_terms);
}
