using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// An evidence item's current state (D25): what the item's columns hold, and what replaying its chain gives. The two are compared
/// by the domain tests after every event and, once it is built, by D25's maintenance check; they cannot differ, because the aggregate moves
/// its columns only through <see cref="EvidenceChainReplay.Apply"/>.
/// </summary>
public sealed record EvidenceCustodyState
{
    public EvidenceStatus Status { get; init; }

    /// <summary>
    /// The storage or temporary location it is in, with its path as the event that put it there recorded it; null while a person
    /// or an outside party has it, or it is missing.
    /// </summary>
    public EvidenceLocationRef? Location { get; init; }

    /// <summary>
    /// The agency user who has it, as the event that gave it to them named them, and who stays responsible while a hand-off from
    /// them waits to be received (D7).
    /// </summary>
    public EvidencePerson? Holder { get; init; }

    public Guid? LocationId => Location?.Id;
    public Guid? HolderUserId => Holder?.UserId;

    /// <summary>The outside party who has it (D7).</summary>
    public EvidenceOutsideParty? HolderParty { get; init; }

    /// <summary>The agency user a hand-off waits for, or the custodian a submission was handed to.</summary>
    public Guid? PendingReceiverUserId { get; init; }

    /// <summary>The event that hand-off or submission is.</summary>
    public Guid? PendingHandOffEventId { get; init; }

    /// <summary>When a checkout is due back.</summary>
    public DateOnly? DueOn { get; init; }

    /// <summary>
    /// How its custody ended: the name of the disposal's kind. Set too while a destruction waits for its witness
    /// (<see cref="AwaitsDestructionWitness"/>), when it says how it will end.
    /// </summary>
    public string? DisposedKind { get; init; }

    /// <summary>When a kept item is looked at again (<see cref="EvidenceCustodyKind.Retained"/>).</summary>
    public DateOnly? ReviewOn { get; init; }

    public required EvidencePackage Package { get; init; }
    public required EvidenceClassification Classification { get; init; }

    /// <summary>The officer who submitted it, as the submission named them.</summary>
    public required EvidencePerson SubmittedBy { get; init; }
    public DateTime SubmittedAtUtc { get; init; }
    public Guid SubmittedByUserId => SubmittedBy.UserId;

    /// <summary>The second person present at the submission now in force (D5), and when they confirmed.</summary>
    public Guid? IntakeWitnessUserId { get; init; }
    public DateTime? IntakeWitnessConfirmedAtUtc { get; init; }

    /// <summary>The witness a submission, recount, reseal or destruction waits for, and that event.</summary>
    public Guid? PendingWitnessUserId { get; init; }
    public Guid? PendingWitnessEventId { get; init; }

    /// <summary>
    /// Its destruction is recorded and waits for its witness (D15). Until they confirm it the item is in the agency's custody, and takes no
    /// other act: the destruction is confirmed, or set aside by a correction.
    /// </summary>
    public bool AwaitsDestructionWitness => PendingWitnessEventId is not null && DisposedKind is not null;

    /// <summary>A missing report waiting for its confirmation.</summary>
    public Guid? PendingMissingEventId { get; init; }

    /// <summary>A reclassification request waiting for its answer.</summary>
    public Guid? PendingReclassificationEventId { get; init; }

    /// <summary>The sequence of the item's last event, corrections and set-aside events included.</summary>
    public int LastSequence { get; init; }

    /// <summary>The latest occurred time in the chain: no event may have happened before it (D8).</summary>
    public DateTime LastOccurredAtUtc { get; init; }

    /// <summary>Where the item is now: its location, the user who has it, or the outside party; null when it is missing.</summary>
    public EvidenceEndpoint? Whereabouts =>
        HolderParty is { } party ? EvidenceEndpoint.With(party)
        : Holder is { } user ? EvidenceEndpoint.With(user)
        : Location is { } location ? EvidenceEndpoint.At(location)
        : null;

    /// <summary>Submitted, and waiting in a temporary location or for the custodian it was handed to (not back with the submitter).</summary>
    public bool AwaitsAcceptance => Status == EvidenceStatus.Submitted && (LocationId is not null || PendingReceiverUserId is not null);
}

/// <summary>The outcome of replaying a chain: the state, or the first event that could not be applied and why.</summary>
public sealed record EvidenceReplayResult(EvidenceCustodyState? State, int? FailedSequence, string? Code, string? Message)
{
    public bool Succeeded => State is not null;
}

/// <summary>
/// The rules of the chain of custody (roadmap 1.11, the table under "The evidence item and its chain" and the rules beside it),
/// as one function from a state and an event to the next state, and the replay of a whole chain through it, corrections set aside
/// (D6, D25). The aggregate applies each new event through <see cref="Apply"/> and a correction through <see cref="Replay"/>, so
/// what the aggregate allows and what the maintenance check accepts cannot disagree (attack of 9 December 2026).
/// </summary>
/// <remarks>
/// The rules here read only the chain: statuses, who holds the item, who is waited for, who recorded what. Facts outside it (a
/// location being active or temporary, the recorder's permissions, the state's seizure bases) are checked by the aggregate's
/// methods and the handlers when the event is recorded, and are not checked again on replay.
/// </remarks>
public static class EvidenceChainReplay
{
    /// <summary>
    /// The chain replayed from its first event, each corrected event replaced by what its correction says (its from and to) or set
    /// aside, and each correction checked against the rules of corrections. The first event that cannot be applied ends the replay.
    /// </summary>
    public static EvidenceReplayResult Replay(IEnumerable<EvidenceCustodyEvent> chain) => Replay(chain, int.MaxValue);

    /// <summary>
    /// The state the item was in just before the event numbered <paramref name="before"/>, as the whole <paramref name="chain"/> now
    /// tells it: the acts before that one, with what every correction in the chain, a later one too, says of them.
    /// </summary>
    public static EvidenceReplayResult Replay(IEnumerable<EvidenceCustodyEvent> chain, int before)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var events = chain.OrderBy(e => e.Sequence).ToList();
        if (events.GroupBy(e => e.Id).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return new EvidenceReplayResult(null, twice.Max(e => e.Sequence), "evidence.chain.duplicate", "An event is in the chain twice.");
        var byId = events.ToDictionary(e => e.Id);

        EvidenceCustodyState? state = null;
        var corrections = new Dictionary<Guid, EvidenceCustodyEvent>();
        foreach (var e in events)
        {
            try
            {
                if (events[0].EvidenceItemId != e.EvidenceItemId)
                    throw new DomainException("evidence.chain.item", "An event of another item is in the chain.");
                if (e.Kind == EvidenceCustodyKind.Corrected)
                    CheckCorrection(e, events, corrections);
                if (e.Kind == EvidenceCustodyKind.Corrected)
                    corrections[e.CorrectsEventId!.Value] = e;
            }
            catch (DomainException refusal)
            {
                return new EvidenceReplayResult(null, e.Sequence, refusal.Code, refusal.Message);
            }
        }

        foreach (var e in events.TakeWhile(e => e.Sequence < before))
        {
            try
            {
                if (e.Kind == EvidenceCustodyKind.Corrected)
                {
                    state = Advance(state ?? throw NotFirst(), e);
                    continue;
                }

                if (corrections.TryGetValue(e.Id, out var correction))
                {
                    var from = correction.From;
                    var to = correction.To;
                    if (from is null && to is null)
                    {
                        // Set aside: it happened in the log, so it keeps its place in the sequence and the time order.
                        state = Advance(state ?? throw NotFirst(), e);
                        continue;
                    }
                    state = Apply(state, e.WithEndpoints(from, to), id => byId.GetValueOrDefault(id));
                    continue;
                }

                state = Apply(state, e, id => byId.GetValueOrDefault(id));
            }
            catch (DomainException refusal)
            {
                return new EvidenceReplayResult(null, e.Sequence, refusal.Code, refusal.Message);
            }
        }

        return state is null
            ? new EvidenceReplayResult(null, null, "evidence.chain.empty", "The chain has no events.")
            : new EvidenceReplayResult(state, null, null, null);
    }

    /// <summary>
    /// The state after <paramref name="e"/>, or a refusal naming the rule it breaks. <paramref name="state"/> is null only for the
    /// <see cref="EvidenceCustodyKind.Submitted"/> that makes the item. <paramref name="find"/> gives the earlier event of the same
    /// item that <paramref name="e"/> answers (a hand-off, a request, a report, a recount). A correction is not applied here: its
    /// effect is the replay's (<see cref="Replay"/>).
    /// </summary>
    public static EvidenceCustodyState Apply(EvidenceCustodyState? state, EvidenceCustodyEvent e, Func<Guid, EvidenceCustodyEvent?> find)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(find);

        if (e.Kind == EvidenceCustodyKind.Submitted)
            return state is null ? Submit(e) : throw new DomainException("evidence.chain.submitted", "The item was already taken in.");
        if (state is null)
            throw NotFirst();
        if (e.Kind == EvidenceCustodyKind.Corrected)
            throw new DomainException("evidence.chain.correction", "A correction is applied by replaying the chain.");
        RequireInCustody(state, e);

        var next = Advance(state, e);
        return e.Kind switch
        {
            EvidenceCustodyKind.WitnessConfirmed => ConfirmWitness(next, e, find),
            EvidenceCustodyKind.Accepted => Accept(next, e),
            EvidenceCustodyKind.Rejected => Reject(next, e),
            EvidenceCustodyKind.Resubmitted => Resubmit(next, e),
            EvidenceCustodyKind.Moved => Move(next, e),
            EvidenceCustodyKind.CheckedOut => CheckOut(next, e),
            EvidenceCustodyKind.HandedOver => HandOver(next, e),
            EvidenceCustodyKind.Received => Receive(next, e),
            EvidenceCustodyKind.Withdrawn => Withdraw(next, e, find),
            EvidenceCustodyKind.ReturnedFromParty => ReturnFromParty(next, e),
            EvidenceCustodyKind.CheckedIn => CheckIn(next, e),
            EvidenceCustodyKind.CheckoutExtended => Extend(next, e),
            EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed => Recount(next, e),
            EvidenceCustodyKind.ReclassifyRequested => RequestReclassification(next, e),
            EvidenceCustodyKind.ReclassifyConfirmed or EvidenceCustodyKind.ReclassifyRefused => AnswerReclassification(next, e, find),
            EvidenceCustodyKind.ReportedMissing => ReportMissing(next, e),
            EvidenceCustodyKind.MissingConfirmed => ConfirmMissing(next, e, find),
            EvidenceCustodyKind.Found => Find(next, e),
            _ when EvidenceDisposals.CarriesOut(e.Kind) => CarryOut(next, e),
            _ => throw new DomainException("evidence.chain.kind", $"{e.Kind} is not a custody act this version records."),
        };
    }

    // ------------------------------------------------------------------
    // Sequence and time
    // ------------------------------------------------------------------

    /// <summary>The next sequence number, never an earlier occurred time (D8).</summary>
    private static EvidenceCustodyState Advance(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (e.Sequence != state.LastSequence + 1)
            throw new DomainException("evidence.chain.sequence", $"Event {e.Sequence} does not follow event {state.LastSequence}.");
        if (e.OccurredAtUtc < state.LastOccurredAtUtc)
            throw new DomainException("evidence.occurred-order",
                "It cannot have happened before the item's previous event. Record a correction of that event instead.");
        return state with { LastSequence = e.Sequence, LastOccurredAtUtc = e.OccurredAtUtc };
    }

    private static DomainException NotFirst() =>
        new("evidence.chain.first", "An item's chain starts with the submission that took it in.");

    // ------------------------------------------------------------------
    // Intake (D5)
    // ------------------------------------------------------------------

    private static EvidenceCustodyState Submit(EvidenceCustodyEvent e)
    {
        if (e.Sequence != 1)
            throw new DomainException("evidence.chain.sequence", "The submission is the item's first event.");
        var package = e.NewPackage ?? throw new DomainException("evidence.values", "The submission records the item's values.");
        var classification = e.NewClassification
            ?? throw new DomainException("evidence.reason", "The submission records why the item is held.");
        RequireValuesFit(package, classification.RetentionClass);
        var submitter = e.RecordedBy;
        if (e.From?.User?.UserId != submitter.UserId)
            throw new DomainException("evidence.chain.from", "A submission is from the officer who submits it.");

        var initial = new EvidenceCustodyState
        {
            Status = EvidenceStatus.Submitted,
            Package = package,
            Classification = classification,
            SubmittedBy = submitter,
            // When the server recorded it, not the occurred time an officer may enter: retention clocks count from it (owner,
            // 9 December 2026, ruling 5).
            SubmittedAtUtc = e.RecordedAtUtc,
            LastSequence = 1,
            LastOccurredAtUtc = e.OccurredAtUtc,
        };
        return DropOff(initial, e, submitter);
    }

    private static EvidenceCustodyState Resubmit(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (state.Status != EvidenceStatus.Submitted || state.AwaitsAcceptance)
            throw new DomainException("evidence.resubmit.status", "Only an item sent back to its submitter is submitted again.");
        if (e.RecordedByUserId != state.SubmittedByUserId || state.HolderUserId != e.RecordedByUserId)
            throw new DomainException("evidence.resubmit.submitter", "Only the officer it was sent back to submits it again.");
        RequireFrom(state, e);
        RequireOld(state.Package, e.OldPackage);
        var package = e.NewPackage ?? throw new DomainException("evidence.values", "Record the item's values.");
        RequireValuesFit(package, state.Classification.RetentionClass);
        return DropOff(state with { Package = package }, e, state.SubmittedBy);
    }

    /// <summary>Into a temporary location, or handed to a named custodian waiting for their acceptance, with its witness if any.</summary>
    private static EvidenceCustodyState DropOff(EvidenceCustodyState state, EvidenceCustodyEvent e, EvidencePerson submitter)
    {
        var to = e.To;
        var witness = e.WitnessUserId;
        if (witness == submitter.UserId)
            throw new DomainException("evidence.witness.self", "The witness is a second person, not the officer submitting it.");

        var next = state with
        {
            Status = EvidenceStatus.Submitted,
            HolderParty = null,
            DueOn = null,
            IntakeWitnessUserId = witness,
            IntakeWitnessConfirmedAtUtc = null,
            PendingWitnessUserId = witness,
            PendingWitnessEventId = witness is null ? null : e.Id,
        };
        if (to?.Location is { } location)
            return next with { Location = location, Holder = null, PendingReceiverUserId = null, PendingHandOffEventId = null };
        if (to?.User is { } custodian)
        {
            if (custodian.UserId == submitter.UserId)
                throw new DomainException("evidence.submit.self", "Hand it to a custodian other than yourself, or put it in a drop locker.");
            return next with
            {
                Location = null,
                Holder = submitter,
                PendingReceiverUserId = custodian.UserId,
                PendingHandOffEventId = e.Id,
            };
        }
        throw new DomainException("evidence.submit.to", "Submit it into a temporary location or to a custodian.");
    }

    private static EvidenceCustodyState ConfirmWitness(EvidenceCustodyState state, EvidenceCustodyEvent e, Func<Guid, EvidenceCustodyEvent?> find)
    {
        if (state.PendingWitnessEventId is not { } pending || e.RefersToEventId != pending)
            throw new DomainException("evidence.witness.nothing", "Nothing on this item waits for that confirmation.");
        if (e.RecordedByUserId != state.PendingWitnessUserId)
            throw new DomainException("evidence.witness.not-named", "Only the witness it names confirms it, in their own session.");
        var act = find(pending) ?? throw new DomainException("evidence.witness.nothing", "The event to confirm is not in the chain.");

        var next = state with { PendingWitnessUserId = null, PendingWitnessEventId = null };
        return act.Kind switch
        {
            EvidenceCustodyKind.Submitted or EvidenceCustodyKind.Resubmitted => next with { IntakeWitnessConfirmedAtUtc = e.OccurredAtUtc },
            EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed => ApplyRecount(next, act),
            EvidenceCustodyKind.Destroyed => EndCustody(next, act.Kind),
            _ => throw new DomainException("evidence.witness.nothing", "That event takes no witness."),
        };
    }

    private static EvidenceCustodyState Accept(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (state.Status != EvidenceStatus.Submitted)
            throw new DomainException("evidence.accept.status", "Only a submitted item is accepted.");
        if (e.RecordedByUserId == state.SubmittedByUserId)
            throw new DomainException("evidence.accept.own", "A custodian does not accept their own submission.");
        if (state.PendingReceiverUserId is { } named && e.RecordedByUserId != named)
            throw new DomainException("evidence.accept.not-named", "It was handed to another custodian, who accepts it.");
        // The witness named at the submission now in force confirms first, also when the item is taken from its submitter in
        // person after a rejection: a rejected submission is submitted again with its witness (D5).
        if (state.IntakeWitnessUserId is not null && state.IntakeWitnessConfirmedAtUtc is null)
            throw new DomainException("evidence.accept.witness", "The intake witness has not confirmed yet.");
        RequireFrom(state, e);
        RequireOld(state.Package, e.OldPackage);
        var location = e.To?.Location ?? throw new DomainException("evidence.accept.to", "Accept it into a storage location.");
        var package = e.NewPackage ?? throw new DomainException("evidence.values", "Confirm or correct the item's values.");
        RequireValuesFit(package, state.Classification.RetentionClass);
        return InStorage(state, location) with { Package = package };
    }

    private static EvidenceCustodyState Reject(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (!state.AwaitsAcceptance)
            throw new DomainException("evidence.reject.status", "Only a submission waiting for acceptance is rejected.");
        if (e.RecordedByUserId == state.SubmittedByUserId)
            throw new DomainException("evidence.reject.own", "A custodian does not reject their own submission.");
        if (state.PendingReceiverUserId is { } named && e.RecordedByUserId != named)
            throw new DomainException("evidence.reject.not-named", "It was handed to another custodian, who accepts or rejects it.");
        RequireReason(e, "Say why it is rejected.");
        RequireFrom(state, e);
        if (e.To?.User is not { } submitter || submitter.UserId != state.SubmittedByUserId)
            throw new DomainException("evidence.reject.to", "A rejected item goes back to the officer who submitted it.");
        return state with
        {
            Location = null,
            Holder = submitter,
            PendingReceiverUserId = null,
            PendingHandOffEventId = null,
            PendingWitnessUserId = null,
            PendingWitnessEventId = null,
            // What the witness saw was sent back: a witness class's item is submitted again, and witnessed again (D5).
            IntakeWitnessConfirmedAtUtc = null,
        };
    }

    // ------------------------------------------------------------------
    // Movement (D7)
    // ------------------------------------------------------------------

    private static EvidenceCustodyState Move(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.move.status", "Only an item in storage is moved.", EvidenceStatus.InStorage);
        RequireNoMissingReport(state);
        RequireFrom(state, e);
        var location = e.To?.Location ?? throw new DomainException("evidence.move.to", "Move it to a storage location.");
        if (location.Id == state.LocationId)
            throw new DomainException("evidence.move.same", "It is already in that location.");
        return state with { Location = location };
    }

    private static EvidenceCustodyState CheckOut(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.checkout.status", "Only an item in storage is checked out.", EvidenceStatus.InStorage);
        RequireNoMissingReport(state);
        RequireFrom(state, e);
        if (e.PurposeCode is null || e.DueOn is null)
            throw new DomainException("evidence.checkout.purpose", "A checkout records its purpose and when it is due back.");
        return GiveTo(state with { DueOn = e.DueOn }, e);
    }

    private static EvidenceCustodyState HandOver(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.handover.status", "Only an item someone has checked out is handed over.", EvidenceStatus.CheckedOut);
        RequireNoMissingReport(state);
        if (state.HolderUserId != e.RecordedByUserId)
            throw new DomainException("evidence.handover.holder", "Only the person who has the item hands it over.");
        RequireFrom(state, e);
        if (e.To?.User?.UserId == e.RecordedByUserId)
            throw new DomainException("evidence.handover.self", "You already have it.");
        if (e.To?.Party is not null && e.DueOn is null)
            throw new DomainException("evidence.handover.due", "A hand-off to an outside party records when it is due back.");
        return GiveTo(e.To?.Party is not null ? state with { DueOn = e.DueOn } : state, e);
    }

    /// <summary>
    /// To an agency user: pending their receipt in their own session, the giver staying responsible (D7); at once when the user
    /// takes it themselves. To an outside party: at once, temporary, with its due date.
    /// </summary>
    private static EvidenceCustodyState GiveTo(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (e.To?.Party is { } party)
            return state with { Status = EvidenceStatus.CheckedOut, Location = null, Holder = null, HolderParty = party };
        if (e.To?.User is not { } receiver)
            throw new DomainException("evidence.handoff.to", "Hand it to an agency user or an outside party.");
        if (receiver.UserId == e.RecordedByUserId)
            return state with { Status = EvidenceStatus.CheckedOut, Location = null, Holder = receiver, HolderParty = null };
        return state with
        {
            Status = EvidenceStatus.InTransit,
            Location = null,
            // The giver stays responsible until it is received (D7): as they hold it now, or as the checkout names them.
            Holder = state.Holder ?? e.RecordedBy,
            HolderParty = null,
            PendingReceiverUserId = receiver.UserId,
            PendingHandOffEventId = e.Id,
        };
    }

    private static EvidenceCustodyState Receive(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.receive.status", "Nothing is on its way to you.", EvidenceStatus.InTransit);
        RequireNoMissingReport(state);
        if (e.RecordedByUserId != state.PendingReceiverUserId)
            throw new DomainException("evidence.receive.not-named", "Only the person it is on its way to receives it, in their own session.");
        if (e.RefersToEventId != state.PendingHandOffEventId)
            throw new DomainException("evidence.receive.handoff", "That is not the hand-off waiting for you.");
        RequireFrom(state, e);
        if (e.To?.User is not { } receiver || receiver.UserId != e.RecordedByUserId)
            throw new DomainException("evidence.receive.to", "The person receiving it has it.");
        return state with
        {
            Status = EvidenceStatus.CheckedOut,
            Holder = receiver,
            PendingReceiverUserId = null,
            PendingHandOffEventId = null,
        };
    }

    private static EvidenceCustodyState Withdraw(EvidenceCustodyState state, EvidenceCustodyEvent e, Func<Guid, EvidenceCustodyEvent?> find)
    {
        RequireStatus(state, "evidence.withdraw.status", "No hand-off is waiting to be withdrawn.", EvidenceStatus.InTransit);
        RequireNoMissingReport(state);
        if (state.PendingHandOffEventId is not { } pending || e.RefersToEventId != pending)
            throw new DomainException("evidence.withdraw.handoff", "That is not the hand-off waiting to be received.");
        var handOff = find(pending) ?? throw new DomainException("evidence.withdraw.handoff", "The hand-off is not in the chain.");
        if (e.RecordedByUserId != handOff.RecordedByUserId)
            throw new DomainException("evidence.withdraw.giver", "Only the person who gave it withdraws a hand-off.");
        RequireFrom(state, e);
        var back = handOff.From;
        if (!SamePlace(back, e.To))
            throw new DomainException("evidence.withdraw.to", "A withdrawn hand-off goes back to where it came from.");

        var cleared = state with { PendingReceiverUserId = null, PendingHandOffEventId = null };
        return back?.Location is { } location
            ? InStorage(cleared, location)
            : cleared with { Status = EvidenceStatus.CheckedOut };
    }

    private static EvidenceCustodyState ReturnFromParty(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (state.Status != EvidenceStatus.CheckedOut || state.HolderParty is null)
            throw new DomainException("evidence.return.status", "Only an item out to an outside party comes back from one.");
        RequireNoMissingReport(state);
        RequireFrom(state, e);
        if (e.To?.User is not { } receiver || receiver.UserId != e.RecordedByUserId)
            throw new DomainException("evidence.return.to", "The agency user receiving it records its return.");
        return state with { HolderParty = null, Holder = receiver };
    }

    private static EvidenceCustodyState CheckIn(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.checkin.status", "Only a checked-out item is checked in.", EvidenceStatus.CheckedOut);
        RequireNoMissingReport(state);
        RequireFrom(state, e);
        var location = e.To?.Location ?? throw new DomainException("evidence.checkin.to", "Check it in to a storage location.");
        return InStorage(state, location);
    }

    private static EvidenceCustodyState Extend(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.extend.status", "Only a checkout is extended.", EvidenceStatus.CheckedOut, EvidenceStatus.InTransit);
        if (state.DueOn is null)
            throw new DomainException("evidence.extend.due", "This checkout has no due date to extend.");
        if (e.DueOn is not { } due || due == state.DueOn)
            throw new DomainException("evidence.extend.due", "Give the new due date.");
        return state with { DueOn = due };
    }

    // ------------------------------------------------------------------
    // Recounts, reseals and reclassification (D2, D4)
    // ------------------------------------------------------------------

    private static EvidenceCustodyState Recount(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        var holdsInHand = state.Status == EvidenceStatus.InStorage
            || (state.Status == EvidenceStatus.CheckedOut && state.HolderUserId is not null);
        if (!holdsInHand)
            throw new DomainException("evidence.recount.status", "Recount or reseal it in storage, or while an agency user has it.");
        RequireNoMissingReport(state);
        if (state.PendingWitnessEventId is not null)
            throw new DomainException("evidence.recount.pending", "An earlier recount or reseal is waiting for its witness.");
        // The values are counted under one class: a recount waits for a pending reclassification's answer, and the other way round.
        if (state.PendingReclassificationEventId is not null)
            throw new DomainException("evidence.recount.reclassification", "A reclassification is waiting for its answer: recount once it is answered.");
        if (e.WitnessUserId is not { } witness)
            throw new DomainException("evidence.recount.witness", "Name the witness who confirms it.");
        if (witness == e.RecordedByUserId)
            throw new DomainException("evidence.witness.self", "The witness is a second person, not the custodian.");
        RequireOld(state.Package, e.OldPackage);
        var after = e.NewPackage ?? throw new DomainException("evidence.values", "Record the new values.");
        RequireValuesFit(after, state.Classification.RetentionClass);
        if (after == state.Package)
            throw new DomainException("evidence.recount.same", "Nothing changed.");
        if (e.Kind == EvidenceCustodyKind.Recounted && !after.SameSealAs(state.Package))
            throw new DomainException("evidence.recount.seal", "A recount changes the counts; record a reseal for the packaging and seal.");
        if (e.Kind == EvidenceCustodyKind.Resealed && !after.SameCountAs(state.Package))
            throw new DomainException("evidence.reseal.count", "A reseal changes the packaging and seal; record a recount for the counts.");
        return state with { PendingWitnessUserId = witness, PendingWitnessEventId = e.Id };
    }

    /// <summary>A confirmed recount or reseal: the values it records take effect.</summary>
    private static EvidenceCustodyState ApplyRecount(EvidenceCustodyState state, EvidenceCustodyEvent recount)
    {
        RequireOld(state.Package, recount.OldPackage);
        RequireValuesFit(recount.NewPackage!, state.Classification.RetentionClass);
        return state with { Package = recount.NewPackage! };
    }

    private static EvidenceCustodyState RequestReclassification(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (state.Status is EvidenceStatus.Submitted or EvidenceStatus.Missing or EvidenceStatus.Disposed)
            throw new DomainException("evidence.reclassify.status",
                "A reclassification is asked for once the item is accepted, and not while it is missing or once it is disposed of.");
        RequireNoPendingRecount(state);
        if (state.PendingReclassificationEventId is not null)
            throw new DomainException("evidence.reclassify.pending", "An earlier reclassification is waiting for its answer.");
        RequireReason(e, "Say why it should be reclassified.");
        if (e.OldClassification != state.Classification)
            throw new DomainException("evidence.reclassify.stale", "The item was reclassified meanwhile. Read it again.");
        if (e.NewClassification is not { } after || after == state.Classification)
            throw new DomainException("evidence.reclassify.same", "Nothing would change.");
        RequireReclassifiedValues(state, e.OldPackage, e.NewPackage, after.RetentionClass);
        return state with { PendingReclassificationEventId = e.Id };
    }

    /// <summary>
    /// The values a reclassification leaves the item with fit its new class (owner, 9 December 2026, on #648): the item's own, or
    /// those the request carries, which differ from the item's only in what the class decides (a counted amount on becoming
    /// <c>Currency</c>, a weight dropped on leaving <c>Drugs</c>); the quantity, packaging and seal change only by a recount or
    /// reseal. A request that carries values names the item's values it was made against, so a change meanwhile is refused.
    /// </summary>
    private static void RequireReclassifiedValues(EvidenceCustodyState state, EvidencePackage? before, EvidencePackage? values,
        string retentionClass)
    {
        if (values is null)
        {
            if (before is not null)
                throw new DomainException("evidence.reclassify.values", "Old values are recorded only with new ones.");
            RequireValuesFit(state.Package, retentionClass);
            return;
        }
        RequireOld(state.Package, before);
        if (values.Quantity != state.Package.Quantity || !values.SameSealAs(state.Package))
            throw new DomainException("evidence.reclassify.values",
                "A reclassification changes only the amount or weight the new class records; record a recount or reseal for the rest.");
        // The amount changes only on entering or leaving Currency, the weight only on entering or leaving Drugs: within the same
        // class a count is changed by a witnessed recount, never by a reclassification.
        var from = state.Classification.RetentionClass;
        var amountChanges = values.CurrencyAmount != state.Package.CurrencyAmount;
        var weightChanges = values.GrossWeight != state.Package.GrossWeight || values.WeightUnit != state.Package.WeightUnit;
        if ((amountChanges && (from == EvidenceRetentionClasses.Currency) == (retentionClass == EvidenceRetentionClasses.Currency))
            || (weightChanges && (from == EvidenceRetentionClasses.Drugs) == (retentionClass == EvidenceRetentionClasses.Drugs)))
            throw new DomainException("evidence.reclassify.values",
                "A reclassification changes the amount only on entering or leaving Currency, and the weight only on entering or leaving Drugs; record a recount for the rest.");
        RequireValuesFit(values, retentionClass);
    }

    private static EvidenceCustodyState AnswerReclassification(EvidenceCustodyState state, EvidenceCustodyEvent e, Func<Guid, EvidenceCustodyEvent?> find)
    {
        if (state.PendingReclassificationEventId is not { } pending || e.RefersToEventId != pending)
            throw new DomainException("evidence.reclassify.nothing", "No reclassification of this item waits for that answer.");
        var request = find(pending) ?? throw new DomainException("evidence.reclassify.nothing", "The request is not in the chain.");
        if (e.RecordedByUserId == request.RecordedByUserId)
            throw new DomainException("evidence.reclassify.own", "Someone other than the person who asked answers a reclassification.");
        // A missing item takes only Found or a correction: a reclassification waiting when it went missing is answered once found.
        if (state.Status is EvidenceStatus.Missing or EvidenceStatus.Disposed)
            throw new DomainException("evidence.reclassify.status", "The item is missing: answer the reclassification once it is found.");
        RequireNoPendingRecount(state);

        var next = state with { PendingReclassificationEventId = null };
        if (e.Kind == EvidenceCustodyKind.ReclassifyRefused)
        {
            RequireReason(e, "Say why the reclassification is declined.");
            return next;
        }

        if (e.OldClassification != state.Classification || e.OldClassification != request.OldClassification
            || e.NewClassification is null || e.NewClassification != request.NewClassification
            || e.OldPackage != request.OldPackage || e.NewPackage != request.NewPackage)
            throw new DomainException("evidence.reclassify.mismatch", "The confirmation must make the change that was asked for.");
        RequireReclassifiedValues(state, e.OldPackage, e.NewPackage, e.NewClassification.RetentionClass);
        return next with { Classification = e.NewClassification, Package = e.NewPackage ?? state.Package };
    }

    // ------------------------------------------------------------------
    // Missing and found
    // ------------------------------------------------------------------

    private static EvidenceCustodyState ReportMissing(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        RequireStatus(state, "evidence.missing.status", "Only an accepted item that is not already missing is reported missing.",
            EvidenceStatus.InStorage, EvidenceStatus.InTransit, EvidenceStatus.CheckedOut);
        if (state.PendingMissingEventId is not null)
            throw new DomainException("evidence.missing.pending", "It is already reported missing, waiting for confirmation.");
        RequireReason(e, "Say where it was expected and how it was found missing.");
        return state with { PendingMissingEventId = e.Id };
    }

    private static EvidenceCustodyState ConfirmMissing(EvidenceCustodyState state, EvidenceCustodyEvent e, Func<Guid, EvidenceCustodyEvent?> find)
    {
        if (state.PendingMissingEventId is not { } pending || e.RefersToEventId != pending)
            throw new DomainException("evidence.missing.nothing", "No missing report of this item waits for that confirmation.");
        var report = find(pending) ?? throw new DomainException("evidence.missing.nothing", "The report is not in the chain.");
        if (e.RecordedByUserId == report.RecordedByUserId)
            throw new DomainException("evidence.missing.own", "Someone other than the person who reported it confirms an item missing.");
        // Whoever is answerable for it does not end that by confirming it lost.
        if (e.RecordedByUserId == state.HolderUserId || e.RecordedByUserId == state.PendingReceiverUserId)
            throw new DomainException("evidence.missing.holder", "The person who has it, or to whom it is on its way, does not confirm it missing.");
        RequireFrom(state, e);
        return state with
        {
            Status = EvidenceStatus.Missing,
            Location = null,
            Holder = null,
            HolderParty = null,
            PendingReceiverUserId = null,
            PendingHandOffEventId = null,
            DueOn = null,
            PendingWitnessUserId = null,
            PendingWitnessEventId = null,
            PendingMissingEventId = null,
        };
    }

    private static EvidenceCustodyState Find(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        // Written off, or it would have been refused before (RequireInCustody): nobody knew where it was, as of a missing one.
        var whereaboutsUnknown = state.Status is EvidenceStatus.Missing or EvidenceStatus.Disposed;
        if (!whereaboutsUnknown && state.PendingMissingEventId is null)
            throw new DomainException("evidence.found.status", "Only a missing item, or one reported missing, is found.");
        // A hand-off waiting for its receiver ends only by its receipt or its giver's withdrawal (D7), or a confirmed missing report.
        if (state.Status == EvidenceStatus.InTransit)
            throw new DomainException("evidence.found.in-transit",
                "It is on its way to someone: it is received or withdrawn, or the missing report is corrected.");
        if (!whereaboutsUnknown)
            RequireFrom(state, e);
        else if (e.From is not null)
            throw new DomainException("evidence.chain.from", "Nobody knew where the missing item was.");
        var location = e.To?.Location ?? throw new DomainException("evidence.found.to", "Put it in a storage location.");
        return InStorage(state, location) with { PendingMissingEventId = null, DisposedKind = null };
    }

    // ------------------------------------------------------------------
    // Dispositions carried out (D14 to D16)
    // ------------------------------------------------------------------

    /// <summary>
    /// Once an item's custody has ended nothing more happens to it here, but that one written off is found; and while its destruction waits
    /// for the witness nothing else does, or it would be in two places. A correction is the replay's (<see cref="CheckCorrection"/>).
    /// </summary>
    private static void RequireInCustody(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (state.Status == EvidenceStatus.Disposed
            && !(e.Kind == EvidenceCustodyKind.Found && state.DisposedKind == nameof(EvidenceCustodyKind.WrittenOff)))
            throw new DomainException("evidence.disposed", "The item's custody has ended.");
        if (state.AwaitsDestructionWitness && e.Kind != EvidenceCustodyKind.WitnessConfirmed)
            throw new DomainException("evidence.disposal.pending",
                "Its destruction is recorded and waits for the witness: they confirm it, or a correction sets it aside.");
    }

    /// <summary>
    /// An approved disposition carried out: the item leaves the agency's custody from where its kind lets it, or is kept until a later day.
    /// That it was approved, by whom and what else stands in the way is the request's to check (<see cref="EvidenceDispositionRequest"/>).
    /// A destruction with a witness takes effect when they confirm it, as a recount does.
    /// </summary>
    private static EvidenceCustodyState CarryOut(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (e.DispositionRequestId is null)
            throw new DomainException("evidence.disposition.request", "It is done only on a disposition request that was approved.");
        var party = e.To?.Party;
        var withTheParty = state.Status == EvidenceStatus.CheckedOut && party is not null && state.HolderParty?.PartyCode == party.PartyCode;
        var fromHere = e.Kind switch
        {
            EvidenceCustodyKind.WrittenOff => state.Status == EvidenceStatus.Missing,
            EvidenceCustodyKind.KeptByParty => withTheParty,
            EvidenceCustodyKind.TransferredPermanently => withTheParty || state.Status == EvidenceStatus.InStorage,
            _ => state.Status == EvidenceStatus.InStorage,
        };
        if (!fromHere)
            throw new DomainException(EvidenceDispositionCodes.State, "The item is not where this disposition can be carried out from.");
        RequireNoMissingReport(state);
        if (state.PendingWitnessEventId is not null || state.PendingReclassificationEventId is not null)
            throw new DomainException(EvidenceDispositionCodes.State, "An act on the item waits for a second person. Settle it first.");
        if (EvidenceDisposals.GoesToAParty(e.Kind) ? party is null : e.To is not null)
            throw new DomainException("evidence.disposition.to", "Only a delivery, a transfer or an item a party kept goes to an outside party.");
        if ((e.Kind == EvidenceCustodyKind.ReleasedToOwner) != (e.RecipientName is not null && e.IdentificationSeen is not null))
            throw new DomainException("evidence.disposition.recipient", "A return records whom the item went back to and the identification they showed.");

        if (e.Kind == EvidenceCustodyKind.Retained)
        {
            if (e.From is not null)
                throw new DomainException("evidence.chain.from", "A kept item stays where it is.");
            return state with { ReviewOn = e.ReviewOn ?? throw new DomainException("evidence.disposition.review-day", "Give the day to look at the item again.") };
        }

        RequireFrom(state, e);
        if ((e.Kind == EvidenceCustodyKind.Destroyed) != (e.DestructionMethodCode is not null))
            throw new DomainException("evidence.disposition.method", "A destruction records how the item was destroyed.");
        if (e.WitnessUserId is not { } witness)
            return EndCustody(state, e.Kind);
        if (e.Kind != EvidenceCustodyKind.Destroyed)
            throw new DomainException("evidence.disposition.witness", "Only a destruction takes a witness.");
        if (witness == e.RecordedByUserId)
            throw new DomainException("evidence.witness.self", "The witness is a second person, not the custodian.");
        return state with { PendingWitnessUserId = witness, PendingWitnessEventId = e.Id, DisposedKind = e.Kind.ToString() };
    }

    /// <summary>The agency has the item no more: nobody and no place of its holds it, and nothing about it waits.</summary>
    private static EvidenceCustodyState EndCustody(EvidenceCustodyState state, EvidenceCustodyKind kind) => state with
    {
        Status = EvidenceStatus.Disposed,
        DisposedKind = kind.ToString(),
        Location = null,
        Holder = null,
        HolderParty = null,
        DueOn = null,
        ReviewOn = null,
    };

    // ------------------------------------------------------------------
    // Corrections (D6, and the rules beside the table)
    // ------------------------------------------------------------------

    /// <summary>
    /// A correction names an earlier event of the chain, not a correction, not one already corrected, and not what a second
    /// person confirmed (a confirmation or a refusal, an answered reclassification request, a confirmed recount, reseal or missing
    /// report): those are reversed by a new act of the same kind. The submission and the acceptance are corrected only in their
    /// from and to (an acceptance's values change only by a recount), never set aside. A disposition carried out is neither: two people
    /// decided it. A destruction whose witness has not confirmed it is set aside, as a recount is: it has taken no effect. Nor is the find of
    /// an item written off: one person would end its custody again, past whatever holds it now.
    /// </summary>
    private static void CheckCorrection(EvidenceCustodyEvent correction, IReadOnlyList<EvidenceCustodyEvent> events,
        IReadOnlyDictionary<Guid, EvidenceCustodyEvent> earlierCorrections)
    {
        if (string.IsNullOrWhiteSpace(correction.Reason))
            throw new DomainException("evidence.reason-required", "Say why the event is corrected.");
        if (correction.CorrectsEventId is not { } targetId)
            throw new DomainException("evidence.correct.target", "Name the event to correct.");
        var target = events.FirstOrDefault(e => e.Id == targetId && e.Sequence < correction.Sequence)
            ?? throw new DomainException("evidence.correct.target", "The event to correct is not earlier in this item's chain.");
        if (earlierCorrections.ContainsKey(targetId))
            throw new DomainException("evidence.correct.twice", "That event was already corrected.");

        var answered = events.Any(e => e.Sequence < correction.Sequence && e.RefersToEventId == targetId && e.Kind is
            EvidenceCustodyKind.WitnessConfirmed or EvidenceCustodyKind.MissingConfirmed
            or EvidenceCustodyKind.ReclassifyConfirmed or EvidenceCustodyKind.ReclassifyRefused);
        switch (target.Kind)
        {
            case EvidenceCustodyKind.Corrected:
                throw new DomainException("evidence.correct.correction", "A correction is not corrected; record another act.");
            case var kind when EvidenceDisposals.CarriesOut(kind) && (answered || target.WitnessUserId is null):
                throw new DomainException("evidence.correct.disposal", "A disposition that was carried out is never set aside.");
            // Nothing but the find follows a write-off, so the act before it says what it reversed.
            case EvidenceCustodyKind.Found when correction.From is null && correction.To is null
                && events.LastOrDefault(e => e.Sequence < target.Sequence && e.Kind != EvidenceCustodyKind.Corrected)?.Kind == EvidenceCustodyKind.WrittenOff:
                throw new DomainException("evidence.correct.disposal",
                    "The item was found after it was written off. If it is missing after all, report it missing and ask for its write-off again.");
            case EvidenceCustodyKind.WitnessConfirmed or EvidenceCustodyKind.MissingConfirmed
                or EvidenceCustodyKind.ReclassifyConfirmed or EvidenceCustodyKind.ReclassifyRefused:
                throw new DomainException("evidence.correct.confirmed",
                    "What a second person confirmed is not set aside by a correction; record a new act of the same kind.");
            // The receiver's receipt and the giver's withdrawal are each that person's own act on a hand-off (D7): a custodian
            // does not undo them. A wrong hand-off is reversed by another hand-off.
            case EvidenceCustodyKind.Received or EvidenceCustodyKind.Withdrawn:
                throw new DomainException("evidence.correct.confirmed",
                    "A receipt or a withdrawal is that person's own act and is not set aside by a correction; record another hand-off.");
            case EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed or EvidenceCustodyKind.ReportedMissing
                or EvidenceCustodyKind.ReclassifyRequested when answered:
                throw new DomainException("evidence.correct.confirmed",
                    target.Kind == EvidenceCustodyKind.ReportedMissing
                        ? "A confirmed missing report is reversed by recording the item found."
                        : "What a second person confirmed is not set aside by a correction; record a new act of the same kind.");
            case EvidenceCustodyKind.Submitted or EvidenceCustodyKind.Accepted
                when correction.From is null && correction.To is null:
                throw new DomainException("evidence.correct.endpoints-only",
                    target.Kind == EvidenceCustodyKind.Submitted
                        ? "The submission that took the item in is corrected only in where it went."
                        : "An acceptance is corrected only in its from and to; its values change only by a recount, or with a confirmed change of class.");
        }

        if (target.Kind == EvidenceCustodyKind.Submitted && correction.From is not null && !SamePlace(correction.From, target.From))
            throw new DomainException("evidence.correct.endpoints-only", "The submission is always from the officer who submitted it.");

        // A hand-off is the giver's or the receiver's own act (D7): only the person who recorded it corrects it.
        if (target.Kind is EvidenceCustodyKind.CheckedOut or EvidenceCustodyKind.HandedOver or EvidenceCustodyKind.ReturnedFromParty
            && correction.RecordedByUserId != target.RecordedByUserId)
            throw new DomainException("evidence.correct.own-act",
                "A hand-off is corrected only by the person who recorded it; otherwise it is reversed by another hand-off.");

        if (correction.From is null && correction.To is null)
            return;
        // The right from and to are for an act that moved the item, and must differ from what it recorded.
        if (!MovementKinds.Contains(target.Kind))
            throw new DomainException("evidence.correct.no-movement", "That act moved nothing: it is set aside, with no from or to.");
        // One whose person a court order took out can have been another name: it is not certain that nothing was corrected.
        if ((correction.From is null || (SamePlace(correction.From, target.From) && !IsRedacted(correction.From) && !IsRedacted(target.From)))
            && (correction.To is null || (SamePlace(correction.To, target.To) && !IsRedacted(correction.To) && !IsRedacted(target.To))))
            throw new DomainException("evidence.correct.same", "That is what the act already recorded.");
    }

    /// <summary>The acts that record where an item came from and went to, which a correction may give rightly.</summary>
    private static readonly IReadOnlySet<EvidenceCustodyKind> MovementKinds = new HashSet<EvidenceCustodyKind>
    {
        EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Resubmitted, EvidenceCustodyKind.Accepted, EvidenceCustodyKind.Rejected,
        EvidenceCustodyKind.Moved, EvidenceCustodyKind.CheckedOut, EvidenceCustodyKind.HandedOver, EvidenceCustodyKind.ReturnedFromParty,
        EvidenceCustodyKind.CheckedIn, EvidenceCustodyKind.Found,
    };

    // ------------------------------------------------------------------
    // Shared rules
    // ------------------------------------------------------------------

    private static EvidenceCustodyState InStorage(EvidenceCustodyState state, EvidenceLocationRef location) => state with
    {
        Status = EvidenceStatus.InStorage,
        Location = location,
        Holder = null,
        HolderParty = null,
        PendingReceiverUserId = null,
        PendingHandOffEventId = null,
        DueOn = null,
    };

    private static void RequireStatus(EvidenceCustodyState state, string code, string message, params EvidenceStatus[] allowed)
    {
        if (!allowed.Contains(state.Status))
            throw new DomainException(code, message);
    }

    private static void RequireNoMissingReport(EvidenceCustodyState state)
    {
        if (state.PendingMissingEventId is not null)
            throw new DomainException("evidence.missing.pending",
                "It is reported missing, waiting for confirmation: record it found, or have the report corrected.");
    }

    /// <summary>A pending witness is a recount's or a reseal's here (intake's and a destruction's are refused before): the class does not change under it.</summary>
    private static void RequireNoPendingRecount(EvidenceCustodyState state)
    {
        if (state.PendingWitnessEventId is not null)
            throw new DomainException("evidence.reclassify.recount",
                "A recount or reseal is waiting for its witness: reclassify once it is confirmed or corrected.");
    }

    private static void RequireReason(EvidenceCustodyEvent e, string message)
    {
        if (string.IsNullOrWhiteSpace(e.Reason))
            throw new DomainException("evidence.reason-required", message);
    }

    /// <summary>The event's from is where the item is: a movement recorded from anywhere else does not follow the chain.</summary>
    private static void RequireFrom(EvidenceCustodyState state, EvidenceCustodyEvent e)
    {
        if (!SamePlace(state.Whereabouts, e.From))
            throw new DomainException("evidence.chain.from", "It is not where this act says it came from.");
    }

    private static void RequireOld(EvidencePackage current, EvidencePackage? recordedBefore)
    {
        if (recordedBefore != current)
            throw new DomainException("evidence.values.stale", "The item's values changed meanwhile. Read it again.");
    }

    /// <summary>
    /// The item's values fit <paramref name="retentionClass"/> (an amount only for currency and required there, a weight only for
    /// drugs). A reclassification whose values would not fit is refused; the request carries the values the new class needs
    /// (<see cref="RequireReclassifiedValues"/>).
    /// </summary>
    private static void RequireValuesFit(EvidencePackage values, string retentionClass)
    {
        try
        {
            EvidencePackage.Checked(values, retentionClass);
        }
        catch (DomainException refusal)
        {
            throw new DomainException("evidence.reclassify.values", $"The item's values do not fit that class: {refusal.Message}");
        }
    }

    /// <summary>
    /// Whether both are the same place, as far as the chain still says. A court order can take a person's name out of one act of a chain, or out of
    /// two (roadmap 1.20 PR 4d): between a name with a redaction's mark in it and any other, the party and its person's number decide.
    /// </summary>
    private static bool SamePlace(EvidenceEndpoint? a, EvidenceEndpoint? b)
    {
        if (a?.Party is { } one && b?.Party is { } other && (IsRedacted(a) || IsRedacted(b)))
            return one.PartyCode == other.PartyCode && one.PersonNumber == other.PersonNumber;
        return a is null ? b is null : a.SamePlaceAs(b);
    }

    private static bool IsRedacted(EvidenceEndpoint? at) =>
        at?.Party is { PersonName: { } name } && name.Contains(CourtOrderTexts.Mark, StringComparison.Ordinal);
}
