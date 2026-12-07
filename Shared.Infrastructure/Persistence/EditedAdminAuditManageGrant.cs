using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives <c>audit.manage</c> to each Admin role an agency edited, once (roadmap 1.4, the PR 5c follow-up; the owner's ruling
/// of 6 December 2026, 19:27 UTC, <c>Documents/specs/1.4-complete-audit.md</c>, "Owner decisions"). An edited role stores
/// its whole permission list and never picks up a permission later added to its default, and nobody gives a role what they
/// do not hold (1.3, D37). So in an agency whose Admin role was edited before PR 5c added <c>audit.manage</c> to the Admin
/// default, nobody held it and nobody could give it: the agency's audit settings and its audit-read and integrity rows were
/// out of its reach.
/// <para>
/// Which roles: an Admin role an agency edited (<see cref="AgencyRole.Permissions"/> not null), not deleted, that holds no
/// grant of <c>audit.manage</c>. A role that never changed, or was reset, follows the default and holds it already; other
/// roles do not hold it by default, so get nothing. A role the agency took it off is left without it: its change row names
/// it among <c>Removed</c> (on the Roles page or by an imported configuration). A role that holds no <c>audit.read</c> gets it
/// all the same, as the owner ruled: the Admin role is the one that can pass it on (D37), so an agency that keeps the audit
/// log apart from administration moves it to its audit role on the Roles page, which it could not do if nobody held it.
/// </para>
/// <para>
/// Each role is changed as the Roles page changes one (<see cref="AgencyRole.SetPermissions"/>): its other grants are kept
/// as stored, scopes included, and the application writes the role's change row (<c>AgencyRolePermissionsChanged</c>,
/// added <c>audit.manage</c>, by the system, in the role's agency), which the row MAC interceptor MACs. Not SQL in a
/// migration: a row a migration inserts has no MAC and is reported as a break (the runbook's migration rule 7). A list that
/// then equals the default is stored as following it, as the Roles page stores one.
/// </para>
/// <para>
/// Once: the grants and <see cref="CompletedDataStep"/> commit together, and a database whose step is done never runs it
/// again, so a role an agency strips of <c>audit.manage</c> afterwards keeps it off. A fresh database (no roles) only marks
/// the step done. Best effort: a failure is logged, startup continues, nothing of the step is kept, and the next start tries
/// again. No schema change, so the previous image runs on the result.
/// </para>
/// </summary>
public static class EditedAdminAuditManageGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.4/edited-admin-audit-manage";

    /// <summary>The permission given, as <see cref="Permissions.AuditManage"/> names it.</summary>
    internal const string Permission = Permissions.AuditManage;

    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        try
        {
            using var system = SystemAccess.Begin();
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == StepKey, cancellationToken))
                return;

            var granted = await GrantAsync(db, scope.ServiceProvider.GetRequiredService<ITenantProvider>(), logger, cancellationToken);

            // Nothing has read the roles yet at start-up; a cache that did must not keep the old lists.
            var cache = scope.ServiceProvider.GetService<IAgencyRolePermissions>();
            foreach (var agencyId in granted.Select(r => r.AgencyId).Distinct())
                cache?.Invalidate(agencyId);
            if (granted.Count > 0)
                logger.LogWarning(
                    "Gave audit.manage to {Count} edited Admin roles (roadmap 1.4, the PR 5c follow-up), of agencies {Agencies}.",
                    granted.Count, string.Join(", ", granted.Select(r => r.AgencyId)));
        }
        catch (Exception ex)
        {
            if (await CompletedMeanwhileAsync(services))
            {
                // Another start ran the step at the same time and won (a duplicate mark, or a role it changed first).
                logger.LogInformation(ex, "Another start gave audit.manage to edited Admin roles at the same time; nothing to do.");
                return;
            }
            logger.LogError(ex,
                "Giving audit.manage to edited Admin roles failed. Continuing startup; nothing of it was kept, and the next " +
                "start tries again. Until then those agencies hold no audit.manage (the runbook: restore the role to its default).");
        }
    }

    /// <summary>Whether the step is marked done now, read afresh; false when that cannot be read either.</summary>
    private static async Task<bool> CompletedMeanwhileAsync(IServiceProvider services)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<CompletedDataStep>()
                .AnyAsync(s => s.Key == StepKey);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives <see cref="Permission"/> to each edited Admin role that lacks it and was not stripped of it, and marks the step
    /// done, in one transaction. Returns the roles changed. <paramref name="tenant"/> is the context's tenant provider: each
    /// jurisdiction's roles are saved under it, so their change rows go to that jurisdiction.
    /// </summary>
    internal static async Task<IReadOnlyList<AgencyRole>> GrantAsync(
        AppDbContext db, ITenantProvider tenant, ILogger logger, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == StepKey, cancellationToken))
            return [];

        var defaults = RoleGrants.StoredDefaults(RoleNames.Admin).ToArray();
        // Past every filter: no user is signed in, and the step covers every jurisdiction.
        var edited = await db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => r.RoleName == RoleNames.Admin && !r.IsDeleted && r.Permissions != null)
            .ToListAsync(cancellationToken);
        var lacking = edited.Where(r => !r.EffectiveGrants(defaults).Any(g => AgencyRole.PermissionOf(g) == Permission)).ToList();
        // A grant of it at a scope it cannot be held at (stored by hand) is not widened, and the application ignores it.
        foreach (var role in edited.Where(r => !lacking.Contains(r) && !r.EffectiveGrants(defaults).Contains(Permission)))
            logger.LogWarning(
                "Did not give audit.manage to the edited Admin role {RoleId} of agency {AgencyId}: it holds a grant of it at a scope it cannot be held at.",
                role.Id, role.AgencyId);
        var strippedOf = await StrippedOfPermissionAsync(db, lacking.Select(r => r.Id).ToList(), cancellationToken);
        foreach (var role in lacking.Where(r => strippedOf.Contains(r.Id)))
            logger.LogWarning(
                "Did not give audit.manage to the edited Admin role {RoleId} of agency {AgencyId}: the agency took it off.",
                role.Id, role.AgencyId);

        var granted = new List<AgencyRole>();
        foreach (var jurisdiction in lacking.Where(r => !strippedOf.Contains(r.Id)).GroupBy(r => r.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var role in jurisdiction)
            {
                try
                {
                    // The grants as stored, so a narrower scope, or a name this release does not know, stays as it was.
                    role.SetPermissions([.. role.EffectiveGrants(defaults), Permission], defaults);
                    granted.Add(role);
                }
                catch (ArgumentException ex)
                {
                    // A list the Roles page could not have stored (edited by hand, or too long): left alone, for the runbook.
                    logger.LogWarning(ex,
                        "Did not give audit.manage to the edited Admin role {RoleId} of agency {AgencyId}: its stored list cannot take it.",
                        role.Id, role.AgencyId);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        db.Set<CompletedDataStep>().Add(new CompletedDataStep(StepKey, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return granted;
    }

    /// <summary>Of <paramref name="roleIds"/>, the roles whose change rows name <see cref="Permission"/> as removed.</summary>
    private static async Task<HashSet<Guid>> StrippedOfPermissionAsync(
        AppDbContext db, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        if (roleIds.Count == 0)
            return [];

        var eventType = AuditEventTypeFormatter.FromType(typeof(AgencyRolePermissionsChangedDomainEvent));
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => roleIds.Contains(a.AggregateId) && a.EventType == eventType)
            .Select(a => new { a.AggregateId, a.Payload })
            .ToListAsync(cancellationToken);
        return rows.Where(r => NamesAsRemoved(r.Payload)).Select(r => r.AggregateId).ToHashSet();
    }

    /// <summary>
    /// True when a role change row's payload (the event as JSON) names <see cref="Permission"/>, at any scope, among
    /// <c>Removed</c>. A payload that cannot be read counts when it names the permission anywhere: what may have been taken
    /// off is kept off.
    /// </summary>
    internal static bool NamesAsRemoved(string payload)
    {
        try
        {
            using var json = JsonDocument.Parse(payload);
            // By name in any letter case, as the typed-text rule reads a payload: a camelCase "removed" counts too.
            return json.RootElement.ValueKind == JsonValueKind.Object
                   && json.RootElement.EnumerateObject()
                       .Where(p => string.Equals(p.Name, nameof(AgencyRolePermissionsChangedDomainEvent.Removed), StringComparison.OrdinalIgnoreCase))
                       .Any(p => p.Value.ValueKind == JsonValueKind.Array && p.Value.EnumerateArray().Any(grant =>
                           grant.ValueKind == JsonValueKind.String && AgencyRole.PermissionOf(grant.GetString()!) == Permission));
        }
        catch (JsonException)
        {
            return payload.Contains(Permission, StringComparison.Ordinal);
        }
    }
}
