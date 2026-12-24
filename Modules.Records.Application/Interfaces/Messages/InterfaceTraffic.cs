using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>
/// The messages of one type a connection received in one day, or one hour of a day, of the agency's calendar, by what became of
/// them (roadmap 1G.0 PR 9, "Reconciliation").
/// </summary>
/// <param name="HourStartUtc">When the hour began, for a day asked for by the hour; otherwise null. A day the clocks change has 23 or 25.</param>
/// <param name="Used">A call was added or brought up to date, or a suggestion made; in test, ready to be.</param>
/// <param name="NothingNew">Repeats, messages older than what is held, and those a crosswalk answer said to skip.</param>
public sealed record InterfaceTrafficRowDto(
    DateOnly Day, DateTime? HourStartUtc, string MessageType, int Received, int Used, int NothingNew, int Held, int Failed, int Waiting);

/// <summary>What a connection received over some days. Days and hours with no message are left out.</summary>
/// <param name="TestMode">The counts are of test messages: the connection is in set-up or test.</param>
/// <param name="ListedFrom">The first day whose messages the monitor still lists, all of them; earlier days are counts only, and in test not even that.</param>
/// <param name="RecordCallsLeftOut">See <see cref="InterfaceMessagePageDto"/>.</param>
public sealed record InterfaceTrafficDto(
    bool TestMode, DateOnly From, DateOnly To, DateOnly ListedFrom, IReadOnlyList<InterfaceTrafficRowDto> Rows, bool RecordCallsLeftOut);

/// <summary>
/// One connection's messages by day and type, or by hour for one day, to compare with what the other system says it sent. Counts
/// only. No connector of this release can ask the other system for its own count, so none is beside them.
/// </summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceTrafficQuery(Guid ConnectionId, DateOnly From, DateOnly To, bool ByHour = false) : IRequest<InterfaceTrafficDto>;

public sealed class GetInterfaceTrafficValidator : AbstractValidator<GetInterfaceTrafficQuery>
{
    /// <summary>The most days one answer covers.</summary>
    public const int MaxDays = 31;

    public GetInterfaceTrafficValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.From).Must(d => d.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must((x, to) => to >= x.From && to.DayNumber - x.From.DayNumber < MaxDays && to.Year <= 9000)
            .WithMessage($"Choose from 1 to {MaxDays} days, the last on or after the first.");
        RuleFor(x => x.ByHour).Must((x, byHour) => !byHour || x.From == x.To).WithMessage("Choose one day to see its hours.");
    }
}

public sealed class GetInterfaceTrafficHandler(IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<GetInterfaceTrafficQuery, InterfaceTrafficDto>
{
    public async Task<InterfaceTrafficDto> Handle(GetInterfaceTrafficQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = (await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken)).GetValueOrDefault(request.ConnectionId)
                         ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var (start, end) = (AgencyTimeZone.DayStartUtc(request.From, zone), AgencyTimeZone.DayStartUtc(request.To.AddDays(1), zone));

        // Counted by quarter hour in UTC, so the rows read stay few however many messages came, then put in the agency's days
        // and hours here: every time zone is a whole number of quarters from UTC.
        var counted = await InterfaceMessageReading.Current(db, agencyId, [connection], start).ToldTo(db.Access)
            .Where(m => m.ReceivedUtc < end)
            .GroupBy(m => new { m.ReceivedUtc.Date, m.ReceivedUtc.Hour, Quarter = m.ReceivedUtc.Minute / 15, m.MessageTypeKey, m.MessageTypeVersion, m.Outcome })
            .Select(g => new { g.Key, Messages = g.Count() })
            .ToListAsync(cancellationToken);

        var rows = counted
            .Select(c =>
            {
                var at = DateTime.SpecifyKind(c.Key.Date, DateTimeKind.Utc).AddHours(c.Key.Hour).AddMinutes(c.Key.Quarter * 15);
                var local = TimeZoneInfo.ConvertTimeFromUtc(at, zone);
                return (Day: DateOnly.FromDateTime(local),
                    Hour: request.ByHour ? at.AddMinutes(-local.Minute) : (DateTime?)null,
                    Type: InterfaceMessageTypes.Find(c.Key.MessageTypeKey, c.Key.MessageTypeVersion)?.Name ?? c.Key.MessageTypeKey,
                    c.Key.Outcome, c.Messages);
            })
            .GroupBy(c => (c.Day, c.Hour, c.Type))
            .OrderBy(g => g.Key.Day).ThenBy(g => g.Key.Hour).ThenBy(g => g.Key.Type, StringComparer.Ordinal)
            .Select(g =>
            {
                int Of(params InterfaceMessageOutcome[] outcomes) => g.Where(c => outcomes.Contains(c.Outcome)).Sum(c => c.Messages);
                return new InterfaceTrafficRowDto(
                    g.Key.Day, g.Key.Hour, g.Key.Type, g.Sum(c => c.Messages),
                    Of(InterfaceMessageOutcome.Stored, InterfaceMessageOutcome.Suggested, InterfaceMessageOutcome.Tested),
                    Of(InterfaceMessageOutcome.Duplicate, InterfaceMessageOutcome.Superseded, InterfaceMessageOutcome.Skipped),
                    Of(InterfaceMessageOutcome.Held), Of(InterfaceMessageOutcome.Failed), Of(InterfaceMessageOutcome.Waiting));
            })
            .ToList();
        var listedSince = clock.GetUtcNow().UtcDateTime.AddDays(-InterfaceMessageReading.DaysKept([connection], InterfaceSettings.From(settings).ContentDays));
        return new InterfaceTrafficDto(connection.Testing, request.From, request.To,
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(listedSince, zone)).AddDays(1), rows,
            !connection.Testing && InterfaceMessageReading.LeavesCallsOut(db.Access, registry, [connection.ConnectorKey]));
    }
}
