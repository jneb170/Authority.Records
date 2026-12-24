using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// <see cref="IUserAgencyRoles"/> over Identity and the dated assignments (roadmap 1.3R PRs 5a and 5b, R12): the roles the account
/// holds in the agency on the agency's day (<see cref="UserRoleAccount.RolesIn"/>, <see cref="IUserOrganization.TodayIn"/>), less those the agency retired and any key it does not have, which
/// <see cref="IAgencyRolePermissions.ActiveRoles"/> answers from its own cache, so a role retired or reinstated needs nothing
/// dropped here. The accounts come from <see cref="UserAgencyRoleCache"/>.
/// </summary>
public sealed class UserAgencyRoles(
    IServiceScopeFactory scopes, IAgencyRolePermissions agencyRoles, IUserOrganization organization, UserAgencyRoleCache cache) : IUserAgencyRoles
{
    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId) => Active(agencyId, userId, a => a.RolesIn(agencyId, organization.TodayIn(agencyId)));

    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId, DateOnly on) => Active(agencyId, userId, a => a.RolesIn(agencyId, on));

    public IReadOnlyList<string> RolesForGood(Guid agencyId, Guid userId)
        => Active(agencyId, userId, a => a.RolesThroughout(agencyId, organization.TodayIn(agencyId), to: null));

    public IReadOnlyList<string> RolesNowOrLater(Guid agencyId, Guid userId)
        => Active(agencyId, userId, a => a.RolesFrom(agencyId, organization.TodayIn(agencyId)));

    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> RolesOf(Guid agencyId, IReadOnlyCollection<Guid> userIds)
    {
        if (userIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();
        var today = organization.TodayIn(agencyId);
        return cache.Get(userIds, Load).ToDictionary(a => a.Key, a => a.Value is null ? [] : Active(agencyId, a.Value.RolesIn(agencyId, today)));
    }

    public IReadOnlyDictionary<Guid, IReadOnlyList<HeldRole>> HoldingsNowOrLater(Guid agencyId, IReadOnlyCollection<Guid> userIds)
    {
        if (userIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<HeldRole>>();
        var today = organization.TodayIn(agencyId);
        return cache.Get(userIds, Load).ToDictionary(a => a.Key, a => a.Value is null ? [] : Active(agencyId, a.Value.HoldingsFrom(agencyId, today), h => h.Role));
    }

    private IReadOnlyList<string> Active(Guid agencyId, Guid userId, Func<UserRoleAccount, IReadOnlyList<string>> held)
        => userId != Guid.Empty && cache.Get([userId], Load)[userId] is { } account ? Active(agencyId, held(account)) : [];

    private IReadOnlyList<string> Active(Guid agencyId, IReadOnlyList<string> held) => Active(agencyId, held, role => role);

    /// <summary>Those of <paramref name="held"/> whose role is an active one of the agency, in its order.</summary>
    private IReadOnlyList<T> Active<T>(Guid agencyId, IReadOnlyList<T> held, Func<T, string> roleOf)
    {
        // With no agency there are no agency's roles to compare with: the standing roles, as the sign-in's claims carry them.
        if (agencyId == Guid.Empty || held.Count == 0)
            return held;
        return [.. agencyRoles.ActiveRoles(agencyId).Prepend(RoleNames.Super)
            .SelectMany(role => held.Where(h => string.Equals(roleOf(h), role, StringComparison.Ordinal)))];
    }

    // Synchronous, as the checks are; on an accounts context of its own (AccountsContextLease), which a circuit's checks need.
    private Dictionary<Guid, UserRoleAccount> Load(IReadOnlyCollection<Guid> userIds)
    {
        using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var ids = userIds.Select(id => id.ToString("D")).ToList();
        var users = db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.IsActive })
            .ToList();
        var roles = UserRoleStore.RoleNamesOf(db, ids).ToList().ToLookup(r => r.UserId, r => r.Role, StringComparer.Ordinal);
        var memberships = UserRoleStore.MembershipsOf(db, ids).ToList().ToLookup(m => m.UserId, m => m.AgencyId, StringComparer.Ordinal);
        var assignments = UserRoleStore.AssignmentsOf(db, ids).ToList().ToLookup(a => a.UserId, a => a.Role, StringComparer.Ordinal);
        return users.ToDictionary(
            u => Guid.Parse(u.Id),
            u => UserRoleStore.Account(
                Guid.Parse(u.Id), u.JurisdictionId, u.AgencyId, u.IsActive, roles[u.Id], memberships[u.Id], assignments[u.Id]));
    }
}

/// <summary>
/// The accounts <see cref="UserAgencyRoles"/> answers from, shared by every circuit and request. An account is dropped by every
/// save that touches it, its roles or its agencies (<see cref="UserAgencyRoleCacheInterceptor"/>), whichever service made it
/// (roadmap 1.3R, R15), and expires after <see cref="Lifetime"/> as a backstop for a change made by another process.
/// </summary>
/// <remarks>
/// Kept per user rather than per user, agency and date: what is stored of a user is the same for every agency and day, and what
/// differs (the agency's active roles, and the date) is worked out from it at each question, so an assignment starts and ends at
/// the agency's midnight with nothing dropped.
/// </remarks>
public sealed class UserAgencyRoleCache(TimeProvider? time = null)
{
    /// <summary>
    /// One minute, as an open session's own check (<see cref="ActiveUserSecurityStampValidator.ValidationInterval"/>): a role
    /// taken away by another process stops no later than it did while the sign-in's claims carried it.
    /// </summary>
    internal static readonly TimeSpan Lifetime = ActiveUserSecurityStampValidator.ValidationInterval;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly Lock _gate = new();
    private long _generation;
    private DateTimeOffset _sweptAt;

    /// <param name="Account">Null for a user the store has no account for.</param>
    private readonly record struct Entry(UserRoleAccount? Account, DateTimeOffset LoadedAt);

    /// <summary>The account of each of <paramref name="userIds"/>, null for one there is not; those not kept are read together.</summary>
    public IReadOnlyDictionary<Guid, UserRoleAccount?> Get(
        IReadOnlyCollection<Guid> userIds, Func<IReadOnlyCollection<Guid>, IReadOnlyDictionary<Guid, UserRoleAccount>> load)
    {
        var now = _time.GetUtcNow();
        var found = new Dictionary<Guid, UserRoleAccount?>(userIds.Count);
        List<Guid>? missing = null;
        foreach (var id in userIds)
        {
            if (_entries.TryGetValue(id, out var entry) && now - entry.LoadedAt < Lifetime)
                found[id] = entry.Account;
            else if (found.TryAdd(id, null))
                (missing ??= []).Add(id);
        }
        if (missing is null)
            return found;

        var generation = Interlocked.Read(ref _generation);
        var loaded = load(missing);
        foreach (var id in missing)
            found[id] = loaded.GetValueOrDefault(id);

        lock (_gate)
        {
            // Kept only if no account changed while these were read; otherwise the next check reads again.
            if (_generation != generation)
                return found;
            foreach (var id in missing)
                _entries[id] = new Entry(found[id], now);
            // People who have not been asked about for a while (a demo's visitors by the hundred) are let go of.
            if (now - _sweptAt < Lifetime)
                return found;
            _sweptAt = now;
            foreach (var (id, entry) in _entries)
                if (now - entry.LoadedAt >= Lifetime)
                    _entries.TryRemove(id, out _);
        }
        return found;
    }

    /// <summary>Forgets <paramref name="userIds"/>, after a change of them was saved.</summary>
    public void Invalidate(IEnumerable<Guid> userIds)
    {
        lock (_gate)
        {
            _generation++;
            foreach (var id in userIds)
                _entries.TryRemove(id, out _);
        }
    }

    /// <summary>Forgets everybody, after a change that is not one user's (an Identity role renamed or deleted).</summary>
    public void InvalidateAll()
    {
        lock (_gate)
        {
            _generation++;
            _entries.Clear();
        }
    }
}
