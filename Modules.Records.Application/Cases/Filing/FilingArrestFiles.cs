using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// The files on the arrests a filing is about, which its packet does not send: a packet holds the case's and its incident's (roadmap
/// 1.8, D26). Whoever files is told how many it leaves out, the officer's statement excepts them, and the prosecutor is told to ask.
/// </summary>
/// <param name="Arrests">The arrests with files that the reader may see, by number: the one the filing names, and its defendant's others on the incident.</param>
/// <param name="HasUnread">
/// An arrest of the defendant on the incident that the reader may not see has files. It is told of without its type or a count, as a
/// refused close tells of one (roadmap 1.3): the officer must not certify that everything was sent.
/// </param>
internal sealed record FilingArrestFiles(IReadOnlyList<FilingPacketArrestFiles> Arrests, bool HasUnread)
{
    public int Count => Arrests.Sum(a => a.Count);

    /// <summary>On the packet's cover: "Arrest 26-000123 has 2 files of its own, which are not in this packet. Ask the agency for them."</summary>
    public IEnumerable<string> Notices()
    {
        foreach (var a in Arrests)
            yield return $"Arrest {a.ArrestNumber} has {(a.Count == 1 ? "1 file of its own, which is" : $"{a.Count} files of its own, which are")} not in this packet. Ask the agency for {(a.Count == 1 ? "it" : "them")}.";
        if (HasUnread)
            yield return "Files on a record that the officer who made this packet cannot read are not in it. Ask the agency for them.";
    }

    /// <summary>
    /// In the filing's statement, so the officer does not certify that everything was disclosed when the cover says otherwise:
    /// ", except 2 files of arrest 26-000123, which are not in this packet". Empty when there are none.
    /// </summary>
    public string Except()
    {
        var left = Arrests.Select(a => $"{(a.Count == 1 ? "1 file" : $"{a.Count} files")} of arrest {a.ArrestNumber}").ToList();
        if (HasUnread)
            left.Add("files on a record that I cannot read");
        return left.Count == 0 ? string.Empty : $", except {string.Join(" and ", left)}, which {(Count == 1 && !HasUnread ? "is" : "are")} not in this packet";
    }
}

/// <summary>Every arrest of an incident, and every one its case's filings name, that has files: read once for all the filings.</summary>
internal sealed class IncidentArrestFiles
{
    private readonly IReadOnlyList<Seen> _seen;
    private readonly HashSet<Guid> _peopleOfUnread;

    private IncidentArrestFiles(IReadOnlyList<Seen> seen, HashSet<Guid> peopleOfUnread) => (_seen, _peopleOfUnread) = (seen, peopleOfUnread);

    /// <param name="IsDefendants">It speaks for its person on a filing that does not name it: it is on the incident, and no court sealed it.</param>
    private sealed record Seen(Guid ArrestId, string ArrestNum, Guid? NameId, bool IsDefendants, int Count);

    /// <summary>Those that bear on <paramref name="filing"/>: of the arrest it names, and of its defendant's arrests on the incident.</summary>
    public FilingArrestFiles For(CaseFiling filing) => new(
        _seen.Where(a => a.ArrestId == filing.ArrestId || (a.IsDefendants && a.NameId == filing.DefendantNameId))
            .Select(a => new FilingPacketArrestFiles(a.ArrestId, a.ArrestNum, a.Count)).ToList(),
        _peopleOfUnread.Contains(filing.DefendantNameId));

    public static async Task<IncidentArrestFiles> ReadAsync(
        IApplicationDbContext db, Guid incidentId, IEnumerable<Guid?> namedArrests, CancellationToken cancellationToken)
    {
        var onIncident = (await db.IncidentArrestLinks.AsNoTracking().Where(l => l.IncidentId == incidentId)
            .Select(l => l.ArrestId).ToListAsync(cancellationToken)).ToHashSet();
        var candidates = namedArrests.OfType<Guid>().Union(onIncident).ToList();
        var counts = await db.Attachments.AsNoTracking()
            .Where(f => f.OwnerType == AttachmentOwnerTypes.Arrest && candidates.Contains(f.OwnerId))
            .GroupBy(f => f.OwnerId)
            .Select(g => new { ArrestId = g.Key, Files = g.Count() })
            .ToDictionaryAsync(g => g.ArrestId, g => g.Files, cancellationToken);
        if (counts.Count == 0)
            return new IncidentArrestFiles([], []);

        // Of a sealed arrest nothing is told beside it, to its custodian either (3.3 D25): only a filing that names it speaks of it.
        var withFiles = counts.Keys.ToList();
        var sealedArrests = await SealedRecords.Ids(db).Where(id => withFiles.Contains(id)).ToListAsync(cancellationToken);
        var tellable = withFiles.Where(onIncident.Contains).Except(sealedArrests).ToHashSet();

        var seen = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(a => withFiles.Contains(a.Id))
            .Select(a => new { a.Id, a.ArrestNum, a.NameId })
            .ToListAsync(cancellationToken);

        // One the reader may not see is read to decide what the officer can certify, and never shown. A filing that names it is
        // refused (CaseFilingSupport.HiddenArrest).
        var unseen = tellable.Except(seen.Select(a => a.Id)).ToList();
        var people = unseen.Count == 0 ? [] : await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => unseen.Contains(a.Id) && !a.IsDeleted && a.NameId != null)
            .Select(a => a.NameId!.Value)
            .ToListAsync(cancellationToken);

        return new IncidentArrestFiles(
            seen.OrderBy(a => a.ArrestNum, StringComparer.Ordinal)
                .Select(a => new Seen(a.Id, a.ArrestNum, a.NameId, tellable.Contains(a.Id), counts[a.Id])).ToList(),
            people.ToHashSet());
    }
}
