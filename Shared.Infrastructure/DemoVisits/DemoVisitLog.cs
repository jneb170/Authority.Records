using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DemoVisits;
using Shared.Infrastructure.Identity;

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
    /// The most of them from one address, so that such a machine leaves room for the people of that hour. An office behind one address
    /// may have more; that many still say that it came.
    /// </summary>
    internal const int MostFromOneAddressInAnHour = 30;

    /// <summary>Records that somebody came in. The place is found later (<see cref="DemoVisitUpkeep"/>): nobody waits for it.</summary>
    public Task EnteredAsync(string? sessionId, string role, string? address, bool automatic) =>
        WriteAsync(sessionId, async (visits, now) =>
        {
            if (!await IsFullAsync(visits, address, now))
                visits.Add(New(sessionId!, role, address, automatic, now, now));
        });

    /// <summary>
    /// Records that a visitor took another role: the same visit, in the session that took the earlier one's place. A visit nobody
    /// recorded (one begun before visits were) begins here, at the time its first session did.
    /// </summary>
    public Task RoleChangedAsync(string earlierSessionId, string? sessionId, string role, DateTime sinceUtc, string? address, bool automatic) =>
        WriteAsync(sessionId, async (visits, now) =>
        {
            if (await visits.FirstOrDefaultAsync(v => v.SessionId == earlierSessionId) is not { } visit)
            {
                if (await IsFullAsync(visits, address, now))
                    return;
                visits.Add(New(sessionId!, role, address, automatic, sinceUtc, now));
                return;
            }
            visit.SessionId = sessionId!;
            visit.LastActiveUtc = now;
            if (!visit.Roles.Split(Separator).Contains(role))
                visit.Roles += Separator + role;
        });

    public async Task<DemoVisitsDto> ReadAsync(bool automatic, int pageNumber, int pageSize, CancellationToken cancellationToken = default)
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
        var (hour, from) = (now.AddHours(-1), AsKept(address));
        var lately = visits.Where(v => v.StartedUtc > hour);
        return await lately.CountAsync(v => v.Address == from) >= MostFromOneAddressInAnHour || await lately.CountAsync() >= MostInAnHour;
    }

    private static string? AsKept(string? address) => Shortened(address, RecordedDemoVisit.AddressMaxLength);

    private static RecordedDemoVisit New(string sessionId, string role, string? address, bool automatic, DateTime startedUtc, DateTime now) => new()
    {
        SessionId = sessionId,
        Roles = role,
        Address = AsKept(address),
        Automatic = automatic,
        StartedUtc = startedUtc,
        LastActiveUtc = now,
    };

    /// <summary>
    /// The visitor is signed in already, so a visit that cannot be written is only named in the log, and by the kind of error alone: a
    /// database's own words can hold the address.
    /// </summary>
    private async Task WriteAsync(string? sessionId, Func<DbSet<RecordedDemoVisit>, DateTime, Task> write)
    {
        if (sessionId is null)
            return;
        try
        {
            await using var lease = AccountsContextLease.Create(scopes);
            await write(lease.Context.DemoVisits, clock.GetUtcNow().UtcDateTime);
            await lease.Context.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning("A visit to the demo could not be recorded ({Error}).", exception.GetType().Name);
        }
    }

    internal static string? Shortened(string? text, int length) =>
        text is null || text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
