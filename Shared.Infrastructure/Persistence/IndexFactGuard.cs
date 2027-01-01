using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Domain.Common.History;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// A fact is not changed after it is written but for the marks of roadmap 1.29's D2, and no save deletes one (a court order does, by SQL). Run first in
/// every save of <see cref="AppDbContext"/>, as the evidence ledger's guard is, so a refused save writes nothing. What goes around the save, an
/// <c>ExecuteUpdate</c> or raw SQL, is held by <c>IndexFactArchitectureTests</c>.
/// </summary>
internal static class IndexFactGuard
{
    /// <summary>What may be set once it is written, each by one path. A value written another way (a code's new id, an encrypted number) is not set by a save.</summary>
    internal static readonly IReadOnlySet<string> Marks = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IndexFact.Kind), nameof(IndexFact.KindSaidBy), nameof(IndexFact.InErrorAtUtc), nameof(IndexFact.InErrorByUserId), nameof(IndexFact.InErrorReason), // D8, D9
        nameof(IndexFact.UndoneAtUtc),         // D13
        nameof(IndexFact.ClosedByOrderLineId), // D16
        nameof(IndexFact.SubjectId),           // D14
    };

    internal static void Apply(ChangeTracker changeTracker)
    {
        foreach (var entry in changeTracker.Entries())
        {
            if (entry.Entity is IndexFactState && entry.State is not (EntityState.Unchanged or EntityState.Detached))
                throw new InvalidOperationException("The day the history of index records began is written by its migration and never changes (roadmap 1.29, D5).");
            if (entry.Entity is not IndexFact)
                continue;
            if (entry.State == EntityState.Deleted)
                throw new InvalidOperationException("A past value of an index record is never deleted by a save (roadmap 1.29, D2).");
            if (entry.State == EntityState.Modified && entry.Properties.FirstOrDefault(p => p.IsModified && !Marks.Contains(p.Metadata.Name)) is { } changed)
                throw new InvalidOperationException($"A past value of an index record is not changed once it is written, and this save changes its {changed.Metadata.Name} (roadmap 1.29, D2).");
        }
    }
}
