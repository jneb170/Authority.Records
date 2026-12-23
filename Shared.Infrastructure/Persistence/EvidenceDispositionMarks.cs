using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1.11, D14: a save that starts a hold on an item, gives it another class, custody reason or seizure basis, or finds it after it was missing, sets
/// aside what was signed off and approved about it on the open disposition request it is on, in the same save
/// (<see cref="EvidenceDispositionRequest.SetAside"/>).
/// </summary>
/// <remarks>
/// Here and not in each handler, for the reason <see cref="EvidenceHoldTokens"/> gives. The request's row version is written too: a sign-off
/// or a decision at the same moment conflicts, and is made by someone who has read what changed. Read past every query filter, as the save may
/// be the system's, and nothing read is shown.
/// </remarks>
internal static class EvidenceDispositionMarks
{
    /// <param name="held">The items a hold starts on in this save (<see cref="EvidenceHoldTokens"/>).</param>
    public static async Task ApplyAsync(AppDbContext db, IReadOnlySet<Guid> held, CancellationToken cancellationToken)
    {
        var changed = db.ChangeTracker.Entries<EvidenceItem>()
            .Where(e => e.State == EntityState.Modified
                && (Changed(e.Property(i => i.RetentionClass)) || Changed(e.Property(i => i.CustodyReason)) || Changed(e.Property(i => i.SeizureBasis))
                    || (e.Property(i => i.Status).OriginalValue == EvidenceStatus.Missing && e.Entity.Status != EvidenceStatus.Missing)))
            .Select(e => e.Entity.Id)
            .ToHashSet();
        var ids = held.Union(changed).ToList();
        if (ids.Count == 0)
            return;

        var rows = await db.Set<EvidenceDispositionItem>().IgnoreQueryFilters()
            .Where(i => i.State == EvidenceDispositionItemState.Open && ids.Contains(i.EvidenceItemId))
            .ToListAsync(cancellationToken);
        // One this save takes off its request is kept as it was.
        rows.RemoveAll(i => i.State != EvidenceDispositionItemState.Open);
        if (rows.Count == 0)
            return;
        var requestIds = rows.Select(i => i.EvidenceDispositionRequestId).Distinct().ToList();
        var requests = await db.Set<EvidenceDispositionRequest>().IgnoreQueryFilters()
            .Where(r => requestIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var row in rows)
        {
            var request = requests[row.EvidenceDispositionRequestId];
            // Keeping an item is what a hold asks for.
            if (request.Kind == EvidenceDispositionKind.Retain && !changed.Contains(row.EvidenceItemId))
                continue;
            request.SetAside(row, now);
            db.TouchConcurrencyToken(request);
        }
    }

    private static bool Changed<T>(PropertyEntry<EvidenceItem, T> property) =>
        !EqualityComparer<T>.Default.Equals(property.OriginalValue, property.CurrentValue);
}
