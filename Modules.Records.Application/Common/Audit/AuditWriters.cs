using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// The actor names on access rows, looked up once a few minutes rather than on every read (roadmap 1.4). The row keeps
/// the name it was written with, so the log still names the user after the account is renamed or deleted (#119).
/// </summary>
public sealed class AuditDisplayNameCache(TimeProvider? clock = null)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, (string? Name, DateTimeOffset At)> _names = new();

    /// <summary>True when <paramref name="userId"/>'s name (or that there is none) was looked up recently.</summary>
    public bool TryGetCached(Guid? userId, out string? name)
    {
        name = null;
        if (userId is not { } id)
            return true;

        if (_names.TryGetValue(id, out var cached) && _clock.GetUtcNow() - cached.At < Lifetime)
        {
            name = cached.Name;
            return true;
        }

        return false;
    }

    public async Task<string?> GetAsync(Guid? userId, IUserLookupService? lookup, CancellationToken cancellationToken)
    {
        if (userId is not { } id || lookup is null)
            return null;

        var now = _clock.GetUtcNow();
        if (_names.TryGetValue(id, out var cached) && now - cached.At < Lifetime)
            return cached.Name;

        string? name;
        try
        {
            name = await lookup.GetDisplayNameAsync(id, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The name is a convenience: the row names the user by id, and the viewer looks the name up again. A failed
            // lookup must not fail the write and so refuse the read. Not cached, so the next write tries again.
            return cached.Name;
        }

        _names[id] = (name, now);
        return name;
    }
}

/// <summary>
/// Writes an access row through a fresh DI scope's context (roadmap 1.4), the default when the host registers nothing
/// better: tests and any host without <c>Shared.Infrastructure</c>. A fresh scope means a fresh context, never the
/// request's, so a failed command's unsaved changes are never saved with its audit row.
/// </summary>
public sealed class ScopedAuditWriter(IServiceScopeFactory scopes, AuditDisplayNameCache names) : IAuditWriter
{
    public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var displayName = await names.GetAsync(entry.UserId, scope.ServiceProvider.GetService<IUserLookupService>(), cancellationToken);
        db.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(entry, displayName));
        // In the row's own save: the attempt and its pending refusal check are recorded together (#505).
        if (entry.QueuesRefusalCheck is { } check)
            db.RestrictedRefusalChecks.Add(check);
        if (entry.ConfirmsOutputs.Count > 0)
        {
            // In the row's own save: an output counts as handed over only with the access row that records it.
            var ids = entry.ConfirmsOutputs.Distinct().ToList();
            foreach (var output in await db.RecordOutputs.IgnoreQueryFilters().Where(o => ids.Contains(o.Id)).ToListAsync(cancellationToken))
                output.ConfirmHandedOver();
        }
        await db.SaveChangesAsync(cancellationToken);
        if (entry.QueuesRefusalCheck is not null)
            scope.ServiceProvider.GetService<RestrictedRefusalSignal>()?.Pulse();
    }
}
