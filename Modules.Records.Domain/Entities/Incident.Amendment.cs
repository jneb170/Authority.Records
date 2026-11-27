using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Amendments after approval (roadmap 1.1 PR 3, "Amendments" in Documents/specs/1.1-report-approval.md). Taking an
// approved report for editing asks for a reason and opens an amendment that records who, when and why; the save-time
// freeze notes the first change saved in it. Built in three steps (expand, switch, enforce): this is PR 3a, so a plain
// lock and a save on an approved report still work as before 1.1; PR 3c refuses them without an open amendment and
// sends an amended report back for approval where the agency requires it.
public sealed partial class Incident
{
    private readonly List<IncidentAmendment> _amendments = [];

    /// <summary>Every amendment of the approved report, oldest first.</summary>
    public IReadOnlyList<IncidentAmendment> Amendments => _amendments.AsReadOnly();

    /// <summary>Taking this report for editing opens an amendment with a reason: it is approved.</summary>
    public bool EditingNeedsAmendment => ReviewStatus == ReviewStatuses.Approved;

    /// <summary>
    /// The amendment <paramref name="userId"/> is editing the report under: not ended, theirs, and they still hold the
    /// report's lock (one that lapsed still counts until someone else takes the report, as the lock itself does).
    /// </summary>
    public IncidentAmendment? OpenAmendmentOf(Guid userId) =>
        LockedByUserId == userId
            ? _amendments.LastOrDefault(a => !a.IsEnded && a.UserId == userId)
            : null;

    /// <summary>A change was saved in an amendment since the report was last approved: "changed after approval".</summary>
    public bool ChangedAfterApproval =>
        ApprovedAtUtc is { } approved && _amendments.Any(a => a.FirstChangedAtUtc is { } changed && changed >= approved);

    /// <summary>
    /// Takes the approved report for editing: acquires its lock and opens an amendment with <paramref name="reason"/>,
    /// in one save. The lock rules are those of <see cref="LockableAggregateRoot{TAggregate}.AcquireLock"/> (not
    /// archived, closed or deleted, and not while someone else holds a live lock). A report that is not approved is
    /// edited by taking its lock as before.
    /// </summary>
    public IncidentAmendment StartAmendment(IModificationContext context, string reason, TimeSpan lockTimeout)
    {
        if (!EditingNeedsAmendment)
        {
            Refuse("incident.amendment.not-approved",
                ReviewStatus == ReviewStatuses.Pending
                    ? "This report is waiting for review, so it can't be changed. Its author can withdraw the submission."
                    : "Only an approved report is amended. Modify this one as usual.");
        }

        var text = AmendmentReason(reason);

        base.AcquireLock(context, lockTimeout);
        var now = Clock.UtcNow;
        EndOpenAmendments(now);
        var amendment = new IncidentAmendment(Id, context.UserId, now, text);
        _amendments.Add(amendment);

        AddDomainEvent(new IncidentAmendmentStartedDomainEvent(Id, amendment.Id, context.UserId, text));
        return amendment;
    }

    /// <summary>
    /// A plain acquire (until PR 3c the only way the screens take the lock) is a new edit unless the user already holds
    /// the lock: it ends any amendment left open, so one whose lock lapsed is not revived under its old reason. Taking the
    /// lock again while holding it (a reload, "Modify again") stays in the open amendment.
    /// </summary>
    public override void AcquireLock(IModificationContext context, TimeSpan lockTimeout)
    {
        var heldAlready = LockedByUserId == context.UserId;
        base.AcquireLock(context, lockTimeout);
        if (!heldAlready)
            EndOpenAmendments(Clock.UtcNow);
    }

    /// <summary>
    /// Taking over the lock of an approved report ends its holder's amendment and opens one for the new holder, whose
    /// take-over reason is the amendment's: they gave it to edit the report.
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
        var amendment = new IncidentAmendment(Id, context.UserId, now, text);
        _amendments.Add(amendment);
        AddDomainEvent(new IncidentAmendmentStartedDomainEvent(Id, amendment.Id, context.UserId, text));
    }

    /// <summary>Releasing the lock ends the amendment the report was edited under.</summary>
    public override void ReleaseLock(IModificationContext context)
    {
        base.ReleaseLock(context);
        if (!IsLocked)
            EndOpenAmendments(Clock.UtcNow);
    }

    /// <summary>
    /// The save-time freeze calls this when a save by <paramref name="userId"/> changes what the approved report says:
    /// the amendment they hold open records its first change, which is what "changed after approval" reads. Nothing is
    /// refused here yet (PR 3c): a change without an open amendment is saved as before 1.1 and only the audit trail has it.
    /// </summary>
    public void NoteAmendmentChange(Guid userId) => OpenAmendmentOf(userId)?.NoteChange(Clock.UtcNow);

    private void EndOpenAmendments(DateTime nowUtc)
    {
        foreach (var open in _amendments.Where(a => !a.IsEnded))
            open.End(nowUtc);
    }

    private static string AmendmentReason(string? reason)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("incident.amendment.reason-required", "Say why you are changing this approved report.");
        if (text.Length > ReportReviewRules.MaxAmendmentReasonLength)
            Refuse("incident.amendment.reason-too-long",
                $"The reason can't be longer than {ReportReviewRules.MaxAmendmentReasonLength} characters.");
        return text;
    }
}
