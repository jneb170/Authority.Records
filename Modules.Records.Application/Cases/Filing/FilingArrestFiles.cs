using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>An arrest with files of its own, which a filing does not send.</summary>
internal sealed record FilingArrestFiles(Guid ArrestId, string ArrestNum, Guid? NameId, int Count)
{
    /// <summary>Whether they bear on <paramref name="filing"/>: it names the arrest, or the arrest is of its defendant.</summary>
    public bool BearOn(CaseFiling filing) => ArrestId == filing.ArrestId || NameId == filing.DefendantNameId;

    /// <summary>
    /// The files on the arrests of the incident, and on those the filings name, that the caller may see, by arrest number. A packet
    /// holds the case's and its incident's files (roadmap 1.8, D26), so whoever files is told how many it leaves out, the officer's
    /// statement excepts them, and the prosecutor is told to ask for them.
    /// </summary>
    public static async Task<IReadOnlyList<FilingArrestFiles>> ReadAsync(
        IApplicationDbContext db, Guid incidentId, IEnumerable<Guid?> namedArrests, CancellationToken cancellationToken)
    {
        if (!db.Access.CanReadArrests)
            return [];
        var named = namedArrests.OfType<Guid>().Distinct().ToList();
        var arrests = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(a => named.Contains(a.Id) || db.IncidentArrestLinks.Any(l => l.IncidentId == incidentId && l.ArrestId == a.Id))
            .Select(a => new
            {
                a.Id, a.ArrestNum, a.NameId,
                Files = db.Attachments.Count(f => f.OwnerType == AttachmentOwnerTypes.Arrest && f.OwnerId == a.Id),
            })
            .Where(a => a.Files > 0)
            .ToListAsync(cancellationToken);
        return arrests.OrderBy(a => a.ArrestNum, StringComparer.Ordinal)
            .Select(a => new FilingArrestFiles(a.Id, a.ArrestNum, a.NameId, a.Files)).ToList();
    }

    /// <summary>On the packet's cover: "Arrest 26-000123 has 2 files of its own, which are not in this packet. Ask the agency for them."</summary>
    public string Notice() =>
        $"Arrest {ArrestNum} has {(Count == 1 ? "1 file of its own, which is" : $"{Count} files of its own, which are")} not in this packet. Ask the agency for {(Count == 1 ? "it" : "them")}.";

    /// <summary>
    /// In the filing's statement, so the officer does not certify that everything was disclosed when the cover says otherwise:
    /// ", except 2 files of arrest 26-000123, which are not in this packet". Empty when there are none.
    /// </summary>
    public static string Except(IReadOnlyList<FilingArrestFiles> arrests) => arrests.Count == 0
        ? string.Empty
        : $", except {string.Join(" and ", arrests.Select(a => $"{(a.Count == 1 ? "1 file" : $"{a.Count} files")} of arrest {a.ArrestNum}"))}, which {(arrests.Sum(a => a.Count) == 1 ? "is" : "are")} not in this packet";
}
