using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The dated role assignments (roadmap 1.3R PR 5b, <see cref="IRoleAssignments"/>), each call on an accounts context of its own
/// (<see cref="AccountsContextLease"/>), as <see cref="UserRoleStore"/> works. What was read of the person's roles is dropped by
/// the context itself (<see cref="UserAgencyRoleCacheInterceptor"/>), so a change counts at the next check of an open session.
/// </summary>
public sealed class RoleAssignments(IServiceScopeFactory scopes, TimeProvider? time = null) : IRoleAssignments
{
    private const string NotFound = "Role assignment not found.";
    private const string ChangedMeanwhile = "Someone else changed this role assignment at the same time. Reload it and try again.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<RoleAssignmentDetails>> OfUserAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var id = userId.ToString("D");
        var rows = await lease.Context.RoleAssignments.AsNoTracking()
            .Where(a => a.AgencyId == agencyId && a.UserId == id)
            .ToListAsync(cancellationToken);
        return rows.OrderByDescending(a => a.StartsOn).ThenByDescending(a => a.AssignedAtUtc).ThenBy(a => a.Id).Select(Details).ToList();
    }

    public async Task<RoleAssignmentDetails?> FindAsync(Guid agencyId, Guid assignmentId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.RoleAssignments.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == assignmentId && a.AgencyId == agencyId, cancellationToken) is { } row
            ? Details(row)
            : null;
    }

    public async Task<IReadOnlyList<RoleHolding>> HoldersAsync(
        Guid agencyId, string role, DateOnly on, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var memberIds = db.UserAgencies.Where(m => m.AgencyId == agencyId).Select(m => m.UserId);
        var visitorIds = db.UserClaims.Where(c => c.ClaimType == DemoUserMatching.DemoVisitorClaimType).Select(c => c.UserId);
        var users = await db.Users.AsNoTracking()
            .Where(u => (u.AgencyId == agencyId || memberIds.Contains(u.Id)) && !visitorIds.Contains(u.Id))
            .Where(u => db.Agencies.Any(a => a.Id == agencyId && a.JurisdictionId == u.JurisdictionId))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.IsActive })
            .ToListAsync(cancellationToken);
        var ids = users.Select(u => u.Id).ToList();

        var standing = (await UserRoleStore.RoleNamesOf(db, ids).ToListAsync(cancellationToken))
            .Where(r => string.Equals(r.Role, role, StringComparison.Ordinal))
            .Select(r => r.UserId)
            .ToHashSet(StringComparer.Ordinal);
        var assigned = (await db.RoleAssignments.AsNoTracking()
                .Where(a => a.AgencyId == agencyId && a.RoleKey == role && a.CancelledAtUtc == null && a.RevokedAtUtc == null
                            && a.StartsOn <= on && (a.EndsOn == null || a.EndsOn >= on))
                .ToListAsync(cancellationToken))
            .ToLookup(a => a.UserId, StringComparer.Ordinal);

        return users
            .Where(u => Guid.TryParse(u.Id, out _))
            .SelectMany(u =>
            {
                var name = $"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } full ? full : null;
                var userId = Guid.Parse(u.Id);
                IEnumerable<RoleHolding> held = standing.Contains(u.Id) ? [new RoleHolding(userId, name, u.IsActive, null, null, null)] : [];
                return held.Concat(assigned[u.Id].Select(a => new RoleHolding(userId, name, u.IsActive, a.Id, a.StartsOn, a.EndsOn)));
            })
            .ToList();
    }

    public async Task<IReadOnlySet<string>> KeysNamedAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return (await lease.Context.RoleAssignments.AsNoTracking()
                .Where(a => a.AgencyId == agencyId).Select(a => a.RoleKey).Distinct().ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
    }

    public async Task CheckDaysAsync(NewRoleAssignment assignment, DateOnly today, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        _ = await NewAsync(lease.Context, assignment, today, byUserId: Guid.Empty, cancellationToken);
    }

    public async Task<RoleAssignmentDetails> GiveAsync(
        NewRoleAssignment assignment, RoleAssignmentChange change, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var given = await NewAsync(lease.Context, assignment, change.Today, change.ByUserId, cancellationToken);
        given.Note = change.Note;
        lease.Context.RoleAssignments.Add(given);
        await SaveAsync(lease.Context, given, heldToday: false, change.Today, cancellationToken);
        return Details(given);
    }

    /// <summary>The assignment as it would be given, not yet added to <paramref name="db"/>; refused when its days can't be given.</summary>
    private async Task<RoleAssignment> NewAsync(
        AuthDbContext db, NewRoleAssignment assignment, DateOnly today, Guid byUserId, CancellationToken cancellationToken)
    {
        var userId = assignment.UserId.ToString("D");
        var given = RoleAssignment.Give(
            userId, assignment.AgencyId, assignment.Role, assignment.StartsOn, assignment.EndsOn, today, byUserId, Now());

        var others = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.UserId == userId && a.AgencyId == assignment.AgencyId && a.RoleKey == assignment.Role)
            .ToListAsync(cancellationToken);
        return others.OrderBy(a => a.StartsOn).FirstOrDefault(a => a.Overlaps(given.StartsOn, given.EndsOn)) is { } other
            ? throw new DomainException("role-assignment.overlap",
                $"They already have this role {Days(other.StartsOn, other.EndsOn)}. Give it for other days, or end that one first.")
            : given;
    }

    public Task<RoleAssignmentDetails> EndAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, DateOnly endsOn, RoleAssignmentChange change, CancellationToken cancellationToken = default)
        => ChangeAsync(agencyId, assignmentId, expectedVersion, change, a => a.End(endsOn, change.Today, change.ByUserId, Now()), cancellationToken);

    public Task<RoleAssignmentDetails> RevokeAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change, CancellationToken cancellationToken = default)
        => ChangeAsync(agencyId, assignmentId, expectedVersion, change, a => a.Revoke(change.Today, change.ByUserId, Now()), cancellationToken);

    public Task<RoleAssignmentDetails> CancelAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change, CancellationToken cancellationToken = default)
        => ChangeAsync(agencyId, assignmentId, expectedVersion, change, a => a.Cancel(change.Today, change.ByUserId, Now()), cancellationToken);

    /// <summary>
    /// Stops, on <paramref name="db"/> and for its next save, every assignment of <paramref name="userId"/> that grants or will,
    /// in <paramref name="agencies"/>, or in every agency when null (R29): somebody who leaves an agency, or whose account is
    /// deleted, holds nothing there, and being added again gives nothing back. In the save that takes them out, so neither is
    /// ever done without the other.
    /// </summary>
    /// <param name="todayIn">Today in an agency's time zone.</param>
    /// <param name="nameOf">An agency's name for a role, which the audit row says beside the key (R24).</param>
    public static async Task WithdrawAllAsync(
        AuthDbContext db, string userId, IReadOnlyCollection<Guid>? agencies, Func<Guid, DateOnly> todayIn, Func<Guid, string, string> nameOf,
        Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        if (agencies is { Count: 0 })
            return;
        var open = await db.RoleAssignments
            .Where(a => a.UserId == userId && a.CancelledAtUtc == null && a.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var assignment in open.Where(a => agencies is null || agencies.Contains(a.AgencyId)))
        {
            var today = todayIn(assignment.AgencyId);
            if (!assignment.LastsUntil(today))
                continue;
            assignment.Note = new RoleAssignmentNote(nameOf(assignment.AgencyId, assignment.RoleKey), []);
            assignment.Withdraw(today, byUserId, nowUtc);
        }
    }

    private async Task<RoleAssignmentDetails> ChangeAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change, Action<RoleAssignment> apply,
        CancellationToken cancellationToken)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var assignment = await db.RoleAssignments.SingleOrDefaultAsync(a => a.Id == assignmentId && a.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(NotFound);
        if (assignment.Version != expectedVersion)
            throw new DbUpdateConcurrencyException(ChangedMeanwhile);

        var heldToday = assignment.Overlaps(change.Today, change.Today);
        assignment.Note = change.Note;
        apply(assignment);
        if (change.Allow is { } allow)
            await allow(assignment.LastsUntil(change.Today)
                ? new AssignedRole(assignment.AgencyId, assignment.RoleKey, assignment.StartsOn, assignment.EndsOn)
                : null);
        await SaveAsync(db, assignment, heldToday, change.Today, cancellationToken);
        return Details(assignment);
    }

    /// <summary>
    /// Saves a change of <paramref name="assignment"/>. One that gives or takes a role today also ends the person's sessions, in the
    /// same save and as a standing role given or taken does (<see cref="UserRoleStore"/>): their security stamp moves, so each is
    /// refused at its next check and they sign in again (IA-11; the owner's ruling of 9 December, about 21:05 UTC, 1.5 question 3).
    /// A role that starts or ends by its date does not: the 12-hour limit does. Nobody changes their own (D27), so nobody ends the
    /// session they work in.
    /// </summary>
    private static async Task SaveAsync(
        AuthDbContext db, RoleAssignment assignment, bool heldToday, DateOnly today, CancellationToken cancellationToken)
    {
        if (assignment.Overlaps(today, today) != heldToday
            && await db.Users.SingleOrDefaultAsync(u => u.Id == assignment.UserId, cancellationToken) is { } user)
        {
            user.SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private DateTime Now() => _time.GetUtcNow().UtcDateTime;

    private static string Days(DateOnly from, DateOnly? to) =>
        to is { } last ? $"from {from:yyyy-MM-dd} to {last:yyyy-MM-dd}" : $"from {from:yyyy-MM-dd}, with no last day";

    private static RoleAssignmentDetails Details(RoleAssignment a) => new(
        a.Id, Guid.Parse(a.UserId), a.RoleKey, a.StartsOn, a.EndsOn, a.AssignedByUserId, a.AssignedAtUtc, a.EndedByUserId, a.EndedAtUtc,
        a.RevokedByUserId, a.RevokedAtUtc, a.CancelledByUserId, a.CancelledAtUtc, a.Version);
}
