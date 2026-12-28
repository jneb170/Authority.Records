using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Printing;

/// <summary>
/// What a paper does with a record a court sealed (roadmap 1.20; 3.3 D18, amendment B9). Only its custodian of records can hold one, so
/// only their papers are asked. An internal print or an export of the one record says on each page that it is sealed, in place of what
/// <see cref="NondisclosureMarking"/> would say. A paper made to be read outside the agency is refused: marked it would tell its reader
/// of the seal, and unmarked it would hand the record on. A list leaves the record out, for the custodian too.
/// </summary>
internal static class SealedMarking
{
    public const string Sealed = "Sealed by court order";
    public const string CustodianOnly = "For the custodian of records only. Not for release.";

    /// <summary>The refusal of a paper that is read outside the agency.</summary>
    public const string OutwardCode = "sealed-record.outward-paper";

    public const string OutwardMessage =
        "A record on this paper is sealed by court order. This paper is made to be read outside the agency, so it is not made for a sealed record.";

    /// <summary>
    /// The line when any of the records is sealed, with the law the order rests on (the kind's own for a kind the state defines,
    /// else what the order cites, so no state's statute is printed for another state's agency: D33); else null. The caller holds only
    /// records the reader was shown. A case is sealed with its report.
    /// </summary>
    public static async Task<string?> ForRecordsAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var sealedIds = await SealedAmongAsync(db, recordIds, cancellationToken);
        if (sealedIds.Count == 0)
            return null;

        // Whoever holds the seal: an order that seals, or the order to destroy that lets the agency keep the record closed (D16, PR 7b-3).
        var orders = await db.CourtOrders.AsNoTracking().ReadToDecide(db.Access).SealHolders()
            .Where(h => sealedIds.Contains(h.RecordId))
            .Select(o => new { o.KindCode, o.Authority })
            .Distinct()
            .ToListAsync(cancellationToken);
        var laws = orders.Select(o => CourtOrderKinds.FindAny(o.KindCode)?.Authority ?? o.Authority).OfType<string>()
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return laws.Count == 0 ? $"{Sealed}. {CustodianOnly}" : $"{Sealed} ({string.Join("; ", laws)}). {CustodianOnly}";
    }

    /// <summary>
    /// Refuses a paper that is read outside the agency when any of the records it is about is sealed. Whoever is not the custodian was
    /// never shown such a record, so they are asked nothing here and are refused as for a record that does not exist, where they are.
    /// </summary>
    public static async Task RefuseOutwardAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if ((await SealedAmongAsync(db, recordIds, cancellationToken)).Count > 0)
            throw new DomainException(OutwardCode, OutwardMessage);
    }

    /// <summary>
    /// Those of the records that are sealed, a case by its report, for a reader who can hold a sealed record; nothing for anybody
    /// else, who was shown none.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> SealedAmongAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (recordIds.Count == 0 || access.SealedRecordsHidden)
            return [];
        var ids = recordIds.Distinct().ToList();
        var reports = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken);
        var asked = ids.Concat(reports.Select(c => c.IncidentId)).Distinct().ToList();
        var found = (await SealedRecords.Ids(db).Where(id => asked.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        return [.. ids.Where(id => found.Contains(id) || reports.Any(c => c.Id == id && found.Contains(c.IncidentId)))];
    }
}
