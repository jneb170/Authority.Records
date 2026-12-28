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
    /// save is what the answer's save is checked against, so of a person, dispatch and the engine one wins.
    /// </summary>
    public static async Task<(InterfaceSuggestion? Suggestion, EngineAnswerResult Ended)> BeginAsync(
        IApplicationDbContext db, Guid suggestionId, Guid jurisdictionId, Guid agencyId, DateTime nowUtc, CancellationToken cancellationToken)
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
        var trying = suggestion.BeginDraftTry(nowUtc);
        await db.SaveChangesAsync(cancellationToken);
        return trying ? (suggestion, EngineAnswerResult.NotDue) : (null, EngineAnswerResult.LeftToPerson);
    }

    /// <summary>Leaves it in the review queue, with <paramref name="reason"/> when there is something to say.</summary>
    public static async Task<EngineAnswerResult> LeaveAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, InterfaceNoDraftReason? reason, CancellationToken cancellationToken)
    {
        suggestion.LeaveToPerson(reason);
        await db.SaveChangesAsync(cancellationToken);
        return EngineAnswerResult.LeftToPerson;
    }

    /// <summary>
    /// The rule of <paramref name="kind"/> in force on the suggestion's connection now, or null when the engine accepts nothing of that kind
    /// there (roadmap 1G.0 PR 22, automatic acceptance, A2): see <see cref="RuleAsync(IApplicationDbContext, Guid, Guid, InterfaceAcceptanceKind, CancellationToken)"/>.
    /// </summary>
    public static Task<RuleInForce?> RuleAsync(
        IApplicationDbContext db, InterfaceSuggestion suggestion, InterfaceAcceptanceKind kind, CancellationToken cancellationToken) =>
        RuleAsync(db, suggestion.ConnectionId, suggestion.AgencyId, kind, cancellationToken);

    /// <summary>
    /// The same of the connection <paramref name="connectionId"/> of <paramref name="agencyId"/>. The engine works in no agency, so each read
    /// names it. Null, and nothing is accepted, for a connection whose acceptance is stopped (A16: a later release sets a stop, and this one
    /// honours it), for a kind with no rule, and for a rule in any position but on: a trial, and a position a later release stored, accept
    /// nothing here (A27). Only a kind this release declares is ever asked for, so a rule of another kind is skipped and never an error.
    /// </summary>
    /// <remarks>
    /// Null too while the connection's older column says "off" though both of the checkbox's kinds are on: only the release before PR 22
    /// writes that, when somebody clears its checkbox after a rollback. Their "off" holds from that moment, before the start-up step of the
    /// next upgrade has turned the rules off (<c>AcceptanceCarryOver</c>), and also if that step fails. It goes with that step (PR 25),
    /// before the column stops being written.
    /// </remarks>
    public static async Task<RuleInForce?> RuleAsync(
        IApplicationDbContext db, Guid connectionId, Guid agencyId, InterfaceAcceptanceKind kind, CancellationToken cancellationToken)
    {
        var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(c => c.Id == connectionId && c.AgencyId == agencyId)
            .Select(c => new { c.AcceptanceStoppedUtc, c.AcceptanceStopReason, c.AcceptsAutomatically })
            .SingleOrDefaultAsync(cancellationToken);
        if (connection is null || connection.AcceptanceStoppedUtc is not null || connection.AcceptanceStopReason is not null)
            return null;
        var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(r => r.ConnectionId == connectionId && r.AgencyId == agencyId).ToListAsync(cancellationToken);
        if (!connection.AcceptsAutomatically
            && InterfaceAcceptanceKinds.OfTheCheckbox.All(key => rules.Exists(r => r.Kind == key && r.IsOn)))
            return null;
        return rules.SingleOrDefault(r => r.Kind == kind.Key) is { IsOn: true } rule
            ? new RuleInForce(kind, kind.ReadOptions(rule.OptionsJson), rule.Revision)
            : null;
    }
}

/// <summary>A rule that is on, as the engine acts under it: the kind, its options as this release reads them, and the rule's revision.</summary>
internal sealed record RuleInForce(InterfaceAcceptanceKind Kind, IReadOnlyDictionary<string, int> Options, int Revision);
