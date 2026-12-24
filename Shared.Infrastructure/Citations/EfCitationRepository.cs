using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Citations;

/// <remarks>
/// Scoped, so in the Blazor host it lives as long as the circuit; each call uses its own short-lived context from
/// <see cref="IApplicationDbContextFactory"/> rather than one context for the circuit, which two calls at once would
/// share (PostgreSQL refuses that; SQLite's synchronous I/O hid it). Read-only: the rows are not tracked.
/// </remarks>
public sealed class EfCitationRepository : ICitationRepository
{
    private readonly IApplicationDbContextFactory _contexts;

    public EfCitationRepository(IApplicationDbContextFactory contexts)
    {
        _contexts = contexts;
    }

    public async Task<IReadOnlyList<Citation>> GetByIncidentIdAsync(
        Guid incidentId,
        CancellationToken cancellationToken)
    {
        await using var lease = _contexts.Create();
        var citationIds = await lease.Context.IncidentCitationLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId)
            .Select(l => l.CitationId)
            .ToListAsync(cancellationToken);

        // Read to decide the close, never to show (roadmap 1.3, D36): a linked record the closer may not see because of a
        // restriction still blocks the close, so the Visibility filter is off. Deleted ones stay out: they block nothing.
        // So do sealed ones, for everybody (roadmap 1.20; 3.3 D25): they are finished, and a refusal would say that there is one.
        var sealedRecords = SealedRecords.Ids(lease.Context);
        return await lease.Context.Citations.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Visibility])
            .Where(c => citationIds.Contains(c.Id) && !sealedRecords.Contains(c.Id))
            .ToListAsync(cancellationToken);
    }
}
