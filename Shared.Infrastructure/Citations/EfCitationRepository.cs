using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Abstractions;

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

        return await lease.Context.Citations.AsNoTracking()
            .Where(c => citationIds.Contains(c.Id))
            .ToListAsync(cancellationToken);
    }
}
