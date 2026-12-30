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
/// <item><b>In an hour</b>: only live traffic, what a connected system sent with its key, by the message that asked last. A batch (a file, messages
/// processed again, what a stop left: A28) is not counted, and its own acceptances do not ask this limit (the owner, 28 December 2026). Every other limit
/// stops a batch as it stops live traffic, whatever let it through.</item>
/// <item><b>Undone or overruled</b>, of the latest <see cref="InterfaceConnection.OverruledOfLatest"/>: a person undid it within
/// <see cref="InterfaceConnection.OverruledWithin"/> of the acceptance, typed another value over the one it wrote, and not
/// dispatch's own later one (<see cref="TypedOverAsync"/>), or deleted the draft it started. The last two count whenever that was: a
/// report does not say when. Only the acceptance a person went against counts, once: not the others of the same report, and not a change
/// the engine never made and a person rejected.</item>
/// <item><b>Errors of ours in a row</b>: suggestions of the connection whose try failed and is to be made again, or failed for the last
/// time, since the latest acceptance. Each from the moment it failed (<see cref="InterfaceSuggestion.TryFailedUtc"/>), so a large file stops at the fifth
/// and not a minute later; one that never ended, by the suggestion's own count of tries once its wait is over. Never by the word <c>NotMade</c> alone, which also stands
/// for reasons a reader may not know.</item>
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
            var inTheHour = await accepted.CountAsync(s => s.AnsweredUtc >= since && (s.AskedLive == true || (s.AskedLive == null && live.Any(m => m.Id == s.MessageId))), cancellationToken);
            // "More than the limit": the act that would be one more than it is not made.
            if (inTheHour >= connection.AcceptanceHourlyLimit)
                return new(InterfaceAcceptanceStopReasons.TooMany,
                    $"more than {connection.AcceptanceHourlyLimit} changes would have been accepted automatically within an hour");
        }

        var latest = await accepted.OrderByDescending(s => s.AnsweredUtc).ThenBy(s => s.Id).Take(InterfaceConnection.OverruledOfLatest)
            .ToListAsync(cancellationToken);
        if (latest.Count > 0)
        {
            // A draft that went with the undoing of its acceptance is judged by when that was, not as one deleted.
            var drafts = latest.Where(s => s is { Kind: InterfaceSuggestionKind.NewReport, Status: InterfaceSuggestionStatus.Accepted, RecordId: not null })
                .Select(s => s.RecordId!.Value).ToList();
            var deleted = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete]).AsNoTracking()
                .Where(i => drafts.Contains(i.Id) && i.AgencyId == agencyId && i.IsDeleted)
                .Select(i => i.Id).ToListAsync(cancellationToken);
            var typedOver = await TypedOverAsync(db, latest, agencyId, cancellationToken);
            var overruled = latest.Count(s =>
                (s.Status == InterfaceSuggestionStatus.Undone && Within(s.UndoneUtc, s.AnsweredUtc!.Value))
                || (s is { Kind: InterfaceSuggestionKind.NewReport, Status: InterfaceSuggestionStatus.Accepted, RecordId: { } draft } && deleted.Contains(draft))
                || typedOver.Contains(s.Id));
            if (overruled >= connection.AcceptanceOverruledLimit)
                return new(InterfaceAcceptanceStopReasons.OftenOverruled,
                    $"{overruled} of the latest {latest.Count} automatic changes were undone or overruled by a person");
        }

        var lastAccepted = latest.Count > 0 ? latest[0].AnsweredUtc!.Value : from;
        var failedSince = lastAccepted > from ? lastAccepted : from;
        var triedAfter = failedSince + InterfaceSuggestion.DraftTryWait;
        // One whose tries are used up says when in its decision, the last of them a wait before that. Used up on a kind that was switched
        // off meanwhile, or by the release before this one, it has none and is not counted.
        var usedUp = db.InterfaceAcceptanceDecisions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(d => d.ConnectionId == connectionId && d.AgencyId == agencyId && d.DecidedUtc > triedAfter
                        && d.Outcome == InterfaceAcceptanceOutcomes.Left && d.Reason == nameof(InterfaceNoDraftReason.NotMade));
        // This suggestion's own try has begun and has not failed: it is not counted. Nor is one that was asked for and not tried yet.
        var failing = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .CountAsync(s => s.ConnectionId == connectionId && s.AgencyId == agencyId && s.Id != suggestion.Id
                             && s.Status == InterfaceSuggestionStatus.Waiting
                             && ((s.DraftDueUtc != null && s.TryFailedUtc != null && s.TryFailedUtc > failedSince)
                                 || (s.DraftDueUtc != null && s.DraftDueUtc > triedAfter && (s.DraftTries >= 2 || (s.DraftTries >= 1 && s.DraftDueUtc <= nowUtc)))
                                 || (s.DraftDueUtc == null && s.DraftTries >= InterfaceSuggestion.MaxDraftTries
                                     && usedUp.Any(d => d.SuggestionId == s.Id && d.SuggestionRevision == s.Revision))),
                cancellationToken);
        return failing >= InterfaceConnection.ErrorsInARowLimit
            ? new(InterfaceAcceptanceStopReasons.OurErrors, $"{failing} tries to accept a change failed on our side, one after another")
            : null;
    }

    /// <summary>
    /// Which of the <paramref name="latest"/> acceptances are corrections a person typed another value over (A16): the report no longer says
    /// what the correction wrote, nobody accepted another value of the field since, and what it says is not dispatch's own later word that
    /// waited for a person, who typed it in and did not answer the suggestion. The report itself is asked, because dispatch's next
    /// message of the call mostly shows nothing: where a report holds a person's own value nothing is suggested for it any more.
    /// </summary>
    private static async Task<HashSet<Guid>> TypedOverAsync(
        IApplicationDbContext db, IReadOnlyCollection<InterfaceSuggestion> latest, Guid agencyId, CancellationToken cancellationToken)
    {
        var corrections = latest.Where(s => s is { Kind: InterfaceSuggestionKind.ReportChange, Status: InterfaceSuggestionStatus.Accepted, RecordId: not null }).ToList();
        if (corrections.Count == 0)
            return [];
        var records = corrections.Select(s => s.RecordId!.Value).Distinct().ToList();
        var reports = (await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                .Where(i => records.Contains(i.Id) && i.AgencyId == agencyId)
                .Select(i => new { i.Id, i.CFSNum, i.ReportedOnUtc, i.LocationId }).ToListAsync(cancellationToken))
            .ToDictionary(i => i.Id, i => new SuggestedFieldsOfReport(i.CFSNum, i.ReportedOnUtc, i.LocationId));
        var otherwise = corrections
            .Select(s => (Correction: s, Fields: reports.TryGetValue(s.RecordId!.Value, out var report)
                ? s.Proposed.Where(v => InterfaceAcceptanceRegistry.ReportCorrection.Fields.Contains(v.Field) && !report.Says(v.Field, v.Value))
                    .Select(v => v.Field).ToList()
                : []))
            .Where(x => x.Fields.Count > 0).ToList();
        if (otherwise.Count == 0)
            return [];

        // Whoever accepted it: a value accepted since, dispatch's or the reviewer's own, is a newer word and no overruling of this one. So is
        // one dispatch proposed for the call since, when the report says it.
        records = otherwise.Select(x => x.Correction.RecordId!.Value).Distinct().ToList();
        var since = otherwise.Min(x => x.Correction.AnsweredUtc!.Value);
        var later = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.AgencyId == agencyId && s.RecordId != null && records.Contains(s.RecordId.Value)
                        && s.Kind == InterfaceSuggestionKind.ReportChange
                        && ((s.Status == InterfaceSuggestionStatus.Accepted && s.AnsweredUtc >= since) || s.MadeUtc >= since || s.RefreshedUtc >= since))
            .ToListAsync(cancellationToken);
        return otherwise
            .Where(x => x.Fields.Exists(field => !later.Exists(s => s.RecordId == x.Correction.RecordId && s.Id != x.Correction.Id
                                                                    && s.Proposed.Any(p => p.Field == field && IsNewerWord(x.Correction, s, p)))))
            .Select(x => x.Correction.Id).ToHashSet();

        bool IsNewerWord(InterfaceSuggestion correction, InterfaceSuggestion other, InterfaceProposedValue value) =>
            (other.Status == InterfaceSuggestionStatus.Accepted && other.AnsweredUtc >= correction.AnsweredUtc)
            || (other.CallId == correction.CallId && (other.RefreshedUtc ?? other.MadeUtc) >= correction.AnsweredUtc
                && reports[correction.RecordId!.Value].Says(value.Field, value.Value));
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
