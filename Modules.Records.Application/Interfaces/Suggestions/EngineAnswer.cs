using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>What became of one try of the engine to answer a suggestion itself (D17).</summary>
public enum EngineAnswerResult
{
    /// <summary>Nothing was due any more: a person answered it, dispatch took it back, another worker has it, or its connection does not run now.</summary>
    NotDue = 0,

    /// <summary>The draft, or the change to the report, was made.</summary>
    Made,

    /// <summary>It was not: the suggestion waits for a person, or needs nobody.</summary>
    LeftToPerson,

    /// <summary>Someone is editing the report: the engine looks again in a minute, for as long as the agency has it wait (PR 22).</summary>
    WaitsForLock,
}

/// <summary>What the engine's two answers share (roadmap 1G.0, D17): the draft (<see cref="CallDraftMaker"/>) and the change (<see cref="CallChangeApplier"/>).</summary>
internal static class EngineAnswer
{
    /// <summary>
    /// The suggestion, tracked, once a try to answer it was counted and saved; or none, with what became of it. The row version of that
    /// save is what the answer's save is checked against, so of a person, dispatch and the engine one wins. Once every try has failed
    /// there is no other: it is left to a person, with that as the decision under the rule of <paramref name="kind"/> (PR 23, A9).
    /// </summary>
    public static async Task<(InterfaceSuggestion? Suggestion, EngineAnswerResult Ended)> BeginAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, InterfaceAcceptanceKind kind, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        // The filter that leaves out a suggestion of a kind or status a later release stored stays on (A26): such a one is not answered.
        var suggestion = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(s => s.Id == suggestionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken);
        if (suggestion is null || !suggestion.DraftIsDue(nowUtc))
            return (null, EngineAnswerResult.NotDue);
        // Paused or retired since the pass listed it: no try is counted, and it is due again when the connection runs again.
        if (!await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(c => c.Id == suggestion.ConnectionId && c.AgencyId == agencyId && c.Status == InterfaceConnectionStatus.Live, cancellationToken))
            return (null, EngineAnswerResult.NotDue);
        if (!suggestion.BeginDraftTry(nowUtc))
        {
            var rule = await RuleAsync(db, suggestion, kind, cancellationToken);
            return (null, await LeaveAsync(db, suggestion, rule, InterfaceNoDraftReason.NotMade, nowUtc, cancellationToken));
        }
        await db.SaveChangesAsync(cancellationToken);
        return (suggestion, EngineAnswerResult.NotDue);
    }

    /// <summary>
    /// Leaves it in the review queue, with <paramref name="reason"/> when there is something to say. Under a <paramref name="rule"/> the
    /// decision is kept as a row in the same save (PR 23, A9), unless nothing is said: a report under a court order and a call that has its
    /// report get no row, so no count tells of either. Where the rule writes nothing (a trial, or acceptance is stopped) the queue is
    /// told nothing either (A10): a reviewer who read the engine's answer would no longer be a check on it. In a batch that waits for its count
    /// the reason is said, since no confirmation will have this one accepted (A28).
    /// </summary>
    public static async Task<EngineAnswerResult> LeaveAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, RuleInForce? rule, InterfaceNoDraftReason? reason, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (rule is not null && reason is not null)
            db.InterfaceAcceptanceDecisions.Add(rule.Decides(suggestion, InterfaceAcceptanceOutcomes.Left, reason, nowUtc));
        suggestion.LeaveToPerson(rule is { WritesNothing: true, WaitsForCount: false } ? null : reason);
        await db.SaveChangesAsync(cancellationToken);
        return EngineAnswerResult.LeftToPerson;
    }

    /// <summary>
    /// It was clean, and the rule writes nothing (a trial, acceptance is stopped, or its batch waits for its count): the decision is kept and the
    /// suggestion waits for a person as it would with the kind off, with nothing said to the queue (A10, A16, A28).
    /// </summary>
    public static async Task<EngineAnswerResult> WouldAcceptAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, RuleInForce rule, DateTime nowUtc, CancellationToken cancellationToken)
    {
        db.InterfaceAcceptanceDecisions.Add(rule.Decides(suggestion, InterfaceAcceptanceOutcomes.WouldAccept, null, nowUtc));
        suggestion.LeaveToPerson(null);
        await db.SaveChangesAsync(cancellationToken);
        return EngineAnswerResult.LeftToPerson;
    }

    /// <summary>
    /// The rule of <paramref name="kind"/> in force on the suggestion's connection now, or null when the engine does not consider that kind
    /// there (roadmap 1G.0 PR 22, automatic acceptance, A2): see <see cref="RuleAsync(IApplicationDbContext, Guid, Guid, InterfaceAcceptanceKind, CancellationToken)"/>.
    /// For a suggestion of a batch that is not let through the rule writes nothing (PR 23, A28): the engine decides, and what is clean waits for
    /// a person to confirm the batch's count (<see cref="RuleInForce.WaitsForCount"/>).
    /// </summary>
    public static async Task<RuleInForce?> RuleAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, InterfaceAcceptanceKind kind, CancellationToken cancellationToken) =>
        await RuleAsync(db, suggestion.ConnectionId, suggestion.AgencyId, kind, cancellationToken) switch
        {
            { WritesNothing: false } rule when !await IsLetThroughAsync(db, suggestion, cancellationToken) => rule with { WritesNothing = true, WaitsForCount = true },
            var rule => rule,
        };

    /// <summary>
    /// Whether the engine may act on the suggestion as far as its batch goes (A28): it is live traffic; or nobody had to be asked about its batch; or a
    /// person confirmed it with the batch's count. What a file brought with no batch, or one this release cannot read, waits: the release before this one
    /// stored such files, and asks nobody about them.
    /// </summary>
    private static async Task<bool> IsLetThroughAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, CancellationToken cancellationToken)
    {
        if (suggestion.AcceptanceBatchId is not { } batchId)
            return await IsLiveAsync(db, suggestion, cancellationToken);
        var batch = await db.InterfaceAcceptanceBatches.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == batchId && b.ConnectionId == suggestion.ConnectionId && b.AgencyId == suggestion.AgencyId, cancellationToken);
        return batch?.LetsThrough(suggestion) == true;
    }

    /// <summary>
    /// The same of the connection <paramref name="connectionId"/> of <paramref name="agencyId"/>. The engine works in no agency, so each read
    /// names it. Null for a kind with no rule and for a rule that is off, or in a position a later release stored (A27). A rule on trial is
    /// in force and writes nothing (<see cref="RuleInForce.WritesNothing"/>, PR 23, A10), and so is every rule that is on while the
    /// connection's acceptance is stopped (A16): the engine decides as always, keeps its decision, and the suggestion waits for a person.
    /// Only a kind this release declares is ever asked for, so a rule of another kind is skipped and never an error.
    /// </summary>
    /// <remarks>
    /// Null too while the connection's older column says "off" though both of the checkbox's kinds are on and nothing is stopped: only the
    /// release before PR 22 writes that, when somebody clears its checkbox after a rollback. Their "off" holds from that moment, before the
    /// start-up step of the next upgrade has turned the rules off (<c>AcceptanceCarryOver</c>), and also if that step fails. It goes with
    /// that step (PR 25), before the column stops being written.
    /// </remarks>
    public static async Task<RuleInForce?> RuleAsync(
        IApplicationDbContext db, Guid connectionId, Guid agencyId, InterfaceAcceptanceKind kind, CancellationToken cancellationToken)
    {
        var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(c => c.Id == connectionId && c.AgencyId == agencyId)
            .Select(c => new { c.AcceptanceStoppedUtc, c.AcceptanceStopReason, c.AcceptsAutomatically })
            .SingleOrDefaultAsync(cancellationToken);
        if (connection is null)
            return null;
        var stopped = connection.AcceptanceStoppedUtc is not null || connection.AcceptanceStopReason is not null;
        var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(r => r.ConnectionId == connectionId && r.AgencyId == agencyId).ToListAsync(cancellationToken);
        if (!stopped && !connection.AcceptsAutomatically
            && InterfaceAcceptanceKinds.OfTheCheckbox.All(key => rules.Exists(r => r.Kind == key && r.IsOn)))
            return null;
        return rules.SingleOrDefault(r => r.Kind == kind.Key) is { IsAsked: true } rule
            ? new RuleInForce(kind, kind.ReadOptions(rule.OptionsJson), rule.Revision, rule.PositionNow, rule.ChangedAtUtc, stopped || !rule.IsOn)
            : null;
    }

    /// <summary>
    /// A person answered <paramref name="suggestion"/>: where the engine decided about it as it stands and wrote nothing (a trial, or
    /// acceptance was stopped), the decision takes what the person did (<see cref="InterfaceAcceptancePersonDid"/>), for the caller to
    /// save with the answer. That is the whole of a trial's result (A10). It names no person: who answered is in the audit log.
    /// </summary>
    public static async Task PersonAnsweredAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, string did, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var decision = await db.InterfaceAcceptanceDecisions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(d => d.SuggestionId == suggestion.Id && d.AgencyId == suggestion.AgencyId && d.SuggestionRevision == suggestion.Revision
                        && d.Outcome != InterfaceAcceptanceOutcomes.Accepted && d.PersonDid == null)
            .OrderByDescending(d => d.DecidedUtc).FirstOrDefaultAsync(cancellationToken);
        decision?.PersonAnswered(did, nowUtc);
    }

    /// <summary>
    /// The considerations of the agency's suggestions that were clean under a rule of <paramref name="kind"/> that wrote nothing (a trial, or
    /// acceptance was stopped), one for each revision of a suggestion, however often the engine looked at it. A check that asks what the
    /// engine did before (a call that may repeat another, a report corrected often) counts these too where the rule writes nothing: with
    /// the kind on they would have been made (A10). Left out is one that was made after all, and one a person rejected or undid.
    /// </summary>
    public static IQueryable<WouldHaveAccepted> WouldHaveAccepted(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, InterfaceAcceptanceKind kind, DateTime? sinceUtc = null)
    {
        var key = kind.Key;
        var earliest = sinceUtc ?? DateTime.MinValue;
        var decisions = db.InterfaceAcceptanceDecisions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(d => d.JurisdictionId == jurisdictionId && d.AgencyId == agencyId && d.Kind == key);
        return (
            from decision in decisions
            join asked in db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking() on decision.SuggestionId equals asked.Id
            where decision.Outcome == InterfaceAcceptanceOutcomes.WouldAccept && decision.DecidedUtc >= earliest
                  && asked.JurisdictionId == jurisdictionId && asked.AgencyId == agencyId
                  && asked.Status != InterfaceSuggestionStatus.Rejected && asked.Status != InterfaceSuggestionStatus.Undone
                  && !decisions.Any(made => made.SuggestionId == decision.SuggestionId && made.SuggestionRevision == decision.SuggestionRevision
                                            && made.Outcome == InterfaceAcceptanceOutcomes.Accepted)
            select new WouldHaveAccepted
            {
                SuggestionId = asked.Id, Revision = decision.SuggestionRevision, ConnectionId = asked.ConnectionId,
                CallId = asked.CallId, RecordId = asked.RecordId,
            }).Distinct();
    }

    /// <summary>
    /// Whether what asked for the suggestion's answer is live traffic: a connected system sent it with its key. What a person uploaded in a
    /// file is not, nor is any other batch (A28), and neither counts toward the limit on acceptances in an hour (A16; the owner, 28 December 2026). By the message that
    /// asked last (<see cref="InterfaceSuggestion.AskedLive"/>), whichever proposed it first.
    /// </summary>
    public static async Task<bool> IsLiveAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, CancellationToken cancellationToken) =>
        suggestion.AskedLive ?? await db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(m => m.Id == suggestion.MessageId && m.AgencyId == suggestion.AgencyId && m.ReceivedByUserId == null, cancellationToken);
}

/// <summary>One revision of a suggestion the engine found clean and wrote nothing of (<see cref="EngineAnswer.WouldHaveAccepted"/>).</summary>
internal sealed record WouldHaveAccepted
{
    public required Guid SuggestionId { get; init; }
    public required int Revision { get; init; }
    public required Guid ConnectionId { get; init; }
    public required Guid CallId { get; init; }
    public required Guid? RecordId { get; init; }
}

/// <summary>
/// A rule the engine considers a suggestion under: the kind, its options as this release reads them, the rule's revision and position.
/// </summary>
/// <param name="SetUtc">When it came to be as it is: what was received before that waits for a person (A14; <see cref="InterfaceSuggestion.AskEngine"/>).</param>
/// <param name="WritesNothing">
/// True on trial, while the connection's acceptance is stopped, and for one of a batch that waits for its count: the decision is kept and nothing else is written.
/// </param>
/// <param name="WaitsForCount">True when only that is why: the kind is on, acceptance is not stopped, and the batch is not let through (A28).</param>
internal sealed record RuleInForce(
    InterfaceAcceptanceKind Kind, IReadOnlyDictionary<string, int> Options, int Revision, InterfaceAcceptancePosition Position, DateTime SetUtc, bool WritesNothing,
    bool WaitsForCount = false)
{
    /// <summary>The row that keeps what was decided about <paramref name="suggestion"/> under this rule (A9).</summary>
    public InterfaceAcceptanceDecision Decides(InterfaceSuggestion suggestion, string outcome, InterfaceNoDraftReason? reason, DateTime atUtc) =>
        InterfaceAcceptanceDecision.Of(suggestion, Kind.Key, Position, Revision, outcome, reason, atUtc);
}
