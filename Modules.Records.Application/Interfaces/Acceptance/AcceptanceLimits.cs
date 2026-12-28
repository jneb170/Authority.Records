using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

/// <summary>A limit of a connection's acceptance that is reached: why acceptance stops, and what was found, in words that name no record.</summary>
internal sealed record AcceptanceLimitReached(string Reason, string Found);

/// <summary>
/// The limits that stop a connection's acceptance (roadmap 1G.0 PR 23, automatic acceptance, A16;
/// <c>Documents/specs/1G.0-automatic-acceptance.md</c>, "When a connection stops itself"), counted by the engine before each act, and the
/// stop itself.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>What counts</b>: the suggestions the engine itself accepted on the connection since acceptance was last started
/// (<see cref="InterfaceConnection.AcceptanceCountedFromUtc"/>): accepted, or accepted and undone since, with no person as who answered.
/// Those made before decision rows existed are among them, since the suggestion says all of it.</item>
/// <item><b>In an hour</b>: only live traffic, what a connected system sent with its key. A file a person uploaded is not counted, and
/// its own acceptances do not ask this limit (the owner, 28 December 2026).</item>
/// <item><b>Undone or overruled</b>, of the latest <see cref="InterfaceConnection.OverruledOfLatest"/>, within
/// <see cref="InterfaceConnection.OverruledWithin"/> of the acceptance: a person undid it, or the engine later found that a person had decided against dispatch on that report (<see cref="InterfaceNoDraftReason.DecidedBefore"/>). A draft it started that was deleted counts too, whenever that
/// was: a deleted report does not say when.</item>
/// <item><b>Errors of ours in a row</b>: suggestions of the connection whose try failed and is to be made again, or failed for the last
/// time, since the latest acceptance. By the suggestion's own count of tries, never by the word <c>NotMade</c>, which also stands for
/// reasons a reader may not know.</item>
/// <item><b>The agreement</b>: its review date is past on the agency's day (D3).</item>
/// </list>
/// The engine works in system mode and in no agency, so every read names the agency and the connection.
/// </remarks>
internal static class AcceptanceLimits
{
    private static readonly TimeSpan Hour = TimeSpan.FromMinutes(60);

    /// <summary>The limit that is reached on the suggestion's connection now, or null: the engine may act.</summary>
    public static async Task<AcceptanceLimitReached?> ReachedAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, AgencySettings settings, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var (connectionId, agencyId) = (suggestion.ConnectionId, suggestion.AgencyId);
        var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(c => c.Id == connectionId && c.AgencyId == agencyId)
            .Select(c => new { c.AcceptanceCountedFromUtc, c.AcceptanceHourlyLimit, c.AcceptanceOverruledLimit, c.AgreementReviewDue })
            .SingleAsync(cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        if (connection.AgreementReviewDue is { } due && due < DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone)))
            return new(InterfaceAcceptanceStopReasons.AgreementDue, "the review date of the agreement this connection runs under has passed");

        var from = connection.AcceptanceCountedFromUtc ?? DateTime.MinValue;
        // Every filter but the agency's stays on: a suggestion in a status a later release stored is not counted as ours.
        var accepted = db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.ConnectionId == connectionId && s.AgencyId == agencyId && s.AnsweredByUserId == null && s.AnsweredUtc != null
                        && s.AnsweredUtc >= from
                        && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Undone));

        if (await EngineAnswer.IsLiveAsync(db, suggestion, cancellationToken))
        {
            var since = nowUtc - Hour;
            var live = db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(m => m.AgencyId == agencyId && m.ReceivedByUserId == null);
            var inTheHour = await accepted.CountAsync(s => s.AnsweredUtc >= since && live.Any(m => m.Id == s.MessageId), cancellationToken);
            // "More than the limit": the act that would be one more than it is not made.
            if (inTheHour >= connection.AcceptanceHourlyLimit)
                return new(InterfaceAcceptanceStopReasons.TooMany,
                    $"more than {connection.AcceptanceHourlyLimit} changes would have been accepted automatically within an hour");
        }

        var latest = await accepted.OrderByDescending(s => s.AnsweredUtc).ThenBy(s => s.Id).Take(InterfaceConnection.OverruledOfLatest)
            .Select(s => new { s.Id, s.Kind, s.RecordId, s.Status, AnsweredUtc = s.AnsweredUtc!.Value, s.UndoneUtc })
            .ToListAsync(cancellationToken);
        if (latest.Count > 0)
        {
            var records = latest.Where(s => s.RecordId != null).Select(s => s.RecordId!.Value).Distinct().ToList();
            var deleted = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete]).AsNoTracking()
                .Where(i => records.Contains(i.Id) && i.AgencyId == agencyId && i.IsDeleted)
                .Select(i => i.Id).ToListAsync(cancellationToken);
            var decidedAgainst = await (
                    from decision in db.InterfaceAcceptanceDecisions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                    join later in db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.KnownNames]).AsNoTracking()
                        on decision.SuggestionId equals later.Id
                    where decision.ConnectionId == connectionId && decision.AgencyId == agencyId
                          && decision.Reason == nameof(InterfaceNoDraftReason.DecidedBefore)
                          && later.RecordId != null && records.Contains(later.RecordId.Value)
                    select new { RecordId = later.RecordId!.Value, decision.DecidedUtc })
                .ToListAsync(cancellationToken);
            var overruled = latest.Count(s =>
                (s.Status == InterfaceSuggestionStatus.Undone && Within(s.UndoneUtc, s.AnsweredUtc))
                || (s.Kind == InterfaceSuggestionKind.NewReport && s.RecordId is { } draft && deleted.Contains(draft))
                || decidedAgainst.Exists(d => d.RecordId == s.RecordId && Within(d.DecidedUtc, s.AnsweredUtc)));
            if (overruled >= connection.AcceptanceOverruledLimit)
                return new(InterfaceAcceptanceStopReasons.OftenOverruled,
                    $"{overruled} of the latest {latest.Count} automatic changes were undone or overruled by a person");
        }

        var lastAccepted = latest.Count > 0 ? latest[0].AnsweredUtc : from;
        var failedSince = lastAccepted > from ? lastAccepted : from;
        var triedAfter = failedSince + InterfaceSuggestion.DraftTryWait;
        // This suggestion's own try has begun and has not failed: it is not counted. Nor is one that was asked for and not tried yet.
        var failing = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .CountAsync(s => s.ConnectionId == connectionId && s.AgencyId == agencyId && s.Id != suggestion.Id
                             && s.Status == InterfaceSuggestionStatus.Waiting
                             && ((s.DraftDueUtc != null && s.DraftDueUtc > triedAfter && (s.DraftTries >= 2 || (s.DraftTries >= 1 && s.DraftDueUtc <= nowUtc)))
                                 || (s.DraftDueUtc == null && s.DraftTries >= InterfaceSuggestion.MaxDraftTries
                                     && s.NoDraftReason == InterfaceNoDraftReason.NotMade && s.LeftReason == null
                                     && (s.RefreshedUtc ?? s.MadeUtc) >= failedSince)),
                cancellationToken);
        return failing >= InterfaceConnection.ErrorsInARowLimit
            ? new(InterfaceAcceptanceStopReasons.OurErrors, $"{failing} tries to accept a change failed on our side, one after another")
            : null;
    }

    private static bool Within(DateTime? happenedUtc, DateTime acceptedUtc) =>
        happenedUtc is { } at && at >= acceptedUtc && at - acceptedUtc <= InterfaceConnection.OverruledWithin;

    /// <summary>
    /// Stops the acceptance of the suggestion's connection (A16 to A18) and leaves the suggestion, which was clean, to a person, in one
    /// save: the connection's stop with its line of history and its audit row by the system, the decision, and the suggestion's wait.
    /// From the next suggestion on every rule that is on is read as a trial (<see cref="EngineAnswer.RuleAsync(IApplicationDbContext, Guid, Guid, InterfaceAcceptanceKind, CancellationToken)"/>).
    /// </summary>
    /// <remarks>
    /// The stop is a write on the connection and can meet an administrator's save. It then fails whole with the suggestion's try, which is
    /// made again after its wait, finds the limit still reached and stops again: nothing is accepted meanwhile, because every other
    /// suggestion of the connection meets the same limit before its act.
    /// </remarks>
    public static async Task<EngineAnswerResult> StopAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, RuleInForce rule, AcceptanceLimitReached reached, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleAsync(c => c.Id == suggestion.ConnectionId && c.AgencyId == suggestion.AgencyId, cancellationToken);
        var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == connection.AgencyId).ToListAsync(cancellationToken);
        connection.StopAcceptance(rules, reached.Reason, reached.Found, nowUtc);
        return await EngineAnswer.WouldAcceptAsync(db, suggestion, rule, nowUtc, cancellationToken);
    }
}
