using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests;

/// <summary>
/// Which primary incident an arrest has after a save (roadmap 1.3), for every save that sets it. The arrest shows its
/// reader a primary incident only when they may see it (<c>ArrestDtoMapper</c>, the same read), so:
/// <list type="bullet">
/// <item>a reader who cannot read incidents keeps the one the arrest has, whatever is sent;</item>
/// <item>a reader who may not see the one the arrest has (restricted, D17; deleted, D30) keeps it when the save sends
/// none, which is what the page shows them; an incident they name is a new choice, the hidden one's own id included,
/// so naming it is answered as any incident they cannot see is;</item>
/// <item>an unchanged primary incident the reader can see is kept without being looked up or linked again: it may be
/// deleted, and its link is there.</item>
/// </list>
/// </summary>
internal static class ArrestPrimaryIncident
{
    /// <returns>The arrest's primary incident after the save, and whether it is one the user chose in this save: a
    /// chosen one must be an incident they can see, and is linked.</returns>
    public static async Task<(Guid? Id, bool Chosen)> ResolveAsync(
        IApplicationDbContext db, Arrest arrest, Guid? requested, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!access.CanReadIncidents)
            return (arrest.PrimaryIncidentId, false);

        var storedHidden = arrest.PrimaryIncidentId is { } stored
            && !await db.IncidentReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
                .AnyAsync(i => i.Id == stored, cancellationToken);
        if (storedHidden && requested is null)
            return (arrest.PrimaryIncidentId, false);

        return (requested, requested.HasValue && (requested != arrest.PrimaryIncidentId || storedHidden));
    }
}
