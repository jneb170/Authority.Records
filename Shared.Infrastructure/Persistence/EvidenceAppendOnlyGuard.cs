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
        nameof(EvidenceItem.SubmittedAtUtc),
    ];

    /// <summary>Refuses the save when it would change the chain of custody other than by adding to it.</summary>
    public static void Apply(ChangeTracker tracker)
    {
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
    }

    private static InvalidOperationException Refused(string message) => new(message);
}
