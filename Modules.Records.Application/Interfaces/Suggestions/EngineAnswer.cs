using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>What became of one try of the engine to answer a suggestion itself (D17).</summary>
public enum EngineAnswerResult
{
    /// <summary>Nothing was due any more: a person answered it, dispatch took it back, or another worker has it.</summary>
    NotDue = 0,

    /// <summary>The draft, or the change to the report, was made.</summary>
    Made,

    /// <summary>It was not: the suggestion waits for a person, or needs nobody.</summary>
    LeftToPerson,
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
        var suggestion = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(s => s.Id == suggestionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken);
        if (suggestion is null || !suggestion.DraftIsDue(nowUtc))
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

    /// <summary>Whether the suggestion's connection accepts what comes in by itself now (<see cref="InterfaceConnection.AcceptsAutomatically"/>).</summary>
    public static Task<bool> IsAutomaticAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, CancellationToken cancellationToken) =>
        IsAutomaticAsync(db, suggestion.ConnectionId, suggestion.AgencyId, cancellationToken);

    /// <summary>The same of the connection <paramref name="connectionId"/> of <paramref name="agencyId"/>. The engine works in no agency, so the read names it.</summary>
    public static Task<bool> IsAutomaticAsync(IApplicationDbContext db, Guid connectionId, Guid agencyId, CancellationToken cancellationToken) =>
        db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(c => c.Id == connectionId && c.AgencyId == agencyId && c.AcceptsAutomatically, cancellationToken);
}
