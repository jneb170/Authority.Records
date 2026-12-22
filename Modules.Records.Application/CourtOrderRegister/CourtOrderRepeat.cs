using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A record an order removes, by the scope line that names it.</summary>
public sealed record CourtOrderRemovedRecord(Guid LineId, string RecordType, Guid RecordId);

/// <summary>
/// What removing an order's records asks of this layer when no user sends it (roadmap 1.20 PR 4c, D29): a restored backup brought
/// them back, and the check after a restore removes them again. The command shares what is the same.
/// </summary>
public sealed class CourtOrderRepeat
{
    private readonly CourtOrder _order;
    private readonly IReadOnlyList<CourtOrderCopy> _copies;

    private CourtOrderRepeat(CourtOrder order, IReadOnlyList<CourtOrderCopy> copies) => (_order, _copies) = (order, copies);

    /// <summary>
    /// The order, when the backup holds it as it was just before it was carried out, with the list of the copies that left (D30),
    /// which is read before the records it is read from are removed again. Null for an order the backup does not hold, or holds as
    /// it was at another moment: what is true of it now is then a person's to say.
    /// </summary>
    /// <param name="access">Every record of the order's agency: the check works for nobody in particular.</param>
    public static async Task<CourtOrderRepeat?> FindAsync(
        IApplicationDbContext db, RecordAccess access, Guid orderId, IReadOnlyCollection<Guid> removedLines, TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        var order = await db.CourtOrders.FirstOrDefaultAsync(o => o.Id == orderId && o.AgencyId == access.AgencyId, cancellationToken);
        if (order is null || !order.WasCarriedOutAs(removedLines))
            return null;
        return new CourtOrderRepeat(order, await CourtOrderCopies.ReadAsync(db, access, order.ScopeLines, zone, cancellationToken));
    }

    /// <summary>Whether the backup holds the order as it was just before all of <paramref name="removedLines"/> were removed.</summary>
    public static async Task<bool> IsAsBeforeAsync(
        IApplicationDbContext db, RecordAccess access, Guid orderId, IReadOnlyCollection<Guid> removedLines, CancellationToken cancellationToken) =>
        await db.CourtOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId && o.AgencyId == access.AgencyId, cancellationToken) is { } order
        && order.WasCarriedOutAs(removedLines);

    /// <summary>Writes on the order what carrying it out wrote on it the first time. The caller saves.</summary>
    /// <param name="carriedOutAtUtc">When the journal says it was carried out.</param>
    public void Complete(IApplicationDbContext db, CourtOrderRemovalResult done, DateTime carriedOutAtUtc)
    {
        db.CourtOrderStoreCounts.AddRange(done.Counts);
        db.CourtOrderCopiesLeft.AddRange(CopiesLeft(_order.Id, _copies));
        _order.CarryOutAgain(done.Lines, carriedOutAtUtc);
    }

    internal static IEnumerable<CourtOrderCopyLeft> CopiesLeft(Guid orderId, IReadOnlyList<CourtOrderCopy> copies) =>
        copies.Select((c, i) => new CourtOrderCopyLeft(
            orderId, i, c.Kind, c.Recipient, c.On, c.Format, c.Reference, c.ByUserId, c.LineIds, c.IsOfIncident, c.OfIncidentId));

    /// <summary>
    /// Keeps a rebuild of the read models from starting while records are removed, which would write back what it had read of them;
    /// null when one is running now.
    /// </summary>
    public static IDisposable? TryHoldRebuilds(Guid jurisdictionId)
    {
        try
        {
            return RebuildReadModelsHandler.Begin(jurisdictionId);
        }
        catch (DomainException ex) when (ex.Code == RebuildReadModelsHandler.AlreadyRunningCode)
        {
            return null;
        }
    }

    /// <summary>Writes again the copies of the records that stay, in the transaction that removed the others.</summary>
    public static Task ResyncAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CourtOrderSurvivors survivors, CancellationToken cancellationToken) =>
        CourtOrderResync.RunAsync(db, jurisdictionId, agencyId, survivors, cancellationToken);

    /// <summary>For each arrest and citation removed, by its line, its person's name record and every record merged into it.</summary>
    public static async Task<ILookup<Guid, Guid>> PersonNamesAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderRemovedRecord> removed, CancellationToken cancellationToken)
    {
        List<Guid> Of(string type) => removed.Where(l => l.RecordType == type).Select(l => l.RecordId).ToList();
        var arrests = Of(CourtOrders.ArrestRecord);
        var citations = Of(CourtOrders.CitationRecord);
        var people = (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrests.Contains(a.Id) && a.NameId != null)
                .Select(a => new { a.Id, NameId = a.NameId!.Value }).ToListAsync(cancellationToken))
            .Concat(await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citations.Contains(c.Id) && c.DefendantNameId != null)
                .Select(c => new { c.Id, NameId = c.DefendantNameId!.Value }).ToListAsync(cancellationToken)).ToList();
        if (people.Count == 0)
            return Array.Empty<(Guid, Guid)>().ToLookup(x => x.Item1, x => x.Item2);
        var standing = (await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, people.Select(p => p.NameId).Distinct().ToList(), cancellationToken))
            .ToLookup(s => s.Value, s => s.Key);
        return people.SelectMany(p => standing[p.NameId].Append(p.NameId).Distinct()
                .Select(name => (Line: removed.First(l => l.RecordId == p.Id).LineId, Name: name)))
            .ToLookup(x => x.Line, x => x.Name);
    }
}
