using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// One hand-off of an item as its receipt prints it (roadmap 1.11, D7): a checkout or hand-over to another person, or a return for good
/// (D17), read from the item's chain. Who gave it and who it went to are as a later correction left them, as the replay reads them; what was handed over
/// (<see cref="Package"/>, <see cref="Classification"/>) is as the chain had it at that moment, so a recount since does not change what
/// was signed for.
/// </summary>
public sealed record EvidenceHandOff
{
    /// <summary>The checkout or hand-over, as recorded.</summary>
    public required EvidenceCustodyEvent Event { get; init; }

    /// <summary>Who gave it: the holder who handed it over, or the custodian who checked it out of storage.</summary>
    public required EvidencePerson GivenBy { get; init; }

    /// <summary>The agency user or outside party it went to; null for a return, whose <see cref="Event"/> names who it went back to.</summary>
    public EvidenceEndpoint? To { get; init; }

    /// <summary>Why, or null: a holder may hand an item to an outside party without saying.</summary>
    public string? PurposeCode { get; init; }

    public DateOnly? DueOn { get; init; }

    /// <summary>The outside party's own reference (a lab's case number), or null.</summary>
    public string? ExternalReference { get; init; }

    public required EvidencePackage Package { get; init; }
    public required EvidenceClassification Classification { get; init; }

    /// <summary>A later correction changed who it came from or went to, or the terms of the checkout it was handed on with.</summary>
    public bool IsCorrected { get; init; }

    /// <summary>
    /// The hand-off <paramref name="eventId"/> records in <paramref name="chain"/> (the item's whole chain, in any order), or a refusal:
    /// an event that is not in it, that hands the item to nobody else, that was withdrawn or that a correction set aside.
    /// </summary>
    public static EvidenceHandOff Read(IReadOnlyCollection<EvidenceCustodyEvent> chain, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var handOff = chain.FirstOrDefault(e => e.Id == eventId)
            ?? throw new DomainException("evidence.event.unknown", "That event is not in this item's chain.");
        if (handOff.Kind == EvidenceCustodyKind.ReleasedToOwner)
        {
            // Never withdrawn, and never set aside or corrected once it took effect, which is at once.
            var (item, _) = Before(handOff, chain);
            return new EvidenceHandOff
            {
                Event = handOff, GivenBy = handOff.RecordedBy, Package = item.Package, Classification = item.Classification,
            };
        }
        if (handOff.Kind is not (EvidenceCustodyKind.CheckedOut or EvidenceCustodyKind.HandedOver))
            throw NotAHandOff();
        // A withdrawal is never corrected (D7), so one that answers the hand-off stands.
        if (chain.Any(e => e.Kind == EvidenceCustodyKind.Withdrawn && e.RefersToEventId == eventId))
            throw new DomainException("evidence.receipt.withdrawn", "That hand-off was withdrawn, so there is no receipt for it.");

        var (from, to) = (handOff.From, handOff.To);
        var correction = chain.FirstOrDefault(e => e.CorrectsEventId == eventId);
        if (correction is not null)
        {
            if (correction.From is null && correction.To is null)
                throw new DomainException("evidence.receipt.set-aside", "A correction set that hand-off aside, so there is no receipt for it.");
            (from, to) = (correction.From ?? from, correction.To ?? to);
        }
        if (to is null || to.Location is not null || to.User?.UserId == handOff.RecordedByUserId)
            throw NotAHandOff();

        // The chain up to the hand-off: what a later act changed (a recount, an extension) is not what changed hands. What a later
        // correction says of an act before it never was so, as the item's own state reads it.
        var (then, checkoutPurpose) = Before(handOff, chain);

        // The terms are those of whoever it went to, as the replay reads them: an agency user it is handed on to has it for what is
        // left of the checkout it is out on, and only an outside party has terms and a reference of their own.
        var keepsTheCheckouts = handOff.Kind == EvidenceCustodyKind.HandedOver && to.User is not null;
        return new EvidenceHandOff
        {
            Event = handOff,
            GivenBy = from?.User ?? handOff.RecordedBy,
            To = to,
            PurposeCode = keepsTheCheckouts ? checkoutPurpose : handOff.PurposeCode,
            DueOn = keepsTheCheckouts ? then.DueOn : handOff.DueOn,
            // The reference is the party's it was recorded for: a correction to another party does not make it theirs.
            ExternalReference = to.Party is { } party && party.PartyCode == handOff.To?.Party?.PartyCode ? handOff.ExternalReference : null,
            Package = then.Package,
            Classification = then.Classification,
            IsCorrected = correction is not null
                || (keepsTheCheckouts && Before(handOff, chain.Where(e => e.Sequence <= handOff.Sequence).ToList()) is var recorded
                    && (recorded.State.DueOn, recorded.CheckoutPurpose) != (then.DueOn, checkoutPurpose)),
        };
    }

    /// <summary>
    /// The item just before <paramref name="handOff"/>, as <paramref name="chain"/> tells it, and the purpose of the checkout it was
    /// out on: the last one, those a correction set aside left out.
    /// </summary>
    private static (EvidenceCustodyState State, string? CheckoutPurpose) Before(EvidenceCustodyEvent handOff, IReadOnlyCollection<EvidenceCustodyEvent> chain)
    {
        var replay = EvidenceChainReplay.Replay(chain, handOff.Sequence);
        if (replay.State is not { } state)
            throw new DomainException(replay.Code!, $"The item's chain could not be read at event {replay.FailedSequence}: {replay.Message}");
        var setAside = chain.Where(e => e.Kind == EvidenceCustodyKind.Corrected && e.From is null && e.To is null)
            .Select(e => e.CorrectsEventId).ToHashSet();
        return (state, chain.Where(e => e.Kind == EvidenceCustodyKind.CheckedOut && e.Sequence < handOff.Sequence && !setAside.Contains(e.Id))
            .MaxBy(e => e.Sequence)?.PurposeCode);
    }

    private static DomainException NotAHandOff() =>
        new("evidence.receipt.not-a-hand-off", "A receipt is printed for a checkout or hand-over to someone else, or a return to the owner.");

    /// <summary>
    /// True when both were one act on several items (a batch, D9), so one receipt covers them: recorded together by one person, from
    /// the same giver to the same receiver, for the same purpose, due date and reference. Items handed on together can still be out for
    /// different purposes or dates, each its own checkout's, and a receipt says one of each: those take a receipt each.
    /// </summary>
    public bool IsOneActWith(EvidenceHandOff other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Event.Kind == other.Event.Kind
            && Event.RecordedByUserId == other.Event.RecordedByUserId
            && Event.RecordedAtUtc == other.Event.RecordedAtUtc
            && Event.OccurredAtUtc == other.Event.OccurredAtUtc
            && ExternalReference == other.ExternalReference
            && GivenBy.UserId == other.GivenBy.UserId
            && (To is null ? other.To is null : other.To is { } to && To.SamePlaceAs(to))
            // The same request, so the same person or organization on the same terms; and who took it for them, on one identification.
            && Event.DispositionRequestId == other.Event.DispositionRequestId
            && Event.RecipientName == other.Event.RecipientName
            && Event.ReceivedByName == other.Event.ReceivedByName
            && Event.IdentificationSeen == other.Event.IdentificationSeen
            && PurposeCode == other.PurposeCode
            && DueOn == other.DueOn;
    }
}
