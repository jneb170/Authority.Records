using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
    public async Task<ICourtOrderRemoval> BeginAsync(
        IApplicationDbContext db, CourtOrder order, bool onlyLook, CancellationToken cancellationToken, bool besideClosed = false)
    {
        var (context, transaction) = await BeginTransactionAsync(db, cancellationToken);
        return new CourtOrderRemoval(context, transaction, CourtOrderSubject.Of(order, onlyLook, besideClosed), scopes, journal, afterCommit, tombstones, logger);
    }

    public async Task<ICourtOrderMarking> BeginMarkingAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        var (context, transaction) = await BeginTransactionAsync(db, cancellationToken);
        return new CourtOrderMarking(context, transaction, order, scopes, journal, afterCommit, logger);
    }

    private static async Task<(AppDbContext Context, IDbContextTransaction Transaction)> BeginTransactionAsync(
        IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext
            ?? throw new InvalidOperationException("A court order is carried out on the records database's own context.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A court order is carried out in a transaction of its own.");
        return (context, await context.Database.BeginTransactionAsync(cancellationToken));
    }
}
