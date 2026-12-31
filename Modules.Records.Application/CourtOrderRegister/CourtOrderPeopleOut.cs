using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A line of another order on a record that stays, out of which the order that is being carried out takes somebody.</summary>
/// <param name="Names">Every name record of whoever is taken out: what the line kept of one of them (B7) goes.</param>
/// <param name="IsTheirs">
/// Whether that is the person the other order is about: null where the register cannot be certain, and somebody has to say (<see cref="CourtOrder.SettlePerson"/>).
/// </param>
public sealed record CourtOrderPersonOutOf(Guid OrderId, Guid LineId, IReadOnlySet<Guid> Names, bool? IsTheirs);

/// <summary>
/// Whom the agency's other orders are about, on the records an order takes a person out of (roadmap 1.20 PR 10c; the owner's decision of 30 December 2026). An
/// earlier order that restricts or seals such a record then forgets that person, and never anybody else.
/// </summary>
public static class CourtOrderPeopleOut
{
    /// <summary>
    /// Read before anything is deleted, in system mode, with the records held: afterwards nothing says who was on them. A line that names its person is held
    /// against whoever is taken out, by the name records merged with theirs. Any other order has only what was typed of its subject. That is the person who is taken
    /// out where the name index matches them to it, by the rules the search for its records goes by, their date of birth is the one typed, and it matches nobody else
    /// on that record. It is somebody else where it matches only others there. In every other case the register cannot tell: a father and a son of one name, no date of
    /// birth, a name since changed.
    /// </summary>
    /// <param name="names">By line of <paramref name="order"/>, every name record of whoever it takes out of its record.</param>
    public static async Task<IReadOnlyList<CourtOrderPersonOutOf>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, ILookup<Guid, Guid> names, CancellationToken cancellationToken)
    {
        var taken = order.ScopeLines.Where(l => CourtOrders.TakesPersonOut(l.Disposition) && names[l.Id].Any())
            .ToDictionary(l => (l.RecordType, l.RecordId), l => names[l.Id].ToHashSet());
        if (taken.Count == 0)
            return [];
        var ids = taken.Keys.Select(r => r.RecordId).ToList();
        var others = await db.CourtOrders.AsNoTracking()
            .Where(o => o.AgencyId == order.AgencyId && o.Id != order.Id && o.ScopeLines.Any(l => ids.Contains(l.RecordId) && l.EndedAs != CourtOrders.EndedAsRemoved))
            .OrderBy(o => o.Id).ToListAsync(cancellationToken);
        // An open order is told by its own steps that somebody is not on a record any more.
        others.RemoveAll(o => o.CarriedOutAtUtc is null && o.IsOpen);
        if (others.Count == 0)
            return [];

        // A case names nobody by itself: whoever is on its report is on it.
        var reports = await CourtOrderInvolvements.IncidentsOfAsync(
            db, access, taken.Keys.Where(r => r.RecordType == CourtOrders.CaseRecord).Select(r => r.RecordId).ToList(), cancellationToken);
        var on = await CourtOrderNameFieldReading.NamesOnAsync(db, ids.Concat(reports.Values).Distinct().ToList(), cancellationToken);
        var people = taken.Values.SelectMany(n => n).Distinct().ToList();
        var births = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => people.Contains(n.Id) && n.DateOfBirth != null)
            .Select(n => new { n.Id, n.DateOfBirth }).ToDictionaryAsync(n => n.Id, n => DateOnly.FromDateTime(n.DateOfBirth!.Value), cancellationToken);

        var found = new List<CourtOrderPersonOutOf>();
        foreach (var other in others)
        {
            IReadOnlySet<Guid>? subject = null;
            foreach (var line in other.ScopeLines.Where(l => !l.IsEndedAsRemoved && taken.ContainsKey((l.RecordType, l.RecordId))))
            {
                var gone = taken[(line.RecordType, line.RecordId)];
                bool? isTheirs;
                if (line.PersonNameId is { } person)
                    isTheirs = gone.Contains(person);
                // An order the register no longer knows the person of, or that was written again from the journal, says nobody's name.
                else if (line.IsPersonOut || other.SubjectName.Length == 0)
                    isTheirs = false;
                else
                {
                    subject ??= await CourtOrderCandidateSearch.PersonAsync(db, access, other.JurisdictionId, other, cancellationToken, evenSealed: true);
                    var there = on.GetValueOrDefault(reports.TryGetValue(line.RecordId, out var report) ? report : line.RecordId) ?? [];
                    var matchesOthers = there.Any(n => subject.Contains(n) && !gone.Contains(n));
                    isTheirs = !gone.Overlaps(subject) ? (matchesOthers ? false : (bool?)null)
                        : !matchesOthers && other.SubjectDateOfBirth is { } birth && gone.Any(n => subject.Contains(n) && births.TryGetValue(n, out var born) && born == birth) ? true
                        : null;
                }
                found.Add(new CourtOrderPersonOutOf(other.Id, line.Id, gone, isTheirs));
            }
        }
        return found;
    }

    /// <summary>
    /// Whether the caller may be told that a later order may have taken the person out of a record (PR 10c). That it asks at all says that somebody was taken out of
    /// that record, and only an order does so: it is for whoever reads name records and is kept from no victim's name in the agency, as the lines of the later
    /// order themselves are (<see cref="CourtOrderRules.KeptSinceCarriedOutAsync"/>). Everybody else is told nothing, not that there is something, and no count.
    /// </summary>
    public static async Task<bool> MayBeAskedAsync(IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken) =>
        access.CanReadNames && await CourtOrderRules.SeesEveryVictimAsync(db, user, access, cancellationToken);

    /// <summary>
    /// The orders that wait for somebody to say whether their person is still on a record, of those that this caller can answer for: they read every such line
    /// (<see cref="MayBeAskedAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ToCheckAsync(IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken)
    {
        if (!await MayBeAskedAsync(db, user, access, cancellationToken))
            return [];
        var orders = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .Where(o => o.ScopeLines.Any(l => l.PersonGone == CourtOrders.PersonInDoubt)).ToListAsync(cancellationToken);
        var answered = new List<Guid>();
        foreach (var order in orders)
        {
            var readable = await CourtOrderRules.ReadableLinesAsync(db, user, access, order, cancellationToken);
            if (order.ScopeLines.Where(l => l.IsPersonInDoubt).All(l => readable.Contains(l.Id)))
                answered.Add(order.Id);
        }
        return answered;
    }
}
