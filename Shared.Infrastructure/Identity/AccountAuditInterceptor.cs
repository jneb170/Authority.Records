using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Writes an <see cref="AuditCategories.Account"/> row for every change saved to <c>AuthDbContext</c> (roadmap 1.4,
/// D14; CJIS AU-2 c (3) and (4)): accounts, passwords, second factors, roles, claims, tokens, agency memberships,
/// agencies, jurisdictions and the installation's maintenance notice, whichever service or page made the change.
/// </summary>
/// <remarks>
/// <para>
/// The rows are described in <see cref="SavingChangesAsync"/>, while the original values and the memberships before
/// the change can still be read (<see cref="AccountChangeReader"/>), and written through <see cref="IAuditWriter"/>
/// once the save has succeeded. A save that fails or is cancelled writes none. The accounts and the audit trail are in
/// different databases, which share no transaction: a row that cannot be written is logged as critical (AU-5), and the
/// change stands.
/// </para>
/// <para>
/// The services the rows need are resolved when a save happens, not when the context is built: the tenant provider
/// reads the session's agencies through this same context, so asking for it here would build each from the other.
/// </para>
/// </remarks>
public sealed class AccountAuditInterceptor(IServiceProvider services) : SaveChangesInterceptor
{
    private readonly ConditionalWeakTable<DbContext, IReadOnlyList<AuditAccessEntry>> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        CollectAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await CollectAsync(eventData.Context, cancellationToken);
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        WriteAsync(eventData.Context).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await WriteAsync(eventData.Context);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Discard(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => Discard(eventData.Context);

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Discard(eventData.Context);
        return Task.CompletedTask;
    }

    private ILogger Logger => services.GetService<ILogger<AccountAuditInterceptor>>() ?? NullLogger<AccountAuditInterceptor>.Instance;

    private async Task CollectAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null)
            return;

        _pending.Remove(context);
        IReadOnlyList<AuditAccessEntry> rows;
        try
        {
            var tokenizer = services.GetService<IAuditIdentifierTokenizer>() ?? new NoAuditIdentifierTokenizer();
            rows = await new AccountChangeReader(context, tokenizer, Actor(), Origin(), CorrelationId())
                .ReadAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The save is cancelled with it, so there is nothing to record.
            return;
        }
        catch (Exception exception)
        {
            // A change that cannot be described is still a change: it is recorded as one, with no detail.
            Logger.LogCritical(exception, "An account change could not be described for the audit trail; it is recorded without its detail.");
            rows = [AccountChangeReader.Undescribed(Actor(), Origin(), CorrelationId())];
        }

        if (rows.Count > 0)
            _pending.AddOrUpdate(context, rows);
    }

    private async Task WriteAsync(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var rows))
            return;
        _pending.Remove(context);

        // A scope of its own for the writer. The registered writers build their AppDbContext in a scope of their own as
        // well, so this one is a guard, kept so that whatever writer a host registers, nothing that writing the rows
        // needs is built in this scope, which may not yet have said who is acting (the demo seeder creates its accounts,
        // then acts as one). An AppDbContext's interceptor reads the scope's modification context, which takes its user
        // when it is first built, so one built here would keep no user for the rest of the scope.
        AsyncServiceScope scope;
        IAuditWriter? writer;
        try
        {
            scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            writer = scope.ServiceProvider.GetService<IAuditWriter>();
        }
        catch (Exception exception)
        {
            // The change is committed: this save must not fail now.
            Logger.LogCritical(exception, "The audit writer could not be built, so {Count} account change rows were not written.", rows.Count);
            return;
        }

        await using var _ = scope;
        if (writer is null)
        {
            Logger.LogCritical("No audit writer is registered, so {Count} account change rows were not written.", rows.Count);
            return;
        }

        foreach (var row in rows)
        {
            try
            {
                // The change is saved whatever happens here: a client that goes away does not skip its row.
                using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
                await writer.WriteAsync(row, timeout.Token);
            }
            catch (Exception exception)
            {
                Logger.LogCritical(exception,
                    "Audit logging failed for the account change {Action}. CJIS AU-5 requires audit staff to be alerted.", row.ActionType);
            }
        }
    }

    private void Discard(DbContext? context)
    {
        if (context is not null)
            _pending.Remove(context);
    }

    /// <summary>The caller's correlation id: the administration call's or the request's, so its rows join this one.</summary>
    private static Guid? CorrelationId() => AccountAuditContext.Current?.CorrelationId;

    /// <summary>
    /// The caller's actor. The administration services save through scopes of their own, whose tenant provider knows no
    /// one, so the caller's own (<see cref="AccountAuditContext"/>) comes first.
    /// </summary>
    private (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Actor()
    {
        if (AccountAuditContext.Current is { } caller)
            return caller.Actor;
        try
        {
            return services.GetService<ITenantProvider>() is { } tenant ? AuditActor.Of(tenant) : (null, null, null);
        }
        catch (Exception)
        {
            // Background work and the seeder have no signed-in user, and a tenant provider being built when this save
            // happens cannot be asked; the row is written with no actor rather than lost.
            return (null, null, null);
        }
    }

    /// <summary>The caller's origin, for the reason <see cref="Actor"/> gives; this scope's when there is no caller.</summary>
    private IAuditOrigin Origin()
    {
        if (AccountAuditContext.Current is { } caller)
            return caller;
        try
        {
            return services.GetService<IAuditOrigin>() ?? SystemAuditOrigin.Instance;
        }
        catch (Exception)
        {
            return SystemAuditOrigin.Instance;
        }
    }
}
