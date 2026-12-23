using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <inheritdoc cref="ICourtOrderExecutor"/>
public sealed class CourtOrderExecutor(
    IServiceScopeFactory scopes, ICourtOrderJournalStore journal, CourtOrderAfterCommit afterCommit, IAuditTombstones tombstones,
    ILogger<CourtOrderExecutor> logger)
    : ICourtOrderExecutor
{
    public async Task<ICourtOrderRemoval> BeginAsync(IApplicationDbContext db, CourtOrder order, bool onlyLook, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext
            ?? throw new InvalidOperationException("A court order is carried out on the records database's own context.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A court order is carried out in a transaction of its own.");
        var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        return new CourtOrderRemoval(context, transaction, CourtOrderSubject.Of(order, onlyLook), scopes, journal, afterCommit, tombstones, logger);
    }
}
