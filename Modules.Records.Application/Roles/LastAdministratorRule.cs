using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The last-administrator rule (roadmap 1.3R, R14, over what 1.3 PR 7b built for one day): an agency that has an administrator on a day,
/// today or any later one, keeps one on it. An administrator of an agency is an active member of it with a home agency (so not a
/// jurisdiction admin, whom only Super manages, and who would otherwise let the agency lose all its own administrators), no Super user
/// (whose session works in no agency, whatever else the account holds), who holds
/// both <c>admin.users</c> and <c>admin.roles</c> there that day, by a standing role or one assigned for the day, as the roles are
/// stored and before module switches and unit limits.
/// </summary>
/// <remarks>
/// <para>
/// Asked before anything is saved, on every path that can take an administrator away: a standing role taken away, an account
/// deactivated, deleted or taken out of an agency (<see cref="ThrowIfLeftWithoutAsync"/>, in each agency the person belongs to, since a
/// standing role is global and an account is active or deleted for all of them at once), whoever does it, a Super user included; an
/// assignment ended, revoked or cancelled (the same, with what is left of it); and a role's grants changed, reset, by Super too, or
/// imported (<see cref="ThrowIfRoleChangesLeaveWithoutAsync"/>). Retiring a role is refused while anyone holds it, so it takes nobody's
/// access. A day on which there was none already is not the change's doing, so a new agency may be given its first administrator for a
/// time.
/// </para>
/// <para>
/// <b>Not asked</b> by what no person decides on the day: an assignment that reaches its last day (it was asked when the administrator
/// beside it was taken away), a demo visitor's account that is removed (never counted), the lock-out of an account nobody has
/// used (roadmap 1.5 PR 8), which happens all the same, and the start-up setting that makes an existing account the first Super user
/// (<c>SuperUserBootstrapper</c>, which logs a warning): whoever runs the host decides that, and no page is open to refuse it on.
/// </para>
/// <para>
/// The checks and the saves they cover take turns (<see cref="EnterAsync(Guid, CancellationToken)"/>), so two administrators cannot
/// each be let go on the strength of the other.
/// </para>
/// </remarks>
public sealed class LastAdministratorRule(
    IUserRoleStore store,
    IAgencyRolePermissions roles,
    IUserOrganization organization,
    IAgencyDirectory agencies,
    IAccessChangeLock locks)
{
    /// <summary>The refusal's code, in a refusal returned as a code and text.</summary>
    public const string Code = "LastAdministrator";

    /// <summary>What an administrator holds, with what those need to be held at all (D34).</summary>
    private static readonly IReadOnlyList<string> Needed = new[] { Permissions.AdminUsers, Permissions.AdminRoles }
        .SelectMany(p => PermissionCatalog.Requires(p).Prepend(p)).Distinct(StringComparer.Ordinal).ToList();

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>How long the process's part of a turn is waited for: longer than whoever holds it waits for the database's lock.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Waits for the turn to change who holds what in <paramref name="agencyId"/>, and holds it until the result is disposed, when the
    /// change is saved: one at a time in this process, whatever the agency, and in the agency across every instance of the application
    /// (<see cref="IAccessChangeLock"/>). Taken by every save the rule covers; by every save the separation checks of roadmap 1.3
    /// PR 7c read (each role save, the configuration import, and each save of a user that gives roles), so a role change and a
    /// user's roles never pass a check on each other's old state; and by the module changes and the changes of a setting whose move is
    /// checked (1.3R PR 4a), so two modules switched on at once in one instance don't each miss what the other opens (the modules an
    /// instance has cached may be minutes behind another's); and by the agency or non-agency marker of a person (1.3R PR 5c), so that
    /// nobody is marked in an agency a save is taking them out of. Never taken twice on one path: it is not re-entrant. A turn not had in
    /// time is refused (<see cref="AccessChangeBusyException"/>), with nothing changed.
    /// </summary>
    public Task<IAsyncDisposable> EnterAsync(Guid agencyId, CancellationToken cancellationToken) =>
        EnterAsync(() => Task.FromResult<IReadOnlyCollection<Guid>>([agencyId]), cancellationToken);

    /// <summary>
    /// As <see cref="EnterAsync(Guid, CancellationToken)"/>, in each agency <paramref name="userId"/> belongs to, whose administrator they may
    /// be, and in <paramref name="andIn"/>, those the save adds. The people of no agency take turns with each other, so one whom another
    /// instance makes an agency's administrator meanwhile is seen as one. Nobody is found for an id that is no account's:
    /// <paramref name="andIn"/> alone.
    /// </summary>
    public Task<IAsyncDisposable> EnterForUserAsync(Guid userId, IEnumerable<Guid> andIn, CancellationToken cancellationToken)
    {
        var added = andIn.ToList();
        return EnterAsync(
            async () => await store.FindAsync(userId, cancellationToken) is { } account
                ? (account.Agencies.Count > 0 ? account.Agencies : [Guid.Empty]).Union(added).ToList()
                : added,
            cancellationToken);
    }

    private async Task<IAsyncDisposable> EnterAsync(Func<Task<IReadOnlyCollection<Guid>>> agenciesNow, CancellationToken cancellationToken)
    {
        var process = await SerializeAsync(cancellationToken);
        try
        {
            var asked = await agenciesNow();
            while (true)
            {
                var held = await TakeAsync(asked, cancellationToken);
                if (held is null)
                    return new Turn(null, process);
                try
                {
                    // Another instance may have put the person in one more agency before the turn was had.
                    var now = await agenciesNow();
                    if (now.All(asked.Contains))
                    {
                        // Nor does this process know of the roles it changed: they are read again, as stored.
                        foreach (var agencyId in asked)
                            roles.Invalidate(agencyId);
                        return new Turn(held, process);
                    }
                    asked = now;
                }
                catch
                {
                    await held.DisposeAsync();
                    throw;
                }
                await held.DisposeAsync();
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private async Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken)
    {
        try
        {
            return await locks.TakeAsync(agencyIds, cancellationToken);
        }
        catch (TimeoutException late)
        {
            throw new AccessChangeBusyException(late);
        }
    }

    /// <summary>
    /// The part of a turn within this process (<see cref="EnterAsync(Guid, CancellationToken)"/>), which is all of it where one process has
    /// the store to itself. A save takes the whole turn; this is for a test that keeps one waiting.
    /// </summary>
    public static async Task<IDisposable> SerializeAsync(CancellationToken cancellationToken)
    {
        if (!await Gate.WaitAsync(Longest, cancellationToken))
            throw new AccessChangeBusyException();
        return new Release();
    }

    /// <summary>
    /// Throws <see cref="LastAdministratorRefusedException"/>, naming the agencies and the first day of each, when the change of an account
    /// from <paramref name="before"/> to <paramref name="after"/> (null: the account deleted) leaves one of its agencies with no
    /// administrator on a day, today or later, on which it has one; returns otherwise.
    /// </summary>
    public async Task ThrowIfLeftWithoutAsync(UserRoleAccount before, UserRoleAccount? after, CancellationToken cancellationToken)
    {
        IReadOnlyList<UserRoleAccount> changed = after is null ? [] : [after];
        var left = new List<(Guid AgencyId, DateOnly From)>();
        foreach (var agencyId in before.Agencies)
        {
            // Nobody else is read when the person is as much of an administrator there as before.
            var today = organization.TodayIn(agencyId);
            if (FirstDayWithout(agencyId, today, [before], changed, HeldPermissions.NoChanges) is null)
                continue;
            var accounts = await store.GetAgencyAccountsAsync(agencyId, cancellationToken);
            var others = accounts.Where(a => a.UserId != before.UserId).ToList();
            // An account that is not one of the agency's (another jurisdiction's) is not counted now either.
            if (others.Count < accounts.Count
                && FirstDayWithout(agencyId, today, [.. others, before], [.. others, .. changed], HeldPermissions.NoChanges) is { } from)
                left.Add((agencyId, from));
        }
        await RefuseAsync(left, cancellationToken);
    }

    /// <summary>
    /// Throws <see cref="LastAdministratorRefusedException"/> when <paramref name="changes"/> to what roles of <paramref name="agencyId"/>
    /// grant, saved together, leave it with no administrator on a day, today or later, on which it has one; returns otherwise.
    /// </summary>
    public async Task ThrowIfRoleChangesLeaveWithoutAsync(
        Guid agencyId, IReadOnlyDictionary<string, RolePermissionChange> changes, CancellationToken cancellationToken)
    {
        if (!changes.Values.Any(c => Needed.Any(p => c.Before.Contains(p) && !c.After.Contains(p))))
            return;
        var accounts = await store.GetAgencyAccountsAsync(agencyId, cancellationToken);
        if (FirstDayWithout(agencyId, organization.TodayIn(agencyId), accounts, accounts, changes) is { } from)
            await RefuseAsync([(agencyId, from)], cancellationToken);
    }

    /// <summary>
    /// The first day from <paramref name="today"/> on which one of <paramref name="before"/> is an administrator and none of
    /// <paramref name="after"/> is; null when there is none. Asked of each day on which what any of them holds changes: what is so on
    /// it is so until the next.
    /// </summary>
    private DateOnly? FirstDayWithout(
        Guid agencyId, DateOnly today, IReadOnlyCollection<UserRoleAccount> before, IReadOnlyCollection<UserRoleAccount> after,
        IReadOnlyDictionary<string, RolePermissionChange> changes)
    {
        bool AnyOf(IEnumerable<UserRoleAccount> accounts, DateOnly day, bool changed) => accounts.Any(account =>
            account.IsActive && account.HomeAgencyId != Guid.Empty && !account.Roles.Contains(RoleNames.Super)
            && HeldPermissions.On(roles, agencyId, account, day, changes, changed) is var held && Needed.All(held.Contains));

        foreach (var day in before.Concat(after).SelectMany(a => a.ChangesIn(agencyId, today, to: null)).Distinct().Order())
            if (AnyOf(before, day, changed: false) && !AnyOf(after, day, changed: true))
                return day;
        return null;
    }

    private async Task RefuseAsync(IReadOnlyList<(Guid AgencyId, DateOnly From)> left, CancellationToken cancellationToken)
    {
        if (left.Count == 0)
            return;
        var names = new List<string>();
        foreach (var (agencyId, from) in left)
        {
            var name = (await agencies.FindAsync(agencyId, cancellationToken))?.Name is { Length: > 0 } known ? known : "One of their agencies";
            names.Add(from > organization.TodayIn(agencyId) ? $"{name} (from {from:yyyy-MM-dd})" : name);
        }
        throw new LastAdministratorRefusedException(
            $"{string.Join(", ", names)} would be left with no administrator: an active user of the agency, with a home agency, "
            + "who holds admin.users and admin.roles there. Nothing was changed. Make another user an administrator there first"
            + $"{(left.Any(l => l.From > organization.TodayIn(l.AgencyId)) ? ", for those days too" : "")}.",
            left.Min(l => l.From));
    }

    private sealed class Release : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                Gate.Release();
        }
    }

    private sealed class Turn(IAsyncDisposable? held, IDisposable process) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (held is not null)
                    await held.DisposeAsync();
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}

/// <summary>
/// A change refused because it would leave an agency with no administrator (<see cref="LastAdministratorRule"/>).
/// <c>/api/v1</c> answers 409 with the problem code <see cref="Code"/> and the <see cref="Date"/>: the change is valid, the agency's
/// state refuses it.
/// </summary>
/// <param name="date">The first day an agency would be without one.</param>
public sealed class LastAdministratorRefusedException(string message, DateOnly date) : InvalidOperationException(message)
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "last-administrator";

    /// <summary>The first day, today or later, on which an agency would have no administrator, in the agency's time.</summary>
    public DateOnly Date { get; } = date;
}
