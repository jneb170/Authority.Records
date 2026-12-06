using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// MACs every audit row as it is saved (roadmap 1.4 PR 5, "Row MAC at write time"), whoever added it: a domain event's
/// change row, a row a handler added itself, the restriction stamper's rows saved after the main save, the access rows of
/// <see cref="AppDbContextAuditWriter"/>, sign-ins and account changes. It runs inside every save of
/// <see cref="Persistence.AppDbContext"/>, after the save has stamped the rows (origin, correlation, record), so the MAC
/// covers each row exactly as it is stored. A row changed before the sealer reaches it then no longer matches its MAC.
/// </summary>
/// <remarks>
/// Fails closed: when the key cannot be loaded the save throws, so a read whose access row needed it is refused (D9) and a
/// change is not saved unrecorded. The key is loaded once and kept, so this costs one HMAC and one SHA-256 per row.
/// </remarks>
internal sealed class AuditRowMacInterceptor(AuditKeyRing keys, AuditSealSignal signal) : SaveChangesInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, object> Protected = new();

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await ProtectAsync(eventData.Context, cancellationToken);
        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ProtectAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Saved(eventData.Context);
        return result;
    }

    private async Task ProtectAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null)
            return;

        var rows = context.ChangeTracker.Entries<AuditLogReadModel>()
            .Where(e => e.State == EntityState.Added && e.Entity.RowMac is null)
            .Select(e => e.Entity)
            .ToList();
        if (rows.Count == 0)
            return;

        // Not the caller's token: once the save has begun, the row it saves must carry its MAC.
        var key = await keys.CurrentAsync(CancellationToken.None);
        foreach (var row in rows)
            row.Protect(r => Mac(r, key));
        Protected.AddOrUpdate(context, Protected);
    }

    private void Saved(DbContext? context)
    {
        if (context is not null && Protected.TryGetValue(context, out _))
        {
            Protected.Remove(context);
            signal.Pulse();
        }
    }

    /// <summary>The content digest and the row MAC of a row as it will be stored.</summary>
    internal static (string ContentDigest, string RowMac, Guid KeyId) Mac(AuditLogReadModel row, AuditIntegrityKey key)
    {
        var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, row.ListedSubjects));
        return (digest, key.Mac(AuditCanonical.Row(row, digest, key.Id)), key.Id);
    }
}

/// <summary>Wakes the sealer when rows were saved, so a row waits seconds at most before it is chained.</summary>
public sealed class AuditSealSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Pulse()
    {
        if (_signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Pulsed at the same moment by another save: one wake is enough.
            }
        }
    }

    /// <summary>Waits for a pulse or the timeout, whichever comes first.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);
}
