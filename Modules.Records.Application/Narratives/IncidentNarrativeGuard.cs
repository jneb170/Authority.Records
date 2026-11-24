using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// Applies <see cref="IncidentNarrativeRules"/> in the narrative commands (issue #123): adding a
/// narrative to an incident, and taking the lock on, editing, deleting or restoring one that is
/// attached to an incident. Narratives that belong only to arrests or citations are not affected.
/// A narrative attached to an incident is part of that report, so a closed (or archived, or void)
/// report freezes it wherever it is opened, including from another record it is also linked to;
/// otherwise the finished report's text could change through a side door. Today every narrative
/// has one owner (only <c>CreateNarrativeCommand</c> links them), so this matters once narratives
/// are shared.
/// </summary>
public static class IncidentNarrativeGuard
{
    /// <summary>Before a narrative is added to an owner. Only incidents have rules.</summary>
    public static async Task EnsureCanAddAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, bool asSupplement, CancellationToken cancellationToken)
    {
        if (ownerType != NarrativeOwnerTypes.Incident)
        {
            if (asSupplement)
                throw new InvalidOperationException("Supplements are written on incidents only.");
            return;
        }

        var incident = await LoadIncidentStateAsync(db, ownerId, cancellationToken)
            ?? throw new InvalidOperationException("Incident record not found.");

        if (asSupplement)
            IncidentNarrativeRules.EnsureCanAddSupplement(incident.Status, incident.IsDeleted);
        else
            IncidentNarrativeRules.EnsureCanChange(incident.Status, incident.IsDeleted, isSupplement: false);
    }

    /// <summary>Before an existing narrative is locked, edited, deleted or restored.</summary>
    public static async Task EnsureCanChangeAsync(
        IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var links = await db.NarrativeLinks
            .AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId && l.OwnerType == NarrativeOwnerTypes.Incident)
            .Select(l => new { l.OwnerId, l.IsSupplement })
            .ToListAsync(cancellationToken);

        foreach (var link in links)
        {
            var incident = await LoadIncidentStateAsync(db, link.OwnerId, cancellationToken);
            if (incident is not null)
                IncidentNarrativeRules.EnsureCanChange(incident.Status, incident.IsDeleted, link.IsSupplement);
        }
    }

    private static Task<IncidentState?> LoadIncidentStateAsync(
        IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents
            .AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.Id == incidentId)
            .Select(i => new IncidentState(i.Status, i.IsDeleted))
            .FirstOrDefaultAsync(cancellationToken);

    private sealed record IncidentState(RecordStatus Status, bool IsDeleted);
}
