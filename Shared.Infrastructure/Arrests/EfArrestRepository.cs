using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Arrests;

/// <remarks>
/// Scoped, so in the Blazor host it lives as long as the circuit; each call uses its own short-lived context from
/// <see cref="IApplicationDbContextFactory"/> rather than one context for the circuit, which two calls at once would
/// share (PostgreSQL refuses that; SQLite's synchronous I/O hid it). Read-only: the rows are not tracked.
/// </remarks>
public sealed class EfArrestRepository : IArrestRepository
{
    private readonly IApplicationDbContextFactory _contexts;

    public EfArrestRepository(IApplicationDbContextFactory contexts)
    {
        _contexts = contexts;
    }

    public async Task<IReadOnlyList<Arrest>> GetByIncidentIdAsync(
        Guid incidentId,
        CancellationToken cancellationToken)
    {
        await using var lease = _contexts.Create();
        var arrestIds = await lease.Context.IncidentArrestLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId)
            .Select(l => l.ArrestId)
            .ToListAsync(cancellationToken);

        return await lease.Context.Arrests.AsNoTracking()
            .Where(a => arrestIds.Contains(a.Id))
            .ToListAsync(cancellationToken);
    }
}
