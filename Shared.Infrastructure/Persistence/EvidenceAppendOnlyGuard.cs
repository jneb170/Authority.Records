using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1.11, D6: the chain of custody is append-only, and an evidence item is never deleted. Run first in every save of
/// <see cref="AppDbContext"/>, before anything is written, with no exemption (3.3's executor deletes, and takes a person out of a typed word, by SQL and never through a save; the
/// triggers have a checked exemption for each, <c>EvidenceCourtOrderExemption</c> and <c>EvidenceCourtOrderRedaction</c>): a
/// tracked change that would update or delete an append-only row, or delete, soft delete or rewrite what an evidence item is,
/// fails the whole save. Bulk SQL (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>, raw SQL) bypasses the tracker: the source scan and
/// the PostgreSQL triggers of PR 3a's second part catch it.
/// </summary>
/// <remarks>
/// A count (D19) is held the same way: its lines are insert-only and saved only with it, and once closed it never changes. So is a
/// disposition request (D14): the terms, sign-offs, decisions and outcomes on it are insert-only and saved only with it, an item on it ends
/// once, and once closed it never changes. Later PRs add their insert-only types to <see cref="AppendOnlyTypes"/>, and their never-deleted
/// types to <see cref="NeverDeletedTypes"/> with what is fixed of each.
/// </remarks>
internal static class EvidenceAppendOnlyGuard
{
    /// <summary>Rows inserted once and never updated or deleted.</summary>
    internal static readonly IReadOnlySet<Type> AppendOnlyTypes = new HashSet<Type>
    {
        typeof(EvidenceCustodyEvent),
        typeof(EvidenceInventoryLine),
        typeof(EvidenceHold),
        typeof(EvidenceHoldRelease),
        typeof(EvidenceDispositionTermsVersion),
        typeof(EvidenceDispositionSignOff),
        typeof(EvidenceDispositionDecision),
        typeof(EvidenceDispositionOutcome),
    };

    /// <summary>
    /// Rows never deleted or soft deleted: an item's state columns change only with an event of its own, a count's and a disposition
    /// request's only while it is open, and an item's on a request only to end it.
    /// </summary>
    internal static readonly IReadOnlySet<Type> NeverDeletedTypes = new HashSet<Type>
    {
        typeof(EvidenceItem),
        typeof(EvidenceInventory),
        typeof(EvidenceDispositionRequest),
        typeof(EvidenceDispositionItem),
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

    /// <summary>What a count is, fixed when it is opened (D19): its tenant, kind, location, people and what was expected.</summary>
    internal static readonly IReadOnlyList<string> FixedInventoryProperties =
    [
        nameof(EvidenceInventory.JurisdictionId),
        nameof(EvidenceInventory.AgencyId),
        nameof(EvidenceInventory.RecordNumber),
        nameof(EvidenceInventory.Kind),
        nameof(EvidenceInventory.LocationId),
        nameof(EvidenceInventory.LocationPath),
        nameof(EvidenceInventory.SubtreePath),
        nameof(EvidenceInventory.OpenedByUserId),
        nameof(EvidenceInventory.OpenedByName),
        nameof(EvidenceInventory.OpenedAtUtc),
        nameof(EvidenceInventory.ConductorUserId),
        nameof(EvidenceInventory.ConductorName),
        nameof(EvidenceInventory.WitnessUserId),
        nameof(EvidenceInventory.WitnessName),
        nameof(EvidenceInventory.ExpectedCount),
    ];

    /// <summary>What a disposition request is, fixed when it is made (D14): its tenant, kind and who asked. Its terms are rows of their own.</summary>
    internal static readonly IReadOnlyList<string> FixedDispositionProperties =
    [
        nameof(EvidenceDispositionRequest.JurisdictionId),
        nameof(EvidenceDispositionRequest.AgencyId),
        nameof(EvidenceDispositionRequest.RecordNumber),
        nameof(EvidenceDispositionRequest.Kind),
        nameof(EvidenceDispositionRequest.RequestedByUserId),
        nameof(EvidenceDispositionRequest.RequestedByName),
        nameof(EvidenceDispositionRequest.RequestedAtUtc),
    ];

    /// <summary>What an item on a request is: everything but what happened to it there and how it ended.</summary>
    internal static readonly IReadOnlyList<string> FixedDispositionItemProperties =
    [
        nameof(EvidenceDispositionItem.JurisdictionId),
        nameof(EvidenceDispositionItem.AgencyId),
        nameof(EvidenceDispositionItem.EvidenceDispositionRequestId),
        nameof(EvidenceDispositionItem.EvidenceItemId),
        nameof(EvidenceDispositionItem.AddedAtUtc),
        nameof(EvidenceDispositionItem.AddedByUserId),
    ];

    /// <summary>What is said when one of <see cref="NeverDeletedTypes"/> is deleted or rewritten: how it ends, when it is fixed, and what is.</summary>
    private static (string Ends, string FixedWhen, IReadOnlyList<string> Fixed) About(Type type) =>
        type == typeof(EvidenceInventory) ? ("it is completed or cancelled", "opened", FixedInventoryProperties)
        : type == typeof(EvidenceDispositionRequest) ? ("it is cancelled", "made", FixedDispositionProperties)
        : type == typeof(EvidenceDispositionItem) ? ("it is taken off the request", "put on the request", FixedDispositionItemProperties)
        : ("its custody ends by a disposition", "taken in", FixedItemProperties);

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
    /// Whether a value that stands alone may not be written over: it is on a row that is never changed, was fixed at intake, or moves only
    /// with an event. What writes past the save (a court order's removal, roadmap 1.20) asks this before it changes a text.
    /// </summary>
    internal static bool IsFixed(IReadOnlyEntityType type, string property)
    {
        if (type.IsOwned() && type.FindOwnership()?.PrincipalEntityType is { } owner)
            return AppendOnlyTypes.Contains(owner.ClrType) || NeverDeletedTypes.Contains(owner.ClrType);
        return AppendOnlyTypes.Contains(type.ClrType)
            || NeverDeletedTypes.Contains(type.ClrType) && !(type.ClrType == typeof(EvidenceItem) && ChangedWithoutAnEvent.Contains(property));
    }

    /// <summary>
    /// Refuses the save when it would change the chain of custody other than by adding to it, and returns the custody events it
    /// adds: the context refuses the save unless each has its change row, with its digest (D21).
    /// </summary>
    public static IReadOnlyCollection<Guid> Apply(ChangeTracker tracker)
    {
        var added = CheckEventsMoveWithTheirItems(tracker);
        CheckLinesMoveWithTheirCounts(tracker);
        CheckDispositionsMoveWhole(tracker);

        foreach (var entry in tracker.Entries())
        {
            if (entry.State is not (EntityState.Modified or EntityState.Deleted))
                continue;

            var type = entry.Metadata.ClrType;
            if (AppendOnlyTypes.Contains(type))
                throw Refused(type == typeof(EvidenceInventoryLine)
                    ? "A line of an evidence count is never changed or deleted; scan the tag again."
                    : type == typeof(EvidenceHold) || type == typeof(EvidenceHoldRelease)
                    ? $"An {type.Name} is never changed or deleted; lift the hold, or place another."
                    : type != typeof(EvidenceCustodyEvent)
                    ? $"An {type.Name} is never changed or deleted; it stays on file with its request."
                    : $"An entry of the chain of custody ({type.Name}) is never changed or deleted; record a correction instead.");

            if (entry.Metadata.IsOwned() && entry.Metadata.FindOwnership()?.PrincipalEntityType.ClrType is { } owner
                && NeverDeletedTypes.Contains(owner))
                throw Refused($"What an {owner.Name} recorded at intake is never changed.");

            if (!NeverDeletedTypes.Contains(type))
                continue;
            var (ends, fixedWhen, fixedProperties) = About(type);
            if (entry.State == EntityState.Deleted)
                throw Refused($"An {type.Name} is never deleted; {ends}.");
            if (entry.Entity is AggregateRoot && entry.Property(nameof(AggregateRoot.IsDeleted)) is { IsModified: true, CurrentValue: true })
                throw Refused($"An {type.Name} is never soft deleted; {ends}.");
            if (fixedProperties.FirstOrDefault(p => Changes(entry.Property(p))) is { } changed)
                throw Refused($"An {type.Name}'s {changed} is fixed when it is {fixedWhen}.");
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

    /// <summary>
    /// D19: a count's lines are saved only with it, every line once, so a scan always moves the count's row version and conflicts with
    /// a completion at the same moment; and a count already completed or cancelled when it was read takes no line and no change.
    /// </summary>
    private static void CheckLinesMoveWithTheirCounts(ChangeTracker tracker)
    {
        var added = tracker.Entries<EvidenceInventoryLine>()
            .Where(e => e.State == EntityState.Added)
            .GroupBy(e => e.Entity.EvidenceInventoryId)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Entity.Sequence).Order().ToList());

        foreach (var entry in tracker.Entries<EvidenceInventory>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            if (entry.State == EntityState.Modified
                && (EvidenceInventoryStatus)entry.Property(nameof(EvidenceInventory.Status)).OriginalValue! != EvidenceInventoryStatus.Open)
                throw Refused("A completed or cancelled evidence count never changes (D19).");
            var before = entry.State == EntityState.Added ? 0 : (int)entry.Property(nameof(EvidenceInventory.LastSequence)).OriginalValue!;
            var after = entry.Entity.LastSequence;
            var recorded = added.Remove(entry.Entity.Id, out var sequences) ? sequences : [];
            if (after < before || !recorded.SequenceEqual(Enumerable.Range(before + 1, after - before)))
                throw Refused("An evidence count and its lines are saved together, every line once (D19).");
        }

        if (added.Count > 0)
            throw Refused("A line of an evidence count is saved only with its count (D19).");
    }

    /// <summary>
    /// D14: everything on a disposition request, and each custody event that carries it out, is saved with it, so each act moves its row
    /// version and of two at once one conflicts: an approval never lands on terms changed, or items added, at the same moment. An item on it ends once, and a request already denied,
    /// cancelled or completed when it was read never changes, but for the name record of its recipient, which follows a merge of names or its undo
    /// saved with it (D17). Apart from that, whom the items go back to changes only with a new version of the terms.
    /// </summary>
    private static void CheckDispositionsMoveWhole(ChangeTracker tracker)
    {
        var moved = new HashSet<Guid>();
        var mergesNames = tracker.Entries<NameMerge>().Any(m => m.State is EntityState.Added or EntityState.Modified);
        foreach (var entry in tracker.Entries<EvidenceDispositionRequest>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            if (entry.State == EntityState.Modified
                && (EvidenceDispositionStatus)entry.Property(nameof(EvidenceDispositionRequest.Status)).OriginalValue!
                    is EvidenceDispositionStatus.Denied or EvidenceDispositionStatus.Cancelled or EvidenceDispositionStatus.Completed)
            {
                if (!mergesNames || !OnlyMovesItsRecipient(entry))
                    throw Refused("A denied, cancelled or completed disposition request never changes (D14).");
                // Not among those that moved: nothing else is saved with it.
                continue;
            }
            if (entry.State == EntityState.Modified && !mergesNames && Changes(entry.Property(nameof(EvidenceDispositionRequest.RecipientNameId)))
                && !tracker.Entries<EvidenceDispositionTermsVersion>().Any(t => t.State == EntityState.Added && t.Entity.EvidenceDispositionRequestId == entry.Entity.Id))
                throw Refused("Whom evidence goes back to changes with a merge of names, or with new terms (D17).");
            moved.Add(entry.Entity.Id);
        }

        foreach (var entry in tracker.Entries())
        {
            Guid? requestId = entry.Entity switch
            {
                EvidenceDispositionTermsVersion terms when entry.State == EntityState.Added => terms.EvidenceDispositionRequestId,
                EvidenceDispositionSignOff signOff when entry.State == EntityState.Added => signOff.EvidenceDispositionRequestId,
                EvidenceDispositionDecision decision when entry.State == EntityState.Added => decision.EvidenceDispositionRequestId,
                EvidenceDispositionOutcome outcome when entry.State == EntityState.Added => outcome.EvidenceDispositionRequestId,
                EvidenceCustodyEvent act when entry.State == EntityState.Added => act.DispositionRequestId,
                EvidenceDispositionItem item when entry.State is EntityState.Added or EntityState.Modified => item.EvidenceDispositionRequestId,
                _ => null,
            };
            if (requestId is { } id && !moved.Contains(id))
                throw Refused("What is on a disposition request, or carries it out, is saved only with the request (D14).");
            if (entry.Entity is EvidenceDispositionItem && entry.State == EntityState.Modified
                && (EvidenceDispositionItemState)entry.Property(nameof(EvidenceDispositionItem.State)).OriginalValue! != EvidenceDispositionItemState.Open)
                throw Refused("An item's place on a disposition request ends once (D14).");
        }
    }

    /// <summary>
    /// Whether all that changed of a request is the name record of its recipient, from one record to another, as a merge of names or its undo
    /// does, with the version and the time every change stamps.
    /// </summary>
    private static bool OnlyMovesItsRecipient(EntityEntry<EvidenceDispositionRequest> entry) =>
        entry.Property(x => x.RecipientNameId) is { OriginalValue: not null, CurrentValue: not null }
        && entry.Properties.Where(Changes).All(p => p.Metadata.Name is nameof(EvidenceDispositionRequest.RecipientNameId)
            or nameof(AggregateRoot.Version) or nameof(AggregateRoot.RowVersion) or nameof(AggregateRoot.ModifiedAt) or nameof(AggregateRoot.ModifiedBy));

    private static bool Changes(PropertyEntry property) =>
        property.IsModified && !Equals(property.OriginalValue, property.CurrentValue);

    private static InvalidOperationException Refused(string message) => new(message);
}
