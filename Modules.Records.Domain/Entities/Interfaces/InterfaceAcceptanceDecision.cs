using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What the engine decided about a suggestion, by name (roadmap 1G.0 PR 23, automatic acceptance, A9). Stored as text and read without
/// failing: a name a later release stores is counted by nothing here.
/// </summary>
public static class InterfaceAcceptanceOutcomes
{
    /// <summary>The engine made the draft or wrote the change.</summary>
    public const string Accepted = "Accepted";

    /// <summary>It was clean, and nothing was written: the kind is on trial, or the connection's acceptance is stopped.</summary>
    public const string WouldAccept = "WouldAccept";

    /// <summary>It was not clean: the row says why, and the suggestion waits for a person.</summary>
    public const string Left = "Left";

    public const int MaxLength = 16;
}

/// <summary>What the person who answered a suggestion did, set against the engine's decision (A10): the whole of a trial's result.</summary>
public static class InterfaceAcceptancePersonDid
{
    /// <summary>Accepted what was proposed, every value of it.</summary>
    public const string Same = "Same";

    /// <summary>Accepted it and kept or changed a value.</summary>
    public const string Changed = "Changed";

    /// <summary>Rejected it.</summary>
    public const string Rejected = "Rejected";

    public const int MaxLength = 16;
}

/// <summary>
/// One consideration of a suggestion by the engine (roadmap 1G.0 PR 23, A9; <c>Documents/specs/1G.0-automatic-acceptance.md</c>, "How the
/// engine decides"): which rule it read, in which position, and what came of it. The trial's result, the limits that stop a connection's
/// acceptance and the list of what was accepted automatically read these rows.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It holds no value of the message and no match (D32): a kind, a position, an outcome and a reason of the queue's fixed list.</item>
/// <item>Written in the save of the act or of the leaving, by the engine alone. A person's answer to the suggestion writes on the latest
/// row what they did (<see cref="PersonAnswered"/>); nothing else changes one.</item>
/// <item>A suggestion left with nothing said (a report under a court order, a call that has its report) gets no row: nothing here tells of
/// an order.</item>
/// <item>It goes when its suggestion goes: a court order that reaches the suggestion reaches its decisions.</item>
/// </list>
/// </remarks>
public sealed class InterfaceAcceptanceDecision : IMultiTenant, IAgencyOwned
{
    public const int ReasonMaxLength = InterfaceSuggestion.LeftReasonMaxLength;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public Guid SuggestionId { get; private set; }

    /// <summary>The suggestion's revision as the engine read it: a later message of the call makes another.</summary>
    public int SuggestionRevision { get; private set; }

    /// <summary>The kind's key (<see cref="InterfaceAcceptanceKinds"/>).</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The rule's position as stored when it was read: <c>Trial</c> or <c>On</c>.</summary>
    public string Position { get; private set; } = string.Empty;

    /// <summary>The rule's revision: who set it is in the connection's history.</summary>
    public int RuleRevision { get; private set; }

    /// <summary>One of <see cref="InterfaceAcceptanceOutcomes"/>.</summary>
    public string Outcome { get; private set; } = string.Empty;

    /// <summary>Why it was left, by the name of an <see cref="InterfaceNoDraftReason"/>; null otherwise.</summary>
    public string? Reason { get; private set; }

    /// <summary>The batch the suggestion came in (A28, <see cref="InterfaceAcceptanceBatch"/>); null for live traffic.</summary>
    public Guid? BatchId { get; private set; }

    public DateTime DecidedUtc { get; private set; }

    /// <summary>One of <see cref="InterfaceAcceptancePersonDid"/>, once a person answered the suggestion; null until then.</summary>
    public string? PersonDid { get; private set; }
    public DateTime? PersonAnsweredUtc { get; private set; }

    private InterfaceAcceptanceDecision() { } // EF Core materialization.

    /// <summary>The decision the engine took about <paramref name="suggestion"/> under a rule of <paramref name="kind"/>.</summary>
    public static InterfaceAcceptanceDecision Of(
        InterfaceSuggestion suggestion, string kind, InterfaceAcceptancePosition position, int ruleRevision, string outcome,
        InterfaceNoDraftReason? reason, DateTime atUtc)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        if (outcome is not (InterfaceAcceptanceOutcomes.Accepted or InterfaceAcceptanceOutcomes.WouldAccept or InterfaceAcceptanceOutcomes.Left))
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome of a decision.");
        if (position == InterfaceAcceptancePosition.Off)
            throw new ArgumentException("A kind a person decides is not considered by the engine.", nameof(position));
        if ((outcome == InterfaceAcceptanceOutcomes.Left) != (reason is not null))
            throw new ArgumentException("A decision to leave says why, and no other does.", nameof(reason));
        return new()
        {
            Id = Guid.NewGuid(),
            JurisdictionId = suggestion.JurisdictionId,
            AgencyId = suggestion.AgencyId,
            ConnectionId = suggestion.ConnectionId,
            SuggestionId = suggestion.Id,
            SuggestionRevision = suggestion.Revision,
            BatchId = suggestion.AcceptanceBatchId,
            Kind = kind,
            Position = position.ToString(),
            RuleRevision = ruleRevision,
            Outcome = outcome,
            Reason = reason?.ToString(),
            DecidedUtc = atUtc,
        };
    }

    /// <summary>What the person who answered the suggestion did (<see cref="InterfaceAcceptancePersonDid"/>). The first answer stands.</summary>
    public void PersonAnswered(string did, DateTime atUtc)
    {
        if (did is not (InterfaceAcceptancePersonDid.Same or InterfaceAcceptancePersonDid.Changed or InterfaceAcceptancePersonDid.Rejected))
            throw new ArgumentOutOfRangeException(nameof(did), did, "Not what a person does with a suggestion.");
        if (PersonDid is not null)
            return;
        PersonDid = did;
        PersonAnsweredUtc = atUtc;
    }
}
