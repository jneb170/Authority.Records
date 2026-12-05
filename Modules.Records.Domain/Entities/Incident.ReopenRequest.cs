using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// Reopen on request (roadmap 1.1 PR 8, "Reopen on request" in Documents/specs/1.1-report-approval.md). Someone who wrote a
// closed report and may not reopen reports asks for it to be reopened, with a reason; someone who may reopen reports
// approves it, which reopens the report with that reason, or declines it with a reason of their own. The one-step reopen
// (Reopen) stays, and ends a request still waiting.
public sealed partial class Incident
{
    private readonly List<IncidentReopenRequest> _reopenRequests = [];

    /// <summary>Every request to reopen the report, oldest first.</summary>
    public IReadOnlyList<IncidentReopenRequest> ReopenRequests => _reopenRequests.AsReadOnly();

    /// <summary>The request waiting for a decision, if any. There is at most one.</summary>
    public IncidentReopenRequest? PendingReopenRequest => _reopenRequests.FirstOrDefault(r => r.IsPending);

    /// <summary>
    /// Asks for the closed report to be reopened. Only one of its writers asks (its creator or someone who changed it,
    /// <paramref name="contributors"/> being everyone who ever did), and not someone who may reopen reports
    /// (<paramref name="mayReopenReports"/>, the handler's answer from the user's permissions), who reopens it instead.
    /// One request waits at a time. A request changes nothing the report says.
    /// </summary>
    public IncidentReopenRequest RequestReopen(
        IModificationContext context, IReadOnlyCollection<Guid> contributors, string reason, bool mayReopenReports = false)
    {
        EnsureReopenable();
        if (mayReopenReports)
            Refuse("incident.reopen-request.can-reopen", "You can reopen this report yourself. Reopen it with your reason.");
        if (PendingReopenRequest is not null)
            Refuse("incident.reopen-request.pending", "A request to reopen this report is already waiting for a decision.");
        if (!WritersOf(contributors).Contains(context.UserId))
            Refuse("incident.reopen-request.not-author", "Only someone who wrote or changed this report can ask for it to be reopened.");

        var text = ReopenRequestText(reason, "incident.reopen-request.reason-required", "Say why the report should be reopened.",
            "incident.reopen-request.reason-too-long");

        var request = new IncidentReopenRequest(Id, context.UserId, Clock.UtcNow, text);
        _reopenRequests.Add(request);
        AddDomainEvent(new IncidentReopenRequestedDomainEvent(Id, request.Id, context.UserId, text));
        return request;
    }

    /// <summary>Takes back the pending request <paramref name="requestId"/>. Only its requester may; a decider declines it.</summary>
    public void WithdrawReopenRequest(Guid requestId, IModificationContext context)
    {
        var pending = RequirePendingReopenRequest(requestId);
        if (context.UserId != pending.RequestedByUserId)
            Refuse("incident.reopen-request.withdraw-denied", "Only the person who asked can withdraw the request. Someone who may reopen reports declines it instead.");

        pending.Decide(ReopenRequestOutcomes.Withdrawn, context.UserId, Clock.UtcNow, declineReason: null);
        AddDomainEvent(new IncidentReopenRequestWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.RequestedByUserId, OnVoid: false, OnReopen: false));
    }

    /// <summary>
    /// Approves the pending request <paramref name="requestId"/>: the report is reopened (<see cref="Reopen"/>, with its
    /// rules) by the approver, with the request's reason. Never by the person who asked.
    /// </summary>
    public void ApproveReopenRequest(Guid requestId, IModificationContext context, TimeSpan lockTimeout, bool approvalRequired)
    {
        var pending = RequirePendingReopenRequest(requestId);
        EnsureNotOwnReopenRequest(pending, context);
        Reopen(pending.Reason, context, lockTimeout, approvalRequired, approving: pending);
    }

    /// <summary>Declines the pending request <paramref name="requestId"/> with a reason; the report stays as it is. Never by the person who asked.</summary>
    public void DeclineReopenRequest(Guid requestId, IModificationContext context, string reason)
    {
        var pending = RequirePendingReopenRequest(requestId);
        EnsureNotOwnReopenRequest(pending, context);
        var text = ReopenRequestText(reason, "incident.reopen-request.decline-reason-required", "Say why the report stays closed.",
            "incident.reopen-request.decline-reason-too-long");

        pending.Decide(ReopenRequestOutcomes.Declined, context.UserId, Clock.UtcNow, text);
        AddDomainEvent(new IncidentReopenRequestDeclinedDomainEvent(Id, pending.Id, context.UserId, pending.RequestedByUserId));
    }

    /// <summary>The report is reopened, by whatever route: a request still waiting ends with it (<see cref="Reopen"/>).</summary>
    private void EndPendingReopenRequestOnReopen(IModificationContext context, IncidentReopenRequest? approving)
    {
        if (PendingReopenRequest is not { } pending)
            return;

        // Reopened by the person who asked (they gained the permission meanwhile): their request is spent, not approved.
        if (pending.RequestedByUserId == context.UserId)
        {
            pending.Decide(ReopenRequestOutcomes.Withdrawn, context.UserId, Clock.UtcNow, declineReason: null);
            AddDomainEvent(new IncidentReopenRequestWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.RequestedByUserId, OnVoid: false, OnReopen: true));
            return;
        }

        pending.Decide(ReopenRequestOutcomes.Approved, context.UserId, Clock.UtcNow, declineReason: null);
        AddDomainEvent(new IncidentReopenRequestApprovedDomainEvent(Id, pending.Id, context.UserId, pending.RequestedByUserId,
            ReopenedDirectly: !ReferenceEquals(pending, approving)));
    }

    /// <summary>Voiding is a supervisory act: it ends a waiting request rather than waiting for one, as it ends a pending review.</summary>
    private void WithdrawPendingReopenRequestOnVoid(IModificationContext context)
    {
        if (PendingReopenRequest is not { } pending)
            return;

        pending.Decide(ReopenRequestOutcomes.Withdrawn, context.UserId, Clock.UtcNow, declineReason: null);
        AddDomainEvent(new IncidentReopenRequestWithdrawnDomainEvent(Id, pending.Id, context.UserId, pending.RequestedByUserId, OnVoid: true, OnReopen: false));
    }

    /// <summary>An archived report is final and its request could no longer be decided: the request is decided first.</summary>
    private void EnsureNoPendingReopenRequest(string action)
    {
        if (PendingReopenRequest is not null)
            Refuse("incident.reopen-request.pending", $"A request to reopen this report is waiting for a decision, so it can't be {action}. Approve or decline it first.");
    }

    /// <summary>What a reopen needs of the report itself: not deleted, and closed (an archived report is final).</summary>
    private void EnsureReopenable()
    {
        if (IsDeleted)
            Refuse("incident.reopen.deleted", "Deleted incidents can't be reopened.");
        if (Status != RecordStatus.Closed)
        {
            Refuse("incident.reopen.not-closed",
                Status == RecordStatus.Archived
                    ? "Archived incidents are final and can't be reopened."
                    : "Only closed incidents can be reopened.");
        }
    }

    private IncidentReopenRequest RequirePendingReopenRequest(Guid requestId)
    {
        var pending = PendingReopenRequest;
        if (pending is null)
            Refuse("incident.reopen-request.not-pending", "No request to reopen this report is waiting for a decision.");
        if (pending!.Id != requestId)
            Refuse("incident.reopen-request.stale", "That request has been decided or withdrawn since you opened the report. Reload it to see the current one.");
        return pending;
    }

    private static void EnsureNotOwnReopenRequest(IncidentReopenRequest pending, IModificationContext context)
    {
        if (pending.RequestedByUserId == context.UserId)
            Refuse("incident.reopen-request.own", "You asked for this report to be reopened, so someone else decides. You can withdraw the request.");
    }

    private static string ReopenRequestText(string? reason, string requiredCode, string requiredMessage, string tooLongCode)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse(requiredCode, requiredMessage);
        if (text.Length > ReopenRequestOutcomes.MaxReasonLength)
            Refuse(tooLongCode, $"The reason can't be longer than {ReopenRequestOutcomes.MaxReasonLength} characters.");
        return text;
    }
}
