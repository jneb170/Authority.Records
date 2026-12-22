using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>Why someone may not decide an item's disposition (roadmap 1.11, D15).</summary>
public enum EvidenceSeparationRule
{
    /// <summary>They asked for it: opened the request, set its terms at any time, or put the item on it.</summary>
    AskedForIt = 0,

    /// <summary>They recorded or are named in a custody event on the item, one corrected since included.</summary>
    HandledIt = 1,

    /// <summary>They gave or recorded a sign-off on it, on this request or another.</summary>
    SignedItOff = 2,

    /// <summary>They lifted a hold on it, or released one a report, a prosecution or a link gave it.</summary>
    ReleasedAHold = 3,
}

/// <summary>Everyone who had a part in an item's way to its disposition, by what they did, besides asking for it, which the request knows.</summary>
/// <param name="HandledBy"><see cref="EvidenceSeparation.HandledBy"/> over the item's whole chain.</param>
/// <param name="SignedOffBy">Who gave or recorded any sign-off on the item, one set aside included.</param>
/// <param name="ReleasedBy">Who ended a hold over the item.</param>
public sealed record EvidenceItemPeople(
    IReadOnlySet<Guid> HandledBy, IReadOnlySet<Guid> SignedOffBy, IReadOnlySet<Guid> ReleasedBy);

/// <summary>
/// The separation of duties over a disposition (roadmap 1.11, D15): fixed, comparing user ids, with no exception for an administrator or a
/// Super user and no setting. Nobody who asked, handled, signed off or freed an item decides it, so one person never collects both halves.
/// </summary>
public static class EvidenceSeparation
{
    /// <summary>
    /// Who touched the item: everyone its events name, a corrected event too. An approver who confirmed a reclassification or an item
    /// missing, or refused one, did an approver's part and not a custodian's, so it does not bar them (the owner, 9 December 2026).
    /// </summary>
    public static IReadOnlySet<Guid> HandledBy(IEnumerable<EvidenceCustodyEvent> chain) => chain
        .SelectMany(e => e.Kind is EvidenceCustodyKind.ReclassifyConfirmed or EvidenceCustodyKind.ReclassifyRefused or EvidenceCustodyKind.MissingConfirmed
            ? new[] { e.FromUserId, e.ToUserId, e.WitnessUserId }.Where(id => id is not null).Select(id => id!.Value)
            : e.NamedUserIds())
        .ToHashSet();

    /// <summary>Why <paramref name="userId"/> may not decide the item, or null when they may.</summary>
    /// <param name="askedBy">Who opened the request, set any version of its terms, or put the item on it.</param>
    public static EvidenceSeparationRule? WhyNotDecider(Guid userId, IReadOnlySet<Guid> askedBy, EvidenceItemPeople people) =>
        askedBy.Contains(userId) ? EvidenceSeparationRule.AskedForIt
        : people.HandledBy.Contains(userId) ? EvidenceSeparationRule.HandledIt
        : people.SignedOffBy.Contains(userId) ? EvidenceSeparationRule.SignedItOff
        : people.ReleasedBy.Contains(userId) ? EvidenceSeparationRule.ReleasedAHold
        : null;

    /// <summary>The refusal, told to the person it is about: the rule, and never who else had a part.</summary>
    public static EvidenceDispositionProblem Refusal(EvidenceSeparationRule rule) => new(EvidenceDispositionCodes.SeparationOfDuties, rule switch
    {
        EvidenceSeparationRule.AskedForIt => "You asked for this disposition, so someone else decides it.",
        EvidenceSeparationRule.HandledIt => "You are in this item's chain of custody, so someone else decides its disposition.",
        EvidenceSeparationRule.SignedItOff => "You gave or recorded a sign-off on this item, so someone else decides its disposition.",
        EvidenceSeparationRule.ReleasedAHold => "You released a hold over this item, so someone else decides its disposition.",
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, null),
    });
}
