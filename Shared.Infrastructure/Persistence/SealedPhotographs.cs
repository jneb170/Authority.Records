using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The photograph a name's lists show, chosen again when a record is sealed or a seal is lifted (roadmap 1.20; 3.3 D18): it is never
/// one of a sealed record, and nothing about the name itself changes that would have its row written again. Run by
/// <see cref="RecordRestrictionStamper"/> in the save that writes the mark, so the name's row never points at the photograph afterwards.
/// </summary>
internal static class SealedPhotographs
{
    /// <summary>Writes the photograph of every name record that shares one with <paramref name="records"/>, read past every filter.</summary>
    public static async Task RefreshAsync(AppDbContext db, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return;
        var links = db.Set<MugshotLink>().IgnoreQueryFilters().AsNoTracking().Where(l => !l.IsDeleted);
        var photographs = links.Where(l => records.Contains(l.OwnerId)).Select(l => l.MugshotId);
        var names = await links.Where(l => l.OwnerType == MugshotOwnerTypes.Name && photographs.Contains(l.MugshotId))
            .Select(l => l.OwnerId).Distinct().ToListAsync(cancellationToken);
        if (names.Count == 0)
            return;

        var linksOfNames = await links.Where(l => l.OwnerType == MugshotOwnerTypes.Name && names.Contains(l.OwnerId)).ToListAsync(cancellationToken);
        var ids = linksOfNames.Select(l => l.MugshotId).Distinct().ToList();
        var ofSealed = await links
            .Where(l => ids.Contains(l.MugshotId) && db.Set<RestrictedRecord>()
                .Any(r => r.RecordId == l.OwnerId && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0 && r.RecordType != CourtOrders.NameRecord))
            .Select(l => l.MugshotId).ToHashSetAsync(cancellationToken);
        var mugshots = await db.Set<Mugshot>().IgnoreQueryFilters().AsNoTracking()
            .Where(m => ids.Contains(m.Id) && !m.IsDeleted).ToListAsync(cancellationToken);

        var shown = MugshotPreviews.PrimaryUrls(linksOfNames, mugshots, ofSealed);
        foreach (var name in names)
        {
            var url = shown.GetValueOrDefault((MugshotOwnerTypes.Name, name));
            await db.Set<NameReadModel>().IgnoreQueryFilters().Where(n => n.Id == name)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryMugshotUrl, url), cancellationToken);
        }
    }
}
