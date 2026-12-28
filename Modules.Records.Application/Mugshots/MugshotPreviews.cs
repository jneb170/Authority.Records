using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Mugshots;

/// <summary>
/// The photo a name's or an arrest's lists show (<c>PrimaryMugshotUrl</c> on their read models), worked out from the
/// mugshot links and mugshots as they stand. The projections (<c>NameReadModelSync</c>, <c>ArrestReadModelSync</c>)
/// and the read-model rebuild both take it from here, so they pick the same photo.
/// </summary>
public static class MugshotPreviews
{
    /// <summary>
    /// The owner's primary link, else the first by display order, else the earliest linked. Links that tie on all
    /// three are told apart by id, so that two reads of the same links always pick the same one: a read-model sync
    /// reads the photo twice and takes a different answer to mean that the links changed in between.
    /// </summary>
    public static MugshotLink? PrimaryLink(IEnumerable<MugshotLink> links) => links
        .OrderByDescending(l => l.IsPrimary)
        .ThenBy(l => l.DisplayOrder)
        .ThenBy(l => l.LinkedAtUtc)
        .ThenBy(l => l.Id)
        .FirstOrDefault();

    /// <summary>
    /// The address of the owner's preview photo, or null when it has none (or its photo was deleted). A name's is never one of a
    /// sealed record (3.3 D18; <see cref="SealedMugshots"/>), whoever reads: the row is the same for everybody.
    /// </summary>
    public static async Task<string?> PrimaryUrlAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var links = await db.MugshotLinks
            .AsNoTracking()
            .Where(l => l.OwnerType == ownerType && l.OwnerId == ownerId)
            .ToListAsync(cancellationToken);
        if (ownerType == MugshotOwnerTypes.Name && links.Count > 0)
        {
            var ids = links.Select(l => l.MugshotId).ToList();
            var ofSealed = await SealedMugshots.Ids(db).Where(id => ids.Contains(id)).ToListAsync(cancellationToken);
            links.RemoveAll(l => ofSealed.Contains(l.MugshotId));
        }
        if (PrimaryLink(links) is not { } primary)
            return null;

        return await db.Mugshots
            .AsNoTracking()
            .Where(m => m.Id == primary.MugshotId)
            .Select(m => m.PublicUrl)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The preview photo of every owner that has a link, keyed by owner type and id, for the rebuild.
    /// <paramref name="ofSealedRecords"/> are the photographs no name's row shows (<see cref="SealedMugshots.Ids"/>).
    /// </summary>
    public static IReadOnlyDictionary<(string OwnerType, Guid OwnerId), string?> PrimaryUrls(
        IEnumerable<MugshotLink> links, IEnumerable<Mugshot> mugshots, IReadOnlySet<Guid> ofSealedRecords)
    {
        var urlById = mugshots.ToDictionary(m => m.Id, m => m.PublicUrl);
        return links
            .Where(l => l.OwnerType != MugshotOwnerTypes.Name || !ofSealedRecords.Contains(l.MugshotId))
            .GroupBy(l => (l.OwnerType, l.OwnerId))
            .ToDictionary(
                g => g.Key,
                g => PrimaryLink(g) is { } primary ? urlById.GetValueOrDefault(primary.MugshotId) : null);
    }
}
