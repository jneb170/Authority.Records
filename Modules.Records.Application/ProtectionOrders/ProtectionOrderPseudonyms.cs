using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>
/// Victim pseudonyms on protection orders (roadmap 1.27 and 1.18). An order names whom it protects to every reader of orders, because an officer who enforces
/// it has to know (Family Code 86.001; the owner's ruling of 7 December 2026), and its terms are the court's words: neither is ever replaced. So where somebody it
/// names is a victim with a pseudonym in force on the incident, or on an incident of the arrest, that it arose from, the order does not say which that was
/// (<see cref="ScreenPseudonyms.ForNaming"/>). What the agency typed on it about any other victim there is shown under the pseudonym, as on every screen.
/// </summary>
/// <remarks>
/// Whoever may change an order may be unable to open the incident, and is then told of no pseudonym (1.27, D26): what refuses a save speaks of someone who is
/// not shown.
/// </remarks>
internal sealed class ProtectionOrderPseudonyms
{
    /// <summary>The code of each refusal here.</summary>
    public const string HeldCode = "protection-order.pseudonym";

    /// <summary>Why a link is refused: the same answer whoever the order names, so that no guess at whom a pseudonym stands for is confirmed.</summary>
    public const string LinkMessage =
        "Someone on that record is not shown to you. Only a user who may see their name can link an order to it.";

    public const string UnlinkMessage =
        "Something on this order is kept from you, and this link is what keeps it so. Only a user who may see it can take the link away.";

    /// <summary>Why the people named, or the terms, are not changed: the same answer whoever is named, as <see cref="LinkMessage"/>.</summary>
    public const string PeopleMessage =
        "Someone on a record this order goes with is not shown to you. Only a user who may see their name can change whom the order names or its terms.";

    private readonly TiedPseudonyms _tied;

    private ProtectionOrderPseudonyms(TiedPseudonyms tied) => _tied = tied;

    /// <param name="alsoLinks">Links a save would add, to be asked about with <see cref="HidesAnyone(string, Guid)"/>.</param>
    public static async Task<ProtectionOrderPseudonyms> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<ProtectionOrder> orders, CancellationToken cancellationToken,
        IEnumerable<(string RecordType, Guid RecordId)>? alsoLinks = null) =>
        new(await TiedPseudonyms.LoadAsync(db, user, [.. orders.SelectMany(LinksOf), .. alsoLinks ?? []],
            orders.SelectMany(o => o.Parties).Select(p => p.NameId).Distinct(), cancellationToken));

    private static IEnumerable<(string RecordType, Guid RecordId)> LinksOf(ProtectionOrder order)
    {
        if (order.IncidentId is { } incident)
            yield return (InvolvementOwnerTypes.Incident, incident);
        if (order.ArrestId is { } arrest)
            yield return (InvolvementOwnerTypes.Arrest, arrest);
    }

    /// <summary>How the order is shown to the caller.</summary>
    /// <param name="isTold"><inheritdoc cref="ScreenPseudonyms.ForNaming" path="/param[@name='isTold']"/></param>
    public Shown For(ProtectionOrder order, bool isTold = true) => Under(order, _tied.IncidentsOf(LinksOf(order)), isTold);

    private Shown Under(ProtectionOrder order, IEnumerable<Guid> incidents, bool isTold = false) => new(_tied, _tied.ForNaming(incidents,
        order.Parties.Select(p => (p.NameId, p.NameAsOnOrder, (DateTime?)null)).ToList(), [order.OtherTerms, .. order.Conditions.Select(c => c.Details)], isTold));

    /// <summary>The record leads to an incident on which a victim's name is hidden from the caller.</summary>
    public bool HidesAnyone(string recordType, Guid recordId) => _tied.HidesAnyone([(recordType, recordId)]);

    /// <summary>As <see cref="HidesAnyone(string, Guid)"/>, of any record the order goes with.</summary>
    public bool HidesAnyone(ProtectionOrder order) => _tied.HidesAnyone(LinksOf(order));

    /// <summary>What an order shows one caller under the pseudonyms.</summary>
    internal sealed class Shown(TiedPseudonyms tied, NamingScreen screen)
    {
        /// <summary>The link leads to an incident that hides somebody the order names.</summary>
        public bool Hides(string recordType, Guid recordId) => screen.HidesAny(tied.IncidentsOf(recordType, recordId));

        /// <summary>What somebody at the agency typed.</summary>
        public string? Text(string? text) => screen.Typed.Text(text);

        /// <summary>
        /// What somebody typed of a change the court made to the order, of its service, or of his custody: as <see cref="Text"/>, but a street stays, which may be where he
        /// must not go or where he is.
        /// </summary>
        public string? Whereabouts(string? text) => screen.Typed.KeepingStreets.Text(text);

        /// <summary>Where the order was served: the address stays, for whoever serves it again.</summary>
        public string? Place(string? address) => screen.Typed.KeepingStreets.Address(address);

        /// <summary>A link of the order is not shown, or something typed on it is not as it stands.</summary>
        /// <param name="takeovers">Why its lock was taken over, which is kept beside it.</param>
        public bool Withholds(ProtectionOrder o, IEnumerable<string> takeovers)
        {
            if (LinksOf(o).Any(l => Hides(l.RecordType, l.RecordId)))
                return true;
            if (screen.Typed.IsNothing || screen.Typed.SeesTrueName)
                return false;
            var entries = o.ServiceEntries.Concat<ProtectionOrderHistoryEntry>(o.Modifications).Concat(o.CustodyNotices).Concat(o.Terminations);
            string?[] texts =
            [
                o.DeleteReason, .. entries.Select(e => e.WithdrawReason), .. o.ExpiryChanges.Select(c => c.Note), .. o.Terminations.Select(t => t.Note),
                .. o.RelatedOrders.Select(r => r.Note), .. takeovers,
            ];
            string?[] whereabouts = [.. o.Modifications.Select(m => m.Summary), .. o.ServiceEntries.Select(e => e.Notes), .. o.CustodyNotices.Select(n => n.Note)];
            return texts.Any(t => t != Text(t)) || whereabouts.Any(t => t != Whereabouts(t)) || o.ServiceEntries.Any(e => e.Place != Place(e.Place));
        }
    }

    /// <summary>
    /// Makes a <paramref name="change"/> to the order. While anybody is hidden from the caller on a record the order goes with, whom it names and the court's words
    /// stay as they are (<see cref="PeopleMessage"/>): the order would stop saying where it came from for the right name, and only for that.
    /// </summary>
    public static async Task ChangeAsync(
        IApplicationDbContext db, ICurrentUserContext user, ProtectionOrder order, Action change, CancellationToken cancellationToken)
    {
        var before = NamesAndTerms(order);
        change();
        if (!before.SetEquals(NamesAndTerms(order)) && (await LoadAsync(db, user, [order], cancellationToken)).HidesAnyone(order))
            throw new DomainException(HeldCode, PeopleMessage);
    }

    /// <summary>Line endings aside, which a form can change (<see cref="ScreenPseudonyms.Plain"/>).</summary>
    private static HashSet<string> NamesAndTerms(ProtectionOrder order) => order.Parties.Select(p => $"{p.Role}|{p.NameId}|{p.NameAsOnOrder}")
        .Concat(order.Conditions.Select(c => $"{c.ConditionId}|{ScreenPseudonyms.Plain(c.Details)}")).Append(ScreenPseudonyms.Plain(order.OtherTerms))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Of the links that the caller could be shown (<paramref name="shown"/>), those that they are, which a save may change, as
    /// <c>WarrantPseudonyms.LinksToChangeAsync</c> has it for a warrant's: refused where it names a record that hides anybody from them, unless they were shown the
    /// order linked to it, and where it takes away a link that keeps something typed on the order from them.
    /// </summary>
    public static async Task<(IReadOnlyDictionary<Guid, long> Incidents, IReadOnlyDictionary<Guid, long> Arrests)> LinksToChangeAsync(
        IApplicationDbContext db, ICurrentUserContext user, ProtectionOrder order,
        (IReadOnlyDictionary<Guid, long> Incidents, IReadOnlyDictionary<Guid, long> Arrests) shown, Guid? incidentId, Guid? arrestId,
        CancellationToken cancellationToken)
    {
        (string RecordType, Guid? Now, Guid? Sent, IReadOnlyDictionary<Guid, long> Shown)[] links =
        [
            (InvolvementOwnerTypes.Incident, order.IncidentId, incidentId, shown.Incidents),
            (InvolvementOwnerTypes.Arrest, order.ArrestId, arrestId, shown.Arrests),
        ];
        var pseudonyms = await LoadAsync(db, user, [order], cancellationToken,
            links.Where(l => l.Sent is not null).Select(l => (l.RecordType, l.Sent!.Value)));
        if (pseudonyms._tied.Screens.IsEmpty)
            return shown;
        var screen = pseudonyms.For(order, isTold: false);
        bool IsShown((string RecordType, Guid? Now, Guid? Sent, IReadOnlyDictionary<Guid, long> Shown) link) =>
            link.Now is { } id && link.Shown.ContainsKey(id) && !screen.Hides(link.RecordType, id);

        foreach (var link in links)
            if (link.Sent is { } id && !(id == link.Now && IsShown(link)) && pseudonyms.HidesAnyone(link.RecordType, id)
                // One that they cannot open is answered as any other they cannot.
                && (link.RecordType == InvolvementOwnerTypes.Incident
                    ? await db.Incidents.WhereVisibleTo(db.Access).AnyAsync(i => i.Id == id, cancellationToken)
                    : await db.Arrests.WhereVisibleTo(db.Access).AnyAsync(a => a.Id == id, cancellationToken)))
                throw new DomainException(HeldCode, LinkMessage);

        var taken = links.Where(l => IsShown(l) && l.Sent != l.Now).Select(l => (l.RecordType, l.Now!.Value)).ToList();
        var left = pseudonyms._tied.IncidentsOf(taken).Except(pseudonyms._tied.IncidentsOf(LinksOf(order).Except(taken))).ToList();
        if (left.Exists(incident => !pseudonyms._tied.Screens.For(incident).IsNothing))
        {
            var takeovers = (await LockTakeoverRows.ReasonsAsync(db, [order.Id], cancellationToken))[order.Id].ToList();
            if (left.Exists(incident => pseudonyms.Under(order, [incident]).Withholds(order, takeovers)))
                throw new DomainException(HeldCode, UnlinkMessage);
        }
        return (shown.Incidents.Where(l => !screen.Hides(InvolvementOwnerTypes.Incident, l.Key)).ToDictionary(),
            shown.Arrests.Where(l => !screen.Hides(InvolvementOwnerTypes.Arrest, l.Key)).ToDictionary());
    }

    /// <summary>
    /// What taking an arrest off <paramref name="incidentIds"/> asks of the orders that go with it, before the caller saves
    /// (<c>ArrestPseudonyms.LeaveIncidentsAsync</c>), as <c>WarrantPseudonyms.LeaveIncidentsAsync</c> asks it of the warrants. Any order holds the arrest on an incident
    /// that hides somebody from the caller, whomever it names: one that did so only where it does not say which arrest it came from would tell by it that it names
    /// the victim. No form sends back what was typed on an order, so none is stale.
    /// </summary>
    /// <returns>Whether an order holds the arrest where it is.</returns>
    public static async Task<bool> LeaveIncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid arrestId, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        // Whatever the caller can read, a deleted one too: it may be restored.
        var orders = await db.ProtectionOrders.ReadToDecide(db.Access).Where(o => o.ArrestId == arrestId).ToListAsync(cancellationToken);
        if (orders.Count == 0)
            return false;
        var pseudonyms = await LoadAsync(db, user, orders, cancellationToken, incidentIds.Select(id => (InvolvementOwnerTypes.Incident, id)));
        if (incidentIds.Any(id => pseudonyms.HidesAnyone(InvolvementOwnerTypes.Incident, id)))
            return true;
        foreach (var order in orders)
            db.TouchConcurrencyToken(order);
        return false;
    }
}
