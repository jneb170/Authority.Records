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

    public async Task<bool?> WasCarriedOutAsync(Guid orderId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            // An order that was lifted was carried out before: its entries of that stay.
            if (await scope.ServiceProvider.GetRequiredService<AuthDbContext>().CourtOrderJournalEntries.AsNoTracking()
                    .AnyAsync(e => e.OrderId == orderId && e.CompletedAtUtc != null && e.Disposition != CourtOrderJournalEntry.Lifted, cancellationToken))
                return true;
            // The accounts database can be from a backup too: the entry's other home still has it.
            return (await journal.ReadAsync(cancellationToken)).Entries
                .Any(e => e.OrderId == orderId && e.CompletedAtUtc is not null && e.Disposition != CourtOrderJournalEntry.Lifted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Whether court order {OrderId} was carried out cannot be told: the journal of carried-out orders could not be read.", orderId);
            return null;
        }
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
