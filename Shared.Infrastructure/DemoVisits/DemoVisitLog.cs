using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DemoVisits;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces.Keys;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.DemoVisits;

/// <summary>
/// The visits to the public demo, in the accounts database, each call on a context of its own (<see cref="AccountsContextLease"/>), so
/// a visit that cannot be written spoils nothing of the sign-in it belongs to.
/// </summary>
public sealed class DemoVisitLog(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DemoVisitLog> logger) : IDemoVisitLog
{
    private const string Separator = ", ";

    /// <summary>
    /// The most visits recorded in an hour, far above the visitor accounts made in one. The demo's button is free to press, so a machine
    /// pressing it would otherwise fill a list that is kept for a year.
    /// </summary>
    internal const int MostInAnHour = 300;

    /// <summary>
    /// The most of them from one address, so that such a machine leaves room for the people of that hour. An IPv6 address counts as its /64,
    /// which one machine can hold whole, as in <see cref="SignInThrottle"/>. An office behind one address may have more; that many still
    /// say that it came.
    /// </summary>
    internal const int MostFromOneAddressInAnHour = 30;

    /// <summary>No visitor waits longer than this for the ones before them; past it the visit is not recorded.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// One visitor at a time between the count and the new entry: presses at the same moment would otherwise all find room for one more. One
    /// server runs the demo, so this is enough.
    /// </summary>
    private readonly SemaphoreSlim _comingIn = new(1, 1);

    /// <summary>Records that somebody came in. The place is found later (<see cref="DemoVisitUpkeep"/>): nobody waits for it.</summary>
    public Task EnteredAsync(string? sessionId, string role, string? address, bool automatic) =>
        WriteAsync(sessionId, async (db, now) =>
        {
            if (!await _comingIn.WaitAsync(LongestWait))
                throw new TimeoutException();
            try
            {
                if (await IsFullAsync(db.DemoVisits, address, now))
                    return;
                db.DemoVisits.Add(new RecordedDemoVisit
                {
                    SessionId = sessionId!,
                    Roles = role,
                    Address = Shortened(address, RecordedDemoVisit.AddressMaxLength),
                    Automatic = automatic,
                    StartedUtc = now,
                    LastActiveUtc = now,
                });
                await db.SaveChangesAsync();
            }
            finally
            {
                _comingIn.Release();
            }
        });

    /// <summary>
    /// Records that a visitor took another role: the same visit, in the session that took the earlier one's place. Only coming in begins
    /// a visit, so one that nobody recorded stays unrecorded, and changing roles, however often and however many at once, adds none.
    /// </summary>
    public Task RoleChangedAsync(string earlierSessionId, string? sessionId, string role) =>
        WriteAsync(sessionId, (db, now) => db.DemoVisits.Where(v => v.SessionId == earlierSessionId).ExecuteUpdateAsync(set => set
            .SetProperty(v => v.SessionId, sessionId!)
            .SetProperty(v => v.LastActiveUtc, now)
            // No role's name is part of another's (DemoVisitorRoles).
            .SetProperty(v => v.Roles, v => v.Roles.Contains(role) ? v.Roles : v.Roles + Separator + role)));

    /// <summary>For the request alone, which asks for the permission and is audited: whoever writes the visits is not offered the list.</summary>
    async Task<DemoVisitsDto> IDemoVisitLog.ReadAsync(bool automatic, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var visits = lease.Context.DemoVisits.AsNoTracking();
        var (items, total, page) = await visits.Where(v => v.Automatic == automatic)
            .OrderByDescending(v => v.StartedUtc).ThenBy(v => v.Id)
            .Select(v => new DemoVisitDto(v.Id, v.StartedUtc, v.LastActiveUtc, v.Roles, v.Address, v.City, v.Region, v.Country))
            .ReadPageAsync(pageNumber, pageSize, cancellationToken);
        var week = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        return new DemoVisitsDto(
            new PagedResult<DemoVisitDto>(items, total, page, pageSize),
            await visits.CountAsync(v => !v.Automatic && v.StartedUtc >= week, cancellationToken),
            automatic ? total : await visits.CountAsync(v => v.Automatic, cancellationToken));
    }

    private static async Task<bool> IsFullAsync(DbSet<RecordedDemoVisit> visits, string? address, DateTime now)
    {
        var (hour, holder) = (now.AddHours(-1), HolderOf(address));
        var addresses = await visits.Where(v => v.StartedUtc > hour).Select(v => v.Address).ToListAsync();
        return addresses.Count >= MostInAnHour || addresses.Count(a => HolderOf(a) == holder) >= MostFromOneAddressInAnHour;

        static string HolderOf(string? address) => InterfaceRefusedCalls.AddressOf(IPAddress.TryParse(address, out var parsed) ? parsed : null);
    }

    /// <summary>
    /// The visitor is signed in already, so a visit that cannot be written is only named in the log, and by the kind of error alone: a
    /// database's own words can hold the address.
    /// </summary>
    private async Task WriteAsync(string? sessionId, Func<AuthDbContext, DateTime, Task> write)
    {
        if (sessionId is null)
            return;
        try
        {
            await using var lease = AccountsContextLease.Create(scopes);
            await write(lease.Context, clock.GetUtcNow().UtcDateTime);
        }
        catch (Exception exception)
        {
            logger.LogWarning("A visit to the demo could not be recorded ({Error}).", exception.GetType().Name);
        }
    }

    internal static string? Shortened(string? text, int length) =>
        text is null || text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
