using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// What the screens of a record that must say whom it is about show of the incidents it came from (<see cref="ScreenPseudonyms.ForNaming"/>).
/// </summary>
internal sealed class NamingScreen
{
    /// <summary>The record came from no incident with a pseudonym in force, or the agency's screens show true names.</summary>
    public static readonly NamingScreen Nothing = new(ScreenSubstitution.Nothing, ScreenSubstitution.Nothing, new HashSet<Guid>());

    private readonly IReadOnlySet<Guid> _hidden;

    internal NamingScreen(ScreenSubstitution typed, ScreenSubstitution numbered, IReadOnlySet<Guid> hidden)
    {
        Typed = typed;
        Numbered = numbered;
        _hidden = hidden;
    }

    /// <summary>
    /// How what somebody typed on the record is shown: with the details of the incidents' other victims replaced, those of the people the record names
    /// as typed, and the number of an incident that it does not say it came from (<see cref="Hides(Guid)"/>) withheld.
    /// </summary>
    public ScreenSubstitution Typed { get; }

    /// <summary>How a number that somebody typed is shown, which can be the report's: as <see cref="Typed"/>, but nothing else in it is replaced.</summary>
    public ScreenSubstitution Numbered { get; }

    /// <summary>
    /// The record names a victim of this incident whose name is hidden from the caller there, so it does not say that it came from it: the two together
    /// would say whom the pseudonym stands for.
    /// </summary>
    public bool Hides(Guid incidentId) => _hidden.Contains(incidentId);

    /// <inheritdoc cref="Hides(Guid)"/>
    public bool HidesAny(IEnumerable<Guid> incidentIds) => _hidden.Overlaps(incidentIds);
}

internal sealed partial class ScreenPseudonyms
{
    /// <summary>
    /// What a record that names people to every reader shows of <paramref name="incidentIds"/>, the incidents it came from: a protection order, whose
    /// protected person an officer who enforces it has to know (Family Code 86.001), or a warrant, which commands the arrest of the person it names.
    /// A victim whom the record names is matched as anywhere else (<see cref="PseudonymSubstitution.VictimOf"/>). They stay named on it, and the incident
    /// is hidden instead (<see cref="NamingScreen.Hides"/>); any other victim is replaced in what was typed on it, without the pseudonym where the
    /// incident that gives it is hidden. For one who may see the names all is shown, and recorded on the audit row.
    /// </summary>
    /// <param name="people">Whom the record names, each to be asked about when the pseudonyms were loaded (<see cref="LoadAsync"/>).</param>
    /// <param name="courtWords">
    /// What the record says in the court's words, which are never changed. A victim whose whole name they give is named by it too. One of whom they tell something else, a
    /// street or a first name, hides the incident as well, but is replaced in what was typed like any other, save for what the words tell.
    /// </param>
    /// <param name="numbers">The incidents' numbers, their calls' among them, by their ids: what gives one away while the incident is hidden.</param>
    /// <param name="isTold">False where nothing is told yet, so that nothing is recorded.</param>
    public NamingScreen ForNaming(
        IEnumerable<Guid> incidentIds, IReadOnlyCollection<(Guid NameId, string? AsWritten, DateTime? Born)> people,
        IReadOnlyCollection<string?> courtWords, ILookup<Guid, string> numbers, bool isTold = true)
    {
        var ids = incidentIds.Where(_protecting.Contains).Distinct().ToList();
        if (ids.Count == 0)
            return NamingScreen.Nothing;
        var named = new HashSet<Guid>();
        var hidden = new HashSet<Guid>();
        foreach (var id in ids)
        {
            var on = _pseudonyms.For(id);
            if (_seenOn.Contains(id))
            {
                if (!isTold)
                    continue;
                var shown = For(id);
                foreach (var person in people)
                    shown.Person(person.NameId, person.AsWritten, person.Born);
                foreach (var words in courtWords)
                    shown.Text(words);
                continue;
            }
            var found = people.Select(p => on.VictimOf(p.NameId, p.AsWritten, p.Born)).OfType<PrintPseudonyms.Victim>().ToList();
            var here = found.Where(v => !v.IsPerhaps)
                .Concat(on.Victims.Where(v => courtWords.Any(w => PseudonymSubstitution.Names(v, w))))
                .Select(v => v.Person).ToHashSet();
            // Somebody who only can be the victim, by a name the victim had before, is withheld on the incident, so it is hidden here; but the record does not name the victim,
            // and everything of theirs stays replaced. The court's words can tell who somebody is without the name, by where they live. A word somebody else on the incident
            // has too tells nobody by itself.
            if (found.Count == 0 && here.Count == 0 && !on.Victims.Any(v => courtWords.Any(w => PseudonymSubstitution.Tells(v, w))))
                continue;
            hidden.Add(id);
            named.UnionWith(here);
        }
        // As the incidents that the record says it goes with know them: a pseudonym that only a hidden one gives would say which that is.
        var said = _pseudonyms.For(ids.Where(id => !hidden.Contains(id)).Cast<Guid?>()).Victims.ToDictionary(v => v.Person);
        var all = _pseudonyms.For(ids.Cast<Guid?>());
        var names = people.SelectMany(p => _pseudonyms.NamesOf(p.NameId).Append(p.AsWritten)).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
        var hiddenNumbers = hidden.SelectMany(id => numbers[id]).ToList();
        return new NamingScreen(
            new ScreenSubstitution(all.Naming(named, names, said, hiddenNumbers, courtWords), ids.All(_seenOn.Contains)),
            new ScreenSubstitution(PseudonymSubstitution.Withholding(hiddenNumbers), seesTrueName: false), hidden);
    }
}

/// <summary>
/// The victim pseudonyms on the incidents that some records came from, by the links each record holds: to an incident, to an arrest or a citation on
/// one, or to the case of one (<see cref="PrintPseudonyms.IncidentsOfLinksAsync"/>).
/// </summary>
internal sealed class TiedPseudonyms(
    ScreenPseudonyms screens, Func<string, Guid, IReadOnlyList<Guid>> incidentsOf, ILookup<Guid, string> numbers)
{
    /// <summary>
    /// The fewest letters and digits of a call's or a local number that is looked for in what was typed: a shorter one can be the number of a house, which an
    /// officer needs.
    /// </summary>
    private const int MinimumOtherNumberLength = 6;

    /// <param name="links">Every link that will be asked about.</param>
    /// <param name="asking"><inheritdoc cref="PrintPseudonyms.LoadAsync" path="/param[@name='asking']"/></param>
    public static async Task<TiedPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<(string RecordType, Guid RecordId)> links, IEnumerable<Guid> asking,
        CancellationToken cancellationToken)
    {
        var incidentsOf = await PrintPseudonyms.IncidentsOfLinksAsync(db, links, cancellationToken);
        var incidents = links.SelectMany(l => incidentsOf(l.RecordType, l.RecordId)).Cast<Guid?>().ToList();
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidents, cancellationToken, asking.Cast<Guid?>());
        var numbered = screens.IsEmpty
            ? []
            : await db.Incidents.AsNoTracking().ReadToDecide(db.Access).Where(i => incidents.Contains(i.Id))
                .Select(i => new { i.Id, i.IncidentNum, i.CFSNum, i.LocalNum }).ToListAsync(cancellationToken);
        var numbers = numbered
            .SelectMany(i => new[] { i.CFSNum, i.LocalNum }.Where(n => n.Count(char.IsAsciiLetterOrDigit) >= MinimumOtherNumberLength).Append(i.IncidentNum)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => (i.Id, Number: n)))
            .ToLookup(n => n.Id, n => n.Number);
        return new TiedPseudonyms(screens, incidentsOf, numbers);
    }

    public ScreenPseudonyms Screens => screens;

    /// <inheritdoc cref="ScreenPseudonyms.ForNaming"/>
    public NamingScreen ForNaming(
        IEnumerable<Guid> incidentIds, IReadOnlyCollection<(Guid NameId, string? AsWritten, DateTime? Born)> people,
        IReadOnlyCollection<string?> courtWords, bool isTold) => screens.ForNaming(incidentIds, people, courtWords, numbers, isTold);

    /// <summary>The incidents that the link leads to.</summary>
    public IReadOnlyList<Guid> IncidentsOf(string recordType, Guid recordId) => incidentsOf(recordType, recordId);

    /// <summary>The incidents that any of the links leads to.</summary>
    public IReadOnlyList<Guid> IncidentsOf(IEnumerable<(string RecordType, Guid RecordId)> links) =>
        links.SelectMany(l => incidentsOf(l.RecordType, l.RecordId)).Distinct().ToList();

    /// <summary>One of the links leads to an incident on which a victim's name is hidden from the caller, whoever it is.</summary>
    public bool HidesAnyone(IEnumerable<(string RecordType, Guid RecordId)> links) =>
        IncidentsOf(links).Any(incident => screens.For(incident) is { IsNothing: false, SeesTrueName: false });
}
