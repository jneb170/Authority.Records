using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Runs a one-time data step at start-up through the application's context (the runbook's migration rule 7: the rows it
/// writes, audit rows included, are written and MAC'd by the application, never by a migration's SQL), as
/// <see cref="EditedAdminAuditManageGrant"/> does. In system mode; the step's changes and its <see cref="CompletedDataStep"/>
/// row commit together, so a database whose step is done never runs it again. Best effort unless the step is required: a
/// failure is logged, startup continues, nothing of the step is kept, and the next start tries again. No schema change, so
/// the previous image runs on the result.
/// </summary>
internal static class OneTimeDataStep
{
    /// <summary>
    /// Runs <paramref name="step"/> once. It returns the agencies whose roles it changed, whose cached roles are then
    /// dropped. <paramref name="what"/> names the step in the log. <paramref name="required"/>: the application would act on
    /// wrong values without it, so a failure stops the start (the deploy then rolls back by itself) instead of being logged
    /// and passed over.
    /// </summary>
    public static async Task RunAsync(
        IServiceProvider services,
        ILogger logger,
        string key,
        string what,
        Func<AppDbContext, ITenantProvider, CancellationToken, Task<IReadOnlyCollection<Guid>>> step,
        CancellationToken cancellationToken = default,
        bool required = false)
    {
        try
        {
            using var system = SystemAccess.Begin();
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == key, cancellationToken))
                return;

            IReadOnlyCollection<Guid> agencies;
            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
            {
                if (await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == key, cancellationToken))
                    return;
                agencies = await step(db, scope.ServiceProvider.GetRequiredService<ITenantProvider>(), cancellationToken);
                db.Set<CompletedDataStep>().Add(new CompletedDataStep(key, DateTime.UtcNow));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            // Nothing has read the roles yet at start-up; a cache that did must not keep the old lists.
            var cache = scope.ServiceProvider.GetService<IAgencyRolePermissions>();
            foreach (var agencyId in agencies.Distinct())
                cache?.Invalidate(agencyId);
        }
        catch (Exception ex)
        {
            if (await CompletedMeanwhileAsync(services, key))
            {
                // Another start ran the step at the same time and won (a duplicate mark, or a row it changed first).
                logger.LogInformation(ex, "Another start ran {Step} at the same time; nothing to do.", what);
                return;
            }
            if (required)
            {
                logger.LogCritical(ex, "{Step} failed, and the application cannot run without it. Stopping; nothing of it was kept, and the next start tries again.", what);
                throw;
            }
            logger.LogError(ex, "{Step} failed. Continuing startup; nothing of it was kept, and the next start tries again.", what);
        }
    }

    /// <summary>Whether the step is marked done now, read afresh; false when that cannot be read either.</summary>
    private static async Task<bool> CompletedMeanwhileAsync(IServiceProvider services, string key)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<CompletedDataStep>()
                .AnyAsync(s => s.Key == key);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Of <paramref name="roleIds"/>, the permissions (by name, at any scope) each role's change rows name among
    /// <c>Removed</c>: what an agency took off the role on its Roles page or by an imported configuration, which a data step
    /// never gives back. A payload that cannot be read counts every permission of <paramref name="candidates"/> it names
    /// anywhere: what may have been taken off is kept off.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<string>>> RemovedFromRolesAsync(
        AppDbContext db, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<string> candidates, CancellationToken cancellationToken)
    {
        var removed = new Dictionary<Guid, HashSet<string>>();
        if (roleIds.Count == 0)
            return removed;

        var eventType = AuditEventTypeFormatter.FromType(typeof(AgencyRolePermissionsChangedDomainEvent));
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => roleIds.Contains(a.AggregateId) && a.EventType == eventType)
            .Select(a => new { a.AggregateId, a.Payload })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (!removed.TryGetValue(row.AggregateId, out var set))
                removed[row.AggregateId] = set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var permission in RemovedIn(row.Payload, candidates))
                set.Add(permission);
        }
        return removed;
    }

    /// <summary>
    /// The permissions of <paramref name="candidates"/> a role change row's payload (the event as JSON) names, at any scope,
    /// among <c>Removed</c>, matched by name in any letter case as the typed-text rule reads a payload.
    /// </summary>
    internal static IEnumerable<string> RemovedIn(string payload, IReadOnlyCollection<string> candidates)
    {
        try
        {
            using var json = JsonDocument.Parse(payload);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return [];
            return json.RootElement.EnumerateObject()
                .Where(p => string.Equals(p.Name, nameof(AgencyRolePermissionsChangedDomainEvent.Removed), StringComparison.OrdinalIgnoreCase)
                            && p.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(p => p.Value.EnumerateArray())
                .Where(grant => grant.ValueKind == JsonValueKind.String)
                .Select(grant => AgencyRole.PermissionOf(grant.GetString()!))
                .Where(candidates.Contains)
                .ToList();
        }
        catch (JsonException)
        {
            return candidates.Where(p => payload.Contains(p, StringComparison.Ordinal)).ToList();
        }
    }
}
