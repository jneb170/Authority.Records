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
            var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>().CourtOrderJournalEntries.AsNoTracking();
            // An order that was lifted was carried out before: its entries of that stay. One that was reduced can have found no records.
            if (await accounts.AnyAsync(e => e.OrderId == orderId && e.CompletedAtUtc != null && !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Disposition), cancellationToken))
                return true;
            // The accounts database can be from a backup too: the entry's other home still has it.
            var files = await journal.ReadAsync(cancellationToken);
            if (files.Entries.Any(e => e.OrderId == orderId && e.CompletedAtUtc is not null && !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Disposition)))
                return true;
            // An entry whose intent is gone or cannot be read says whose it is only where the accounts have it. Of any other it can be of this order.
            var untold = files.Unreadable.Union(files.WithoutIntent).Except(files.Entries.Select(e => e.Id)).ToList();
            if (untold.Count == 0)
                return false;
            var known = await accounts.Where(e => untold.Contains(e.Id)).Select(e => new { e.Id, e.OrderId, e.Disposition }).ToListAsync(cancellationToken);
            if (known.Any(e => e.OrderId == orderId && !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Disposition) && files.WithoutIntent.Contains(e.Id)))
                return true;
            if (known.Count == untold.Count)
                return false;
            logger.LogError("Whether court order {OrderId} was carried out cannot be told: {Count} entries of the journal of carried-out orders cannot be read.",
                orderId, untold.Count - known.Count);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Whether court order {OrderId} was carried out cannot be told: the journal of carried-out orders could not be read.", orderId);
            return null;
        }
    }

    public async Task SaveEndingAsync(IApplicationDbContext db, CourtOrder order, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!CourtOrderReductionNote.IsNeededFor(order))
        {
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        var (context, transaction) = await BeginTransactionAsync(db, cancellationToken);
        await using (transaction)
        {
            var notes = CourtOrderReductionNote.Of(order, byUserId, nowUtc);
            await context.SaveChangesAsync(cancellationToken);
            await CourtOrderIntents.WriteAsync(scopes, journal, logger, order.Id, (epoch, now) => [.. notes.Select(n => n.Entry(epoch, now))],
                "the order was not ended", cancellationToken);
            // From here the caller's token no longer stops it: the intent is written, and the commit completes it.
            await transaction.CommitAsync(CancellationToken.None);
            AuditScope.Current?.MarkChangeRowsWritten(); // the order's own change row, now that it is there to stay
        }
        await afterCommit.TryRunAsync(order.Id, CancellationToken.None);
    }

    private static async Task<(AppDbContext Context, IDbContextTransaction Transaction)> BeginTransactionAsync(
        IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext
            ?? throw new InvalidOperationException("A court order is carried out on the records database's own context.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A court order is carried out in a transaction of its own.");
        // What it takes away, or puts back, is not written down again beside it.
        context.KeepsNoValues = true;
        return (context, await context.Database.BeginTransactionAsync(cancellationToken));
    }
}
