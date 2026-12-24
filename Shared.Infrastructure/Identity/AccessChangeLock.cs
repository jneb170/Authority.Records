using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Npgsql;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// <see cref="IAccessChangeLock"/> over PostgreSQL: an advisory lock per agency (<see cref="KeyOf"/>), in the accounts database, held by a transaction of its
/// own that writes nothing. The change it covers is saved on other connections and in both databases, so the lock is let go only
/// when the holder is done, never with a save of theirs.
/// </summary>
public sealed class AccessChangeLock(IServiceScopeFactory scopes) : IAccessChangeLock
{
    /// <summary>The first key of these advisory locks; no other lock of the accounts database uses it.</summary>
    internal const int LockSpace = 0x13E5;

    /// <summary>How long a turn is waited for: longer than any change takes, and short of the database's own command timeout.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    /// <summary>The refusal when it was not had in that time; nothing was changed.</summary>
    public const string Busy =
        "Someone else is changing roles or people in this agency, and it is taking too long. Nothing was changed. Try again in a moment.";

    public async Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default)
    {
        var keys = agencies.Where(a => a != Guid.Empty).Select(KeyOf).Distinct().Order().ToArray();
        if (keys.Length == 0)
            return null;

        var lease = AccountsContextLease.Create(scopes);
        IDbContextTransaction? transaction = null;
        try
        {
            var database = lease.Context.Database;
            if (!database.IsNpgsql())
            {
                await lease.DisposeAsync();
                return null;
            }

            transaction = await database.BeginTransactionAsync(cancellationToken);
            await database.ExecuteSqlRawAsync(
                "SELECT set_config('lock_timeout', {0}, true)", [$"{(long)Longest.TotalMilliseconds}ms"], cancellationToken);
            await database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0}, k) FROM (SELECT k FROM unnest({1}) AS k ORDER BY k) AS ordered",
                [LockSpace, keys], cancellationToken);
            return new Turn(lease, transaction);
        }
        catch (Exception failed)
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
            await lease.DisposeAsync();
            if (failed is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable })
                throw new InvalidOperationException(Busy, failed);
            throw;
        }
    }

    /// <summary>
    /// The agency's second key, one of 256: a request may name any number of agencies, and PostgreSQL keeps every lock in one table of
    /// fixed size. Two agencies that share a key take turns with each other as well. Made of the id's own bytes, so two versions of the
    /// application running side by side agree on it.
    /// </summary>
    internal static int KeyOf(Guid agencyId) => agencyId.ToByteArray().Aggregate(0, (key, part) => key ^ part);

    private sealed class Turn(AccountsContextLease lease, IDbContextTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await transaction.DisposeAsync();
            }
            finally
            {
                await lease.DisposeAsync();
            }
        }
    }
}
