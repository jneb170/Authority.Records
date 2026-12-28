using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Outbox;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// <see cref="ISharedSaveScope"/> for one DI scope (roadmap 4.13, entry by type, E20): it holds the shared
/// <see cref="AppDbContext"/> and its transaction while a shared save is open, and the registrations of
/// <see cref="IApplicationDbContext"/> and <see cref="IApplicationDbContextFactory"/> ask it first
/// (<see cref="DependencyInjection.AddSharedSaveScope"/>).
/// </summary>
internal sealed class SharedSaveScope(IServiceProvider services) : ISharedSaveScope
{
    private readonly IServiceProvider _services = services;
    private AppDbContext? _current;

    public IApplicationDbContext? Current => _current;

    public async Task<ISharedSave> OpenAsync(CancellationToken cancellationToken)
    {
        if (_current is not null)
            throw new InvalidOperationException("A shared save is already open in this request; it cannot nest.");
        if (_services.GetService<ISharedSaveGate>() is { MayOpen: false })
            throw new InvalidOperationException("A shared save is opened only on a person's API request.");

        // Asked of the container while none is open, so it is an ordinary new context (a test host's own kind included).
        var context = _services.GetRequiredService<AppDbContext>();
        IDbContextTransaction transaction;
        try
        {
            transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }

        var kept = new KeptDeliveries();
        context.KeptDeliveries = kept;
        _current = context;
        return new Open(this, context, transaction, kept);
    }

    /// <summary>What the saves on a shared context kept for after the commit (E20, step 5).</summary>
    internal sealed class KeptDeliveries
    {
        public List<IDomainEvent> Events { get; } = [];
        public List<OutboxMessage> Messages { get; } = [];
        public Guid? TenantId { get; private set; }
        public bool ChangeRowsAdded { get; private set; }

        /// <summary>The events of one save and their outbox rows, position by position.</summary>
        public void Keep(IReadOnlyList<IDomainEvent> events, IReadOnlyList<OutboxMessage> messages, Guid? tenantId)
        {
            Events.AddRange(events);
            Messages.AddRange(messages);
            TenantId ??= tenantId;
        }

        public void NoteChangeRows() => ChangeRowsAdded = true;

        /// <summary>A save on the shared context failed partway; see <see cref="ISharedSave.CommitAsync"/>.</summary>
        public bool SaveFailed { get; private set; }

        public void NoteFailedSave() => SaveFailed = true;
    }

    private sealed class Open(SharedSaveScope scope, AppDbContext context, IDbContextTransaction transaction, KeptDeliveries kept) : ISharedSave
    {
        private bool _closed;

        public IApplicationDbContext Context => !_closed ? context : throw new ObjectDisposedException(nameof(ISharedSave));

        public void BetweenCommands()
        {
            if (!_closed)
                context.ChangeTracker.Clear();
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (_closed)
                throw new ObjectDisposedException(nameof(ISharedSave));

            // A save writes in more than one step (the rows, then who may see them). Alone, a failure of the second takes the first
            // with it; here the first is still in the open transaction, so a command that went on after a failed save must not be
            // committed: a link could stand without the restriction it brings.
            // Answered as any lost race is (409 concurrency), in words for somebody who had opened nothing.
            if (kept.SaveFailed)
                throw new RecordVersionConflictException("report", "Something else was saved at the same moment, so nothing of this was. Send it again.");

            // The last point at which a caller who left still leaves nothing: a commit cut off halfway could be saved or not.
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(CancellationToken.None);
            await CloseAsync();

            // Committed: the caller's token no longer stops what completes it, as after any save.
            if (kept.ChangeRowsAdded)
                AuditScope.Current?.MarkChangeRowsWritten();
            if (kept.Events.Count == 0)
                return;
            // An ordinary context, asked for now that none is shared: its handlers get contexts of their own.
            await using var ordinary = scope._services.GetRequiredService<AppDbContext>();
            await ordinary.DeliverKeptAsync(kept.Events, kept.Messages, kept.TenantId);
        }

        public async ValueTask DisposeAsync()
        {
            if (_closed)
                return;
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                // A connection that is gone has rolled back by itself; the context is closed below either way.
            }
            await CloseAsync();
        }

        private async Task CloseAsync()
        {
            _closed = true;
            scope._current = null;
            context.KeptDeliveries = null;
            await transaction.DisposeAsync();
            await context.DisposeAsync();
        }
    }
}

/// <summary>
/// Short-lived contexts as <see cref="OwnedAppDbContextFactory"/> makes them, except while a shared save is open in the
/// scope: then the lease is the shared context, not owned, so a check that reads a record made earlier in the same
/// request (record scope, lock state, version) sees it (roadmap 4.13, E20 step 4).
/// </summary>
internal sealed class SharedAwareAppDbContextFactory(IServiceProvider services, SharedSaveScope shared) : IApplicationDbContextFactory
{
    public ApplicationDbContextLease Create() =>
        shared.Current is { } current
            ? new(current, ownsContext: false)
            : new(ActivatorUtilities.CreateInstance<AppDbContext>(services), ownsContext: true);
}
