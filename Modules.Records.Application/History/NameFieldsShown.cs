using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// What the own fields of a name show once an order has taken, given, closed or opened some of what its history says (roadmap 1.29, D12). Only what the record shows
/// because of such a fact is chosen again: a field that shows something else is left as it is, also where it shows less than its newest fact says, as an order changes
/// no more of a person's record than it must.
/// </summary>
public static class NameFieldsShown
{
    /// <summary>Without them there is no record: where nothing else is left to say, they stay.</summary>
    private static readonly string[] NeverBlank = [nameof(Name.NameType), nameof(Name.LastOrBusinessName)];

    private static readonly IReadOnlySet<Guid> NoReports = new HashSet<Guid>();

    /// <summary>The properties that the duplicate scan compares two records by (<see cref="Modules.Records.Domain.Matching.NameMatchProfile"/>).</summary>
    public static readonly IReadOnlySet<string> MatchedOn = new HashSet<string>(
        [
            nameof(Name.NameType), nameof(Name.LastOrBusinessName), nameof(Name.FirstName), nameof(Name.DateOfBirth), nameof(Name.SexId), nameof(Name.DriversLicenseNumber),
            nameof(Name.DriversLicenseStateId), nameof(Name.FbiNumber), nameof(Name.SocialSecurityNumber), nameof(Name.PrimaryPhone), nameof(Name.WorkPhone),
            nameof(Name.OtherPhone), nameof(Name.PrimaryLocationId), nameof(Name.SecondaryLocationId), nameof(Name.IsUnidentified),
        ], StringComparer.Ordinal);

    /// <summary>What says something only beside a number, by its property: it goes with the number, and stays with one that stays.</summary>
    private static readonly IReadOnlyDictionary<string, string> Beside = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [nameof(Name.DriversLicenseStateId)] = nameof(Name.DriversLicenseNumber), [nameof(Name.PrimaryPhoneExtension)] = nameof(Name.PrimaryPhone),
        [nameof(Name.WorkPhoneExtension)] = nameof(Name.WorkPhone), [nameof(Name.OtherPhoneExtension)] = nameof(Name.OtherPhone),
    };

    /// <summary>The field that a property of a name is in.</summary>
    public static IndexFactField FieldOf(string property) =>
        NameValueOrigins.FieldOf(property) ?? throw new ArgumentException($"{property} is no field of a name that keeps a history.", nameof(property));

    /// <summary>
    /// The parts of what a fact says that one of the proposals said, by their property. A fact that took one part from a proposal names it, whoever typed the others, and says
    /// nothing of which: the rest is not the proposal's.
    /// </summary>
    public static IReadOnlySet<string> ProposedParts(IndexFact fact, IReadOnlyCollection<NameProposedValues> proposals)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(proposals);

        var field = IndexFactCatalog.Find(MasterIndexTypes.Name, fact.Field)!;
        var said = field.PartsOf(fact.Value, fact.Text);
        var proposed = field.Parts.Where(p => said.TryGetValue(p.Property, out var value)
            && proposals.Any(values => IndexFactCatalog.Write(p.Kind, NameProposalOrigins.ProposedFor(values, p.Property)) == value)).Select(p => p.Property).ToHashSet(StringComparer.Ordinal);
        return said.Keys.Where(p => proposed.Contains(Beside.TryGetValue(p, out var number) && said.ContainsKey(number) ? number : p)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>What changes of the record, by property, as a fact writes it; null where the property is emptied.</summary>
    /// <param name="shows">What the record holds in a property.</param>
    /// <param name="facts">All of the record itself, those that go among them; those of its detail rows are not looked at.</param>
    /// <param name="taken">The facts that go.</param>
    /// <param name="onlyForItsMerge">
    /// Those of them that go with their merge and for no other reason. What a record went back to when a merge was undone names that merge, and is the record's own:
    /// it stays on the record though the fact goes.
    /// </param>
    /// <param name="onlyForItsProposal">
    /// Those of them that go with what an entry had proposed and for no other reason, each with the parts that are the proposal's (<see cref="ProposedParts"/>): what somebody
    /// typed beside them stays on the record.
    /// </param>
    /// <param name="sealedReports">See <see cref="IndexFactOrder.SealedReportsAsync(Abstractions.IApplicationDbContext, IEnumerable{IndexFact}, CancellationToken)"/>.</param>
    public static IReadOnlyDictionary<string, string?> AfterRemoval(
        Func<string, object?> shows, IEnumerable<IndexFact> facts, IReadOnlySet<Guid> taken, IReadOnlySet<Guid> onlyForItsMerge,
        IReadOnlyDictionary<Guid, IReadOnlySet<string>> onlyForItsProposal, IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(shows);
        ArgumentNullException.ThrowIfNull(taken);
        ArgumentNullException.ThrowIfNull(onlyForItsMerge);
        ArgumentNullException.ThrowIfNull(onlyForItsProposal);

        var again = new Dictionary<string, string?>(StringComparer.Ordinal);
        var byField = OfTheRecord(facts);
        foreach (var field in IndexFactCatalog.Of(typeof(Name)))
        {
            var said = byField[field.Key].ToList();
            if (!said.Exists(Goes))
                continue;
            var now = field.ValueOf(shows);
            var left = said.Where(f => !Goes(f)).ToList();
            var shown = Newest(said, sealedReports, days);
            // It can also show a value of an older day than its newest fact, which it never showed: that goes too, unless something that stays says it. What a sealed
            // report gave is asked as well: a name that was sealed by an earlier release can show it still.
            var isOfTaken = (shown is not null && Goes(shown) && Says(shown, now))
                || (!now.IsBlank && said.Exists(f => Goes(f) && IndexFactOrder.IsOpen(f, NoReports) && Says(f, now))
                    && !left.Exists(f => IndexFactOrder.IsOpen(f, sealedReports) && Says(f, now)));
            if (!isOfTaken)
                continue;
            var saying = said.Where(f => Goes(f) && Says(f, now)).ToList();
            Show(Newest(left, sealedReports, days), field, now, again,
                saying.TrueForAll(f => onlyForItsProposal.ContainsKey(f.Id)) ? saying.SelectMany(f => onlyForItsProposal[f.Id]).ToHashSet(StringComparer.Ordinal) : null);
        }
        return again;

        bool Goes(IndexFact fact) => taken.Contains(fact.Id) && !(fact.Kind == IndexFactKinds.Unmerged && onlyForItsMerge.Contains(fact.Id));
    }

    /// <summary>
    /// The values of a record that only what goes said, by property: whatever else keeps one of them for the record, to put it back one day, would bring back what an
    /// order took.
    /// </summary>
    /// <param name="facts">All of the record itself, those that go among them.</param>
    /// <param name="goes">Whether a fact goes and its value with it, in this property.</param>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> OnlyOfWhatGoes(IEnumerable<IndexFact> facts, Func<IndexFact, string, bool> goes)
    {
        ArgumentNullException.ThrowIfNull(goes);

        var gone = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var of in OfTheRecord(facts))
            if (IndexFactCatalog.Find(MasterIndexTypes.Name, of.Key) is { } field)
                foreach (var property in field.Parts.Select(p => p.Property))
                {
                    // What a merge brought and its undoing took back was never the record's own, so it does not say the value beside what goes.
                    var byGoing = of.Where(f => f.UndoneAtUtc is null || goes(f, property))
                        .ToLookup(f => goes(f, property), f => field.PartsOf(f.Value, f.Text).GetValueOrDefault(property));
                    var only = byGoing[true].OfType<string>().ToHashSet(StringComparer.Ordinal);
                    only.ExceptWith(byGoing[false].OfType<string>());
                    if (only.Count > 0)
                        gone.Add(property, only);
                }
        return gone;
    }

    /// <summary>
    /// What a line of an order that seals keeps of a property, for its lift, instead of a value that only what goes said: what the record would have shown by then
    /// without that value, the newest that was recorded before it and that nothing but this line closes. Null for nothing.
    /// </summary>
    /// <param name="kept">What the line keeps now, as a fact writes it.</param>
    /// <param name="goes">As of <see cref="OnlyOfWhatGoes"/>.</param>
    /// <param name="line">The line: what the field held before is closed with it (<see cref="IndexFact.ClosedByOrderLineId"/>), and opens with the lift.</param>
    public static string? KeptInstead(
        string property, string kept, IEnumerable<IndexFact> facts, Func<IndexFact, string, bool> goes, Guid line, IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(goes);

        var field = FieldOf(property);
        var said = OfTheRecord(facts)[field.Key].ToList();
        var until = said.Where(f => goes(f, property) && Part(f) == kept).Select(f => (DateTime?)f.RecordedAtUtc).Max();
        return IndexFactOrder.ByWhatTheRecordShows(
            said.Where(f => !goes(f, property) && f.RecordedAtUtc <= until && IndexFactOrder.IsOpen(f, sealedReports, line)), days).LastOrDefault() is { } newest ? Part(newest) : null;

        string? Part(IndexFact fact) => field.PartsOf(fact.Value, fact.Text).GetValueOrDefault(property);
    }

    /// <summary>
    /// What a merge noted down of a field of the surviving record, once an order took some of what its history says: undoing the merge goes by it, and would put back what
    /// went. A last name that the record had before gives way to the one it was given, as there is no record without one.
    /// </summary>
    /// <param name="gone">As of <see cref="OnlyOfWhatGoes"/>, of the survivor.</param>
    /// <returns>What it notes from then on; null where it stays as it is.</returns>
    public static (string? Previous, string? Merged)? NotedByMerge(
        string? property, string? previous, string? merged, IReadOnlyDictionary<string, IReadOnlySet<string>> gone)
    {
        ArgumentNullException.ThrowIfNull(gone);
        if (property is null || !gone.TryGetValue(property, out var only))
            return null;
        // What it gave is on the record no longer, so there is nothing to undo.
        if (IsGone(merged))
            return (null, null);
        return IsGone(previous) ? (NeverBlank.Contains(property) ? merged : null, merged) : null;

        bool IsGone(string? noted) => NameValueOrigins.AsFact(property, noted) is { } value && only.Contains(value);
    }

    /// <summary>
    /// What changes of the record once it was given facts that were another's, in a mistaken identity: one that is the newest is shown, where the record showed the one
    /// that was the newest before, or nothing. Where it shows less than that, it goes on doing so.
    /// </summary>
    /// <param name="facts">All of the record itself, those it was given among them.</param>
    /// <param name="given">The facts it was given.</param>
    /// <returns>As of <see cref="AfterRemoval"/>.</returns>
    public static IReadOnlyDictionary<string, string?> AfterGiven(
        Func<string, object?> shows, IEnumerable<IndexFact> facts, IReadOnlySet<Guid> given, IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(shows);
        ArgumentNullException.ThrowIfNull(given);

        var again = new Dictionary<string, string?>(StringComparer.Ordinal);
        var byField = OfTheRecord(facts);
        foreach (var field in IndexFactCatalog.Of(typeof(Name)))
        {
            var said = byField[field.Key].ToList();
            if (Newest(said, sealedReports, days) is not { } newest || !given.Contains(newest.Id))
                continue;
            var now = field.ValueOf(shows);
            if (Newest(said.Where(f => !given.Contains(f.Id)), sealedReports, days) is { } before ? Says(before, now) : now.IsBlank)
                Show(newest, field, now, again);
        }
        return again;
    }

    /// <summary>
    /// What changes of the record where seals were put on its reports or came off, of every field but those that a custodian decides (<see cref="OfSeals"/>): the newest
    /// value that no sealed report gave, or nothing where none is left. Where the same fact is the newest as before, the record keeps what it shows, unless only sealed
    /// reports say it: a value that somebody typed stands, also where it is what the sealed report had said.
    /// </summary>
    /// <param name="facts">All of the record itself.</param>
    /// <param name="sealedBefore">The reports that were sealed until now.</param>
    /// <param name="sealedNow">Those that are.</param>
    /// <returns>As of <see cref="AfterRemoval"/>.</returns>
    public static IReadOnlyDictionary<string, string?> AfterSeals(
        Func<string, object?> shows, IEnumerable<IndexFact> facts, IReadOnlySet<Guid> sealedBefore, IReadOnlySet<Guid> sealedNow, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(shows);
        ArgumentNullException.ThrowIfNull(sealedNow);

        var again = new Dictionary<string, string?>(StringComparer.Ordinal);
        var byField = OfTheRecord(facts);
        foreach (var field in IndexFactCatalog.Of(typeof(Name)).Where(f => !Decided.Contains(f.Key)))
        {
            var said = byField[field.Key].ToList();
            var (newest, now) = (Newest(said, sealedNow, days), field.ValueOf(shows));
            // The record can show a value of an older day than its newest fact, which it never showed (a late report, or one that a clerk moved here): a seal of the
            // report that gave it takes it off all the same.
            var isOnlyOfSealed = !now.IsBlank && said.Exists(f => Says(f, now) && (IsOf(f.SourceOwnerId) || IsOf(f.AlsoSourceOwnerId)))
                && !said.Exists(f => Says(f, now) && IndexFactOrder.IsOpen(f, sealedNow));
            if (Newest(said, sealedBefore, days)?.Id != newest?.Id || isOnlyOfSealed)
                Show(newest, field, now, again);
        }
        return again;

        bool IsOf(Guid? report) => report is { } id && sealedNow.Contains(id);
    }

    /// <summary>The fields whose value a custodian decides at a seal (roadmap 1.20 PR 7b; 1.29, D16): what a seal does with them is that decision.</summary>
    private static readonly List<string> Decided = CourtOrders.NameFields.Select(property => FieldOf(property).Key).ToList();

    /// <summary>The facts of the fields of names that a seal and its lift choose again (<see cref="AfterSeals"/>).</summary>
    public static IQueryable<IndexFact> OfSeals(this IQueryable<IndexFact> facts) =>
        facts.Where(f => f.SubjectType == MasterIndexTypes.Name && f.ItemId == null && !Decided.Contains(f.Field));

    private static ILookup<string, IndexFact> OfTheRecord(IEnumerable<IndexFact> facts) => facts.Where(f => f.ItemId is null).ToLookup(f => f.Field, StringComparer.Ordinal);

    private static IndexFact? Newest(IEnumerable<IndexFact> said, IReadOnlySet<Guid> sealedReports, IndexFactDays days) =>
        IndexFactOrder.ByWhatTheRecordShows(said.Where(f => IndexFactOrder.IsOpen(f, sealedReports)), days).LastOrDefault();

    /// <summary>Adds what differs between what <paramref name="newest"/> says and what the record holds now.</summary>
    /// <param name="only">The properties that are chosen again, where the others stay as they are. Null for all of them.</param>
    private static void Show(IndexFact? newest, IndexFactField field, IndexFactValue now, Dictionary<string, string?> again, IReadOnlySet<string>? only = null)
    {
        var parts = field.PartsOf(newest?.Value, newest?.Text);
        var chosen = field.Parts.Select(p => p.Property).Where(p => only is null || only.Contains(p)).ToList();
        if (chosen.Exists(p => NeverBlank.Contains(p) && !parts.ContainsKey(p)))
            return;
        var held = field.PartsOf(now);
        foreach (var property in chosen)
            if (parts.GetValueOrDefault(property) is var value && value != held.GetValueOrDefault(property))
                again[property] = value;
    }

    private static bool Says(IndexFact fact, IndexFactValue value) => fact.Value == value.Value && fact.Text == value.Text;
}
