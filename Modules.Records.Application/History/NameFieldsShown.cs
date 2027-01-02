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
            nameof(Name.NameType), nameof(Name.LastOrBusinessName), nameof(Name.FirstName), nameof(Name.DateOfBirth), nameof(Name.DriversLicenseNumber),
            nameof(Name.DriversLicenseStateId), nameof(Name.FbiNumber), nameof(Name.SocialSecurityNumber), nameof(Name.PrimaryPhone), nameof(Name.WorkPhone),
            nameof(Name.OtherPhone), nameof(Name.PrimaryLocationId), nameof(Name.SecondaryLocationId), nameof(Name.IsUnidentified),
        ], StringComparer.Ordinal);

    /// <summary>The field that a property of a name is in.</summary>
    public static IndexFactField FieldOf(string property) =>
        NameValueOrigins.FieldOf(property) ?? throw new ArgumentException($"{property} is no field of a name that keeps a history.", nameof(property));

    /// <summary>What changes of the record, by property, as a fact writes it; null where the property is emptied.</summary>
    /// <param name="shows">What the record holds in a property.</param>
    /// <param name="facts">All of the record itself, those that go among them; those of its detail rows are not looked at.</param>
    /// <param name="taken">The facts that go.</param>
    /// <param name="onlyForItsMerge">
    /// Those of them that go with their merge and for no other reason. What a record went back to when a merge was undone names that merge, and is the record's own:
    /// it stays on the record though the fact goes.
    /// </param>
    /// <param name="sealedReports">See <see cref="IndexFactOrder.SealedReportsAsync(Abstractions.IApplicationDbContext, IEnumerable{IndexFact}, CancellationToken)"/>.</param>
    public static IReadOnlyDictionary<string, string?> AfterRemoval(
        Func<string, object?> shows, IEnumerable<IndexFact> facts, IReadOnlySet<Guid> taken, IReadOnlySet<Guid> onlyForItsMerge,
        IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(shows);
        ArgumentNullException.ThrowIfNull(taken);
        ArgumentNullException.ThrowIfNull(onlyForItsMerge);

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
            if (isOfTaken)
                Show(Newest(left, sealedReports, days), field, now, again);
        }
        return again;

        bool Goes(IndexFact fact) => taken.Contains(fact.Id) && !(fact.Kind == IndexFactKinds.Unmerged && onlyForItsMerge.Contains(fact.Id));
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
    private static void Show(IndexFact? newest, IndexFactField field, IndexFactValue now, Dictionary<string, string?> again)
    {
        var parts = field.PartsOf(newest?.Value, newest?.Text);
        if (field.Parts.Any(p => NeverBlank.Contains(p.Property) && !parts.ContainsKey(p.Property)))
            return;
        var held = field.PartsOf(now);
        foreach (var property in field.Parts.Select(p => p.Property))
            if (parts.GetValueOrDefault(property) is var value && value != held.GetValueOrDefault(property))
                again[property] = value;
    }

    private static bool Says(IndexFact fact, IndexFactValue value) => fact.Value == value.Value && fact.Text == value.Text;
}
