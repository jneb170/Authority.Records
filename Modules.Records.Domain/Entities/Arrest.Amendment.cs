using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Amendments of an approved arrest report (the owner's ruling on #501, 6 December 2026: "require a reason, as incident
// amendments do"). As for incidents (Incident.Amendment.cs, roadmap 1.1 PR 3): taking the approved arrest for editing
// asks for a reason and opens an amendment that records who, when and why, and the save-time freeze (ArrestReviewFreeze)
// refuses a change to it by anyone without an open amendment. Where the agency requires re-approval after a change, the
// first change in it sends an open arrest back for approval (Amended).
public sealed partial class Arrest
{
    private readonly List<ArrestAmendment> _amendments = [];

    /// <summary>Every amendment of the approved arrest report, oldest first.</summary>
    public IReadOnlyList<ArrestAmendment> Amendments => _amendments.AsReadOnly();

    /// <summary>Taking this arrest for editing opens an amendment with a reason: its report is approved.</summary>
    public bool EditingNeedsAmendment => ReviewStatus == ReviewStatuses.Approved;

    /// <summary>
    /// The amendment <paramref name="userId"/> is editing the arrest under: not ended, theirs, and they still hold the
    /// arrest's lock (one that lapsed still counts until someone else takes the arrest, as the lock itself does).
    /// </summary>
    public ArrestAmendment? OpenAmendmentOf(Guid userId) =>
        LockedByUserId == userId
            ? _amendments.LastOrDefault(a => !a.IsEnded && a.UserId == userId)
            : null;

    /// <summary>A change was saved in an amendment since the report was last approved: "changed after approval".</summary>
    public bool ChangedAfterApproval =>
        ApprovedAtUtc is { } approved && _amendments.Any(a => a.FirstChangedAtUtc is { } changed && changed >= approved);

    /// <summary>
    /// Takes the approved arrest for editing: acquires its lock and opens an amendment with <paramref name="reason"/>, in
    /// one save. The lock rules are those of <see cref="Common.Primitives.LockableAggregateRoot{TAggregate}.AcquireLock"/>
    /// and the arrest's authorization policy. An arrest whose report is not approved is edited by taking its lock as before.
    /// </summary>
    public ArrestAmendment StartAmendment(IModificationContext context, string reason, TimeSpan lockTimeout)
    {
        if (!EditingNeedsAmendment)
        {
            Refuse("arrest.amendment.not-approved",
                ReviewStatus == ReviewStatuses.Pending
                    ? "This arrest report is waiting for review, so it can't be changed. Its author can withdraw the submission."
                    : "Only an approved arrest report is amended. Modify this one as usual.");
        }

        var text = AmendmentReason(reason);

        base.AcquireLock(context, lockTimeout);
        var now = Clock.UtcNow;
        EndOpenAmendments(now);
        var amendment = new ArrestAmendment(Id, context.UserId, now, text);
        _amendments.Add(amendment);

        AddDomainEvent(new ArrestAmendmentStartedDomainEvent(Id, amendment.Id, context.UserId, text));
        return amendment;
    }

    /// <summary>
    /// On an approved arrest a plain acquire is refused (<c>arrest.amendment.required</c>): editing it needs a reason
    /// (<see cref="StartAmendment"/>). Someone else's live lock is refused first, as it is anywhere, so the refusal names
    /// the holder and the screens can offer to take it over. The user who already holds it under an open amendment may
    /// take it again, as after a lapse or a reload, and stays in that amendment. Otherwise a plain acquire is a new edit
    /// unless the user already holds the lock: it ends any amendment left open.
    /// </summary>
    public override void AcquireLock(IModificationContext context, TimeSpan lockTimeout)
    {
        if (EditingNeedsAmendment && OpenAmendmentOf(context.UserId) is null)
        {
            // The lock's own rules first (not archived, the policy's, someone else's live lock), in its order.
            EnsureNotArchived();
            AuthorizationPolicy.EnsureCanAcquireLock(this, context);
            if (IsLockedByAnother(context.UserId, lockTimeout) && !context.CanOverrideLocks)
                throw new DomainException("record.locked", "Record is currently locked by another user.");
            Refuse("arrest.amendment.required",
                "This arrest report is approved. Say why you are changing it to start an amendment.");
        }

        var heldAlready = LockedByUserId == context.UserId;
        base.AcquireLock(context, lockTimeout);
        if (!heldAlready)
            EndOpenAmendments(Clock.UtcNow);
    }

    /// <summary>
    /// Taking over the lock of an approved arrest ends its holder's amendment and opens one for the new holder, whose
    /// take-over reason is the amendment's: they gave it to edit the arrest.
    /// </summary>
    public override void TakeOverLock(IModificationContext context, string reason, TimeSpan lockTimeout)
    {
        base.TakeOverLock(context, reason, lockTimeout);
        if (!EditingNeedsAmendment)
            return;

        var now = Clock.UtcNow;
        EndOpenAmendments(now);
        var text = reason.Trim();
        if (text.Length > ReportReviewRules.MaxAmendmentReasonLength)
            text = text[..ReportReviewRules.MaxAmendmentReasonLength];
        var amendment = new ArrestAmendment(Id, context.UserId, now, text);
        _amendments.Add(amendment);
        AddDomainEvent(new ArrestAmendmentStartedDomainEvent(Id, amendment.Id, context.UserId, text));
    }

    /// <summary>Releasing the lock ends the amendment the arrest was edited under.</summary>
    public override void ReleaseLock(IModificationContext context)
    {
        base.ReleaseLock(context);
        if (!IsLocked)
            EndOpenAmendments(Clock.UtcNow);
    }

    /// <summary>A holder who may no longer see the arrest loses its lock and, with it, the amendment they had open.</summary>
    public override void ReleaseLockOfHolderWhoCannotSee(Guid userId)
    {
        base.ReleaseLockOfHolderWhoCannotSee(userId);
        if (!IsLocked)
            EndOpenAmendments(Clock.UtcNow);
    }

    /// <summary>
    /// The save-time freeze calls this when a save by <paramref name="userId"/> changes what the approved arrest says:
    /// the amendment they hold open records its first change, which is what "changed after approval" reads. Where
    /// <paramref name="sendBack"/> (the agency reviews arrest reports and asks for re-approval after a change, read as the
    /// change is saved), an open arrest goes back for approval (<see cref="ReviewStatuses.Amended"/>) and must be approved
    /// again before it closes or is finalized; a closed one is not sent back, since it can't be submitted again. Refused
    /// without an open amendment (<c>arrest.amendment.required</c>).
    /// </summary>
    public void NoteAmendmentChange(Guid userId, bool sendBack)
    {
        var amendment = OpenAmendmentOf(userId);
        if (amendment is null)
        {
            Refuse("arrest.amendment.required",
                "This arrest report is approved. Say why you are changing it to start an amendment, then change it.");
        }

        amendment!.NoteChange(Clock.UtcNow);
        if (sendBack && ReviewStatus == ReviewStatuses.Approved && Status == RecordStatus.Open)
        {
            ReviewStatus = ReviewStatuses.Amended;
            AddDomainEvent(new ArrestAmendedDomainEvent(Id, userId));
        }
    }

    private void EndOpenAmendments(DateTime nowUtc)
    {
        foreach (var open in _amendments.Where(a => !a.IsEnded))
            open.End(nowUtc);
    }

    private static string AmendmentReason(string? reason)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("arrest.amendment.reason-required", "Say why you are changing this approved report.");
        if (text.Length > ReportReviewRules.MaxAmendmentReasonLength)
            Refuse("arrest.amendment.reason-too-long",
                $"The reason can't be longer than {ReportReviewRules.MaxAmendmentReasonLength} characters.");
        return text;
    }
}
