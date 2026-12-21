using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1G.0, D24: no interface engine worker ever saves an incident, an arrest, a citation or a case. Run first in every
/// save of <see cref="AppDbContext"/>; inside an <see cref="InterfaceEngineWork"/> scope a tracked change to one of those
/// records, to a row owned by one, to a row whose foreign key names one, or to a part of an incident or arrest report the
/// review freezes cover (a narrative, an involvement) fails the whole save. Such a save has no user, so the lock and the review
/// freeze would let it through and the change would carry nobody's name.
/// </summary>
/// <remarks>
/// What an outside system sends reaches a record only as a suggestion a person accepts as themselves (D15), outside the engine's
/// scope. A later PR whose worker writes a row that names a record without being part of what it says (PR 12b's outside
/// references, D24) adds the row's type to <see cref="NotRecordContent"/>, with the reason, as the review freeze's coverage
/// test names it. Bulk SQL bypasses the tracker: no engine code uses it on those tables.
/// </remarks>
internal static class InterfaceEngineSaveGuard
{
    /// <summary>The records an engine worker never saves.</summary>
    internal static readonly IReadOnlySet<Type> Records = new HashSet<Type>
    {
        typeof(Incident), typeof(Arrest), typeof(Citation), typeof(Case),
    };

    /// <summary>Rows that name one of <see cref="Records"/> and are not part of what it says, which an engine worker may write.</summary>
    internal static readonly IReadOnlySet<Type> NotRecordContent = new HashSet<Type>();

    public static void Apply(ChangeTracker tracker)
    {
        if (!InterfaceEngineWork.IsActive)
            return;

        var refused = tracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => IsRecordContent(e.Metadata))
            .Select(e => e.Metadata.ClrType.Name)
            .Distinct()
            .ToList();
        if (refused.Count > 0)
            throw new InvalidOperationException(
                "An interface engine worker may not save an incident, arrest, citation or case, or a part of one (roadmap 1G.0, D24): "
                + string.Join(", ", refused) + ". What an outside system sends reaches a record only as a suggestion a person accepts.");
    }

    /// <summary>Whether a row of <paramref name="type"/> is one of <see cref="Records"/> or part of one.</summary>
    internal static bool IsRecordContent(IEntityType type)
    {
        var clr = type.ClrType;
        if (NotRecordContent.Contains(clr))
            return false;
        if (Records.Contains(clr))
            return true;
        if (IncidentReviewFreeze.CoveredChildTypes.Any(t => t.IsAssignableFrom(clr))
            || ArrestReviewFreeze.CoveredChildTypes.Any(t => t.IsAssignableFrom(clr)))
            return true;
        if (type.GetForeignKeys().Any(fk => Records.Contains(fk.PrincipalEntityType.ClrType)))
            return true;
        // An owned row (an arrest's or a citation's own copy of a person, say) is part of its owner.
        return type.IsOwned() && type.FindOwnership() is { } ownership && IsRecordContent(ownership.PrincipalEntityType);
    }
}
