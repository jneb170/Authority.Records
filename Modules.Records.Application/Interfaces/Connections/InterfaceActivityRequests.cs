using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Connections;

/// <summary>
/// One connection's traffic in counts, for the Interfaces page and a connection's overview (roadmap 1G.0 PR 6): how many
/// messages, never which or what they hold. In set-up or test the counts are of test messages, otherwise of live ones, so a
/// test never reads as traffic.
/// </summary>
/// <param name="TestMode">The counts are of test messages: the connection is in set-up or test.</param>
/// <param name="Days">
/// How far back the counts and the last message look: the days the agency keeps a message's content or, for test messages,
/// the days those are kept at all (D4).
/// </param>
/// <param name="LastMessageUtc">When the newest message in those days came; null when none did.</param>
/// <param name="Today">Messages since midnight on the agency's clock.</param>
/// <param name="Waiting">Stored and not yet processed, or waiting for the next try. They go on by themselves.</param>
/// <param name="Held">Held for a person (D9).</param>
/// <param name="Failed">Failed after every try, or failed for good.</param>
/// <param name="CodesToAnswer">Values of theirs that no one has answered in the connection's crosswalks: a count, whoever reads it.</param>
/// <param name="KeyEndsUtc">
/// When the live key the connection's calls come in with stops, or stopped, by its age or for want of use, once that is within
/// <see cref="GetInterfaceActivityHandler.KeyNoticeDays"/> days: from then on nothing the other system sends is let in. Null
/// while there is longer to go, for a connection that is not live or paused, and where a person revoked the last one that worked.
/// </param>
/// <param name="SecretEndsUtc">The same for the secret the connection signs what it sends with (PR 13): from then on nothing is sent.</param>
/// <param name="RecordCallsLeftOut">What the other system says of records of ours is in none of the counts, nor in the last message; see <see cref="InterfaceMessagePageDto"/>.</param>
public sealed record InterfaceConnectionActivityDto(
    Guid ConnectionId,
    bool TestMode,
    int Days,
    DateTime? LastMessageUtc,
    int Today,
    int Waiting,
    int Held,
    int Failed,
    int CodesToAnswer,
    DateTime? KeyEndsUtc,
    DateTime? SecretEndsUtc,
    bool RecordCallsLeftOut);

/// <summary>
/// The traffic of each of the agency's connections, retired ones included, in counts. Counts only, so <c>interface.read</c>
/// is enough, as for the monitor.
/// </summary>
/// <remarks>
/// It looks back as far as the agency keeps content (<see cref="InterfaceSettings.ContentDays"/>): a message whose content is
/// gone cannot be processed again, so it no longer waits for anyone, and the read stays bounded by the agency's index on the
/// time received however long the store is kept. Test messages are deleted sooner (<see cref="InterfaceMessage.TestMessagesKept"/>),
/// so their counts look back only that far: "none in 90 days" would be untrue of a test made last week.
/// </remarks>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceActivityQuery : IRequest<IReadOnlyList<InterfaceConnectionActivityDto>>;

public sealed class GetInterfaceActivityHandler(IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<GetInterfaceActivityQuery, IReadOnlyList<InterfaceConnectionActivityDto>>
{
    /// <summary>From this many days before a live key ends, people are told: another agency's change takes weeks.</summary>
    public const int KeyNoticeDays = 30;

    public async Task<IReadOnlyList<InterfaceConnectionActivityDto>> Handle(GetInterfaceActivityQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var days = InterfaceSettings.From(settings).ContentDays;
        var testDays = Math.Min(days, InterfaceMessage.TestMessagesKept.Days);
        var now = clock.GetUtcNow().UtcDateTime;
        var from = now.AddDays(-days);
        var testFrom = now.AddDays(-testDays);
        var midnight = StartOf(InterfaceConnectionRules.AgencyToday(settings, clock), AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));

        var connections = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.AgencyId == agencyId)
            .Select(c => new { c.Id, c.Status, c.ConnectorKey })
            .ToListAsync(cancellationToken);
        var traffic = await db.InterfaceMessages.AsNoTracking()
            .Where(m => m.AgencyId == agencyId && m.ReceivedUtc >= from && (!m.TestMode || m.ReceivedUtc >= testFrom))
            .ToldTo(db.Access)
            .GroupBy(m => new { m.ConnectionId, m.TestMode })
            .Select(g => new
            {
                g.Key.ConnectionId,
                g.Key.TestMode,
                Last = g.Max(m => m.ReceivedUtc),
                Today = g.Count(m => m.ReceivedUtc >= midnight),
                Waiting = g.Count(m => m.Outcome == InterfaceMessageOutcome.Waiting),
                Held = g.Count(m => m.Outcome == InterfaceMessageOutcome.Held),
                Failed = g.Count(m => m.Outcome == InterfaceMessageOutcome.Failed),
            })
            .ToListAsync(cancellationToken);
        var codes = await db.InterfaceCrosswalkEntries.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection
                && e.Disposition == InterfaceCrosswalkDisposition.NoneYet)
            .GroupBy(e => e.ConnectionOrProjectId)
            .Select(g => new { ConnectionId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.ConnectionId, g => g.Count, cancellationToken);
        var liveKeys = await db.InterfaceKeys.AsNoTracking()
            .Where(k => k.AgencyId == agencyId && k.Mode == InterfaceKeyMode.Live)
            .ToListAsync(cancellationToken);
        var noticeFrom = now.AddDays(KeyNoticeDays);
        var secrets = await db.InterfaceSigningSecrets.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && s.EndsUtc <= noticeFrom)
            .Select(s => new { s.ConnectionId, s.EndsUtc })
            .ToDictionaryAsync(s => s.ConnectionId, s => s.EndsUtc, cancellationToken);

        return connections
            .OrderBy(c => c.Id)
            .Select(c =>
            {
                var test = c.Status is InterfaceConnectionStatus.Setup or InterfaceConnectionStatus.Test;
                var t = traffic.FirstOrDefault(m => m.ConnectionId == c.Id && m.TestMode == test);
                return new InterfaceConnectionActivityDto(c.Id, test, test ? testDays : days, t?.Last, t?.Today ?? 0, t?.Waiting ?? 0, t?.Held ?? 0,
                    t?.Failed ?? 0, codes.GetValueOrDefault(c.Id), KeyEnds(c.Id, c.Status),
                    c.Status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused && secrets.TryGetValue(c.Id, out var ends) ? ends : null,
                    !test && InterfaceMessageReading.LeavesCallsOut(db.Access, registry, [c.ConnectorKey]));
            })
            .ToList();

        DateTime? KeyEnds(Guid connectionId, InterfaceConnectionStatus status)
        {
            if (status is not (InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused))
                return null;
            // The last to stop, which is not always the newest: a key that was replaced goes on for its grace period, though the one in
            // its place be revoked meanwhile.
            var last = liveKeys.Where(k => k.ConnectionId == connectionId).MaxBy(k => k.EndsUtc);
            return last is not null && last.StopReason != InterfaceKeyStop.Revoked && last.EndsUtc <= now.AddDays(KeyNoticeDays) ? last.EndsUtc : null;
        }
    }

    /// <summary>The day's first instant in the zone; where the clocks skip midnight, the first one they show.</summary>
    private static DateTime StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
