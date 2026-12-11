using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1.11, D6: the chain of custody is append-only, and an evidence item is never deleted. Run first in every save of
/// <see cref="AppDbContext"/>, before anything is written, with no exemption (D28 adds a checked one with 3.3's executor): a
/// tracked change that would update or delete an append-only row, or delete, soft delete or rewrite what an evidence item is,
/// fails the whole save. Bulk SQL (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>, raw SQL) bypasses the tracker: the source scan and
/// the PostgreSQL triggers of PR 3a's second part catch it.
/// </summary>
/// <remarks>
/// Later PRs add their insert-only types (holds and releases in PR 4, sign-offs, decisions and outcomes in PR 5a, inventory lines
/// in PR 6) to <see cref="AppendOnlyTypes"/>, and their never-deleted types to <see cref="NeverDeletedTypes"/>.
/// </remarks>
internal static class EvidenceAppendOnlyGuard
{
    /// <summary>Rows inserted once and never updated or deleted.</summary>
    internal static readonly IReadOnlySet<Type> AppendOnlyTypes = new HashSet<Type>
    {
        typeof(EvidenceCustodyEvent),
    };

    /// <summary>Rows never deleted or soft deleted; their state columns change only with an event of their own.</summary>
    internal static readonly IReadOnlySet<Type> NeverDeletedTypes = new HashSet<Type>
    {
        typeof(EvidenceItem),
    };

    /// <summary>
    /// What an evidence item is, fixed when it is taken in (D1, D3, D4): its tenant, tag, property item, report entry and
    /// submitter. Its intake copy is an owned row of its own, refused below as a whole.
    /// </summary>
    internal static readonly IReadOnlyList<string> FixedItemProperties =
    [
        nameof(EvidenceItem.JurisdictionId),
        nameof(EvidenceItem.AgencyId),
        nameof(EvidenceItem.OwningUnitId),
        nameof(EvidenceItem.TagNumber),
        nameof(EvidenceItem.PropertyItemId),
        nameof(EvidenceItem.OwnerType),
        nameof(EvidenceItem.OwnerId),
        nameof(EvidenceItem.ReportItemNumber),
        nameof(EvidenceItem.SubmittedByUserId),
        nameof(EvidenceItem.SubmittedByName),
        nameof(EvidenceItem.SubmittedByNumber),
        nameof(EvidenceItem.SubmittedAtUtc),
    ];

    /// <summary>
    /// The item's columns that change without a custody event: its notes (D4) and what the save itself stamps (versions, who
    /// changed it). Every other column of an item is its state, which moves only with an event (D25).
    /// </summary>
    internal static readonly IReadOnlySet<string> ChangedWithoutAnEvent = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(EvidenceItem.Notes),
        nameof(AggregateRoot.Version),
        nameof(AggregateRoot.RowVersion),
        nameof(AggregateRoot.ModifiedAt),
        nameof(AggregateRoot.ModifiedBy),
    };

    /// <summary>
    /// Refuses the save when it would change the chain of custody other than by adding to it, and returns the custody events it
    /// adds: the context refuses the save unless each has its change row, with its digest (D21).
    /// </summary>
    public static IReadOnlyCollection<Guid> Apply(ChangeTracker tracker)
    {
        var added = CheckEventsMoveWithTheirItems(tracker);

        foreach (var entry in tracker.Entries())
        {
            if (entry.State is not (EntityState.Modified or EntityState.Deleted))
                continue;

            var type = entry.Metadata.ClrType;
            if (AppendOnlyTypes.Contains(type))
                throw Refused($"An entry of the chain of custody ({type.Name}) is never changed or deleted; record a correction instead.");

            if (entry.Metadata.IsOwned() && entry.Metadata.FindOwnership()?.PrincipalEntityType.ClrType is { } owner
                && NeverDeletedTypes.Contains(owner))
                throw Refused($"What an {owner.Name} recorded at intake is never changed.");

            if (!NeverDeletedTypes.Contains(type))
                continue;
            if (entry.State == EntityState.Deleted)
                throw Refused($"An {type.Name} is never deleted; its custody ends by a disposition.");
            if (entry.Property(nameof(AggregateRoot.IsDeleted)) is { IsModified: true, CurrentValue: true })
                throw Refused($"An {type.Name} is never soft deleted; its custody ends by a disposition.");
            if (FixedItemProperties.FirstOrDefault(p => entry.Property(p).IsModified && !Equals(entry.Property(p).OriginalValue, entry.Property(p).CurrentValue)) is { } changed)
                throw Refused($"An {type.Name}'s {changed} is fixed when it is taken in.");
        }
        return added;
    }

    /// <summary>
    /// D25: an item's state moves only with its events, in the same save. Each custody event added is one of the events its item,
    /// tracked in this save, has just recorded (its sequence between the item's last sequence before the save and after it); each
    /// item whose last sequence moved adds every event in between; and an item whose state columns changed with no new event is
    /// refused.
    /// </summary>
    private static IReadOnlyCollection<Guid> CheckEventsMoveWithTheirItems(ChangeTracker tracker)
    {
        var addedEvents = tracker.Entries<EvidenceCustodyEvent>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();
        var added = addedEvents
            .GroupBy(e => e.EvidenceItemId)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Sequence).Order().ToList());

        foreach (var entry in tracker.Entries<EvidenceItem>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            var before = entry.State == EntityState.Added ? 0 : (int)entry.Property(nameof(EvidenceItem.LastSequence)).OriginalValue!;
            var after = entry.Entity.LastSequence;
            if (after < before)
                throw Refused("An evidence item's sequence never goes back (D9).");
            var recorded = added.Remove(entry.Entity.Id, out var sequences) ? sequences : [];
            if (!recorded.SequenceEqual(Enumerable.Range(before + 1, Math.Max(0, after - before))))
                throw Refused("An evidence item's state and its custody events are saved together, every event once (D25).");
            if (after == before && entry.State == EntityState.Modified
                && entry.Properties.FirstOrDefault(p => p.IsModified && !ChangedWithoutAnEvent.Contains(p.Metadata.Name)
                    && !Equals(p.OriginalValue, p.CurrentValue)) is { } changed)
                throw Refused($"An evidence item's {changed.Metadata.Name} changes only with a custody event (D25).");
        }

        if (added.Count > 0)
            throw Refused("A custody event is saved only with its item, whose state it moves (D25).");
        return addedEvents.Select(e => e.Id).ToList();
    }

    private static InvalidOperationException Refused(string message) => new(message);
}
