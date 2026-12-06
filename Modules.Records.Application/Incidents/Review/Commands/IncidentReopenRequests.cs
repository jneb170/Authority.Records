using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Incidents.Review.Commands;

// Reopen on request (roadmap 1.1 PR 8, "Reopen on request" in Documents/specs/1.1-report-approval.md). Someone who wrote a
// closed report and may not reopen reports asks for it to be reopened; a holder of incident.reopen approves, which reopens
// it with the request's reason, or declines with a reason. The one-step reopen (ReopenIncidentCommand) stays.

/// <summary>
/// Asks for a closed incident report to be reopened, with the reason (1.1 PR 8). Only one of the report's writers (its
/// creator or someone who changed it) asks, and only someone who can't reopen reports: a holder of
/// <c>incident.reopen</c> reopens it instead (<c>incident.reopen-request.can-reopen</c>). Returns the request's id.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RequestIncidentReopenCommand(
    Guid IncidentId,
    // Typed by the user. A refused request's audit entry keeps it with SSN- and phone-shaped runs tokenized; once made,
    // the request's own audit entry carries the reason, as a reopen's carries its own.
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>Takes back the pending request <paramref name="RequestId"/> (1.1 PR 8). Only the person who asked; the aggregate enforces that.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record WithdrawIncidentReopenRequestCommand(Guid IncidentId, Guid RequestId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>
/// Approves the pending request <paramref name="RequestId"/> (1.1 PR 8): the report is reopened by the approver with the
/// request's reason, under the one-step reopen's rules (closed, not deleted, nobody else editing it). Not by the requester.
/// </summary>
[RequiresPermission(Permissions.IncidentReopen)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ApproveIncidentReopenRequestCommand(Guid IncidentId, Guid RequestId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>Declines the pending request <paramref name="RequestId"/> with a reason for the requester (1.1 PR 8). Not by the requester.</summary>
[RequiresPermission(Permissions.IncidentReopen)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record DeclineIncidentReopenRequestCommand(
    Guid IncidentId,
    Guid RequestId,
    // Typed by the user, and kept on the request only (shown to the requester and deciders), as return comments are.
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class RequestIncidentReopenValidator : AbstractValidator<RequestIncidentReopenCommand>
{
    public RequestIncidentReopenValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why the report should be reopened.")
            .Must(r => r is null || r.Trim().Length <= ReopenRequestOutcomes.MaxReasonLength)
                .WithMessage($"The reason can't be longer than {ReopenRequestOutcomes.MaxReasonLength} characters.");
    }
}

public sealed class WithdrawIncidentReopenRequestValidator : AbstractValidator<WithdrawIncidentReopenRequestCommand>
{
    public WithdrawIncidentReopenRequestValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty();
    }
}

public sealed class ApproveIncidentReopenRequestValidator : AbstractValidator<ApproveIncidentReopenRequestCommand>
{
    public ApproveIncidentReopenRequestValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty();
    }
}

public sealed class DeclineIncidentReopenRequestValidator : AbstractValidator<DeclineIncidentReopenRequestCommand>
{
    public DeclineIncidentReopenRequestValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why the report stays closed.")
            .Must(r => r is null || r.Trim().Length <= ReopenRequestOutcomes.MaxReasonLength)
                .WithMessage($"The reason can't be longer than {ReopenRequestOutcomes.MaxReasonLength} characters.");
    }
}

public sealed class RequestIncidentReopenHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser)
    : IRequestHandler<RequestIncidentReopenCommand, Guid>, ITransitionCheck<RequestIncidentReopenCommand>
{
    public Task<Guid> Handle(RequestIncidentReopenCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the request on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<RequestIncidentReopenCommand>.CheckAsync(RequestIncidentReopenCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task<Guid> RunAsync(RequestIncidentReopenCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var everyone = await IncidentReviewSupport.GetAllContributorsAsync(db, incident, cancellationToken);
        // Someone who may reopen reports does: a request is for those who can't. The aggregate refuses it after its own
        // checks of the report (closed, not deleted), in the order the review read gives its reasons.
        // One whose incident.reopen does not reach this report (roadmap 1.3, PR 5) asks, as one without it does.
        var mayReopen = await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.IncidentReopen, RecordTarget.Incident(incident.Id), cancellationToken);
        var reopenRequest = incident.RequestReopen(modificationContext, everyone, request.Reason, mayReopenReports: mayReopen);
        if (!save)
            return reopenRequest.Id;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two writers asked at the same moment: the filtered unique index on the waiting request refused the second,
            // which is answered as the aggregate answers a request made while one waits.
            if (await db.Incidents.AsNoTracking()
                    .Where(i => i.Id == incident.Id)
                    .AnyAsync(i => i.ReopenRequests.Any(r => r.Outcome == ReopenRequestOutcomes.Pending && r.Id != reopenRequest.Id), cancellationToken))
                throw new DomainException("incident.reopen-request.pending", "A request to reopen this report is already waiting for a decision.", ex);
            throw;
        }
        return reopenRequest.Id;
    }
}

public sealed class WithdrawIncidentReopenRequestHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<WithdrawIncidentReopenRequestCommand>, ITransitionCheck<WithdrawIncidentReopenRequestCommand>
{
    public Task Handle(WithdrawIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the withdrawal on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<WithdrawIncidentReopenRequestCommand>.CheckAsync(WithdrawIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(WithdrawIncidentReopenRequestCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        incident.WithdrawReopenRequest(request.RequestId, modificationContext);
        if (save)
            await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ApproveIncidentReopenRequestHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<ApproveIncidentReopenRequestCommand>, ITransitionCheck<ApproveIncidentReopenRequestCommand>
{
    public Task Handle(ApproveIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the approval on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<ApproveIncidentReopenRequestCommand>.CheckAsync(ApproveIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(ApproveIncidentReopenRequestCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken);
        // As the one-step reopen: where incident reports need approval, the reopened report is approved again before it closes.
        var review = await IncidentReviewSupport.GetPolicyAsync(db, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);
        incident.ApproveReopenRequest(request.RequestId, modificationContext, lockTimeout, review.ApprovalRequired);
        if (save)
            await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class DeclineIncidentReopenRequestHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<DeclineIncidentReopenRequestCommand>, ITransitionCheck<DeclineIncidentReopenRequestCommand>
{
    public Task Handle(DeclineIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the decline on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<DeclineIncidentReopenRequestCommand>.CheckAsync(DeclineIncidentReopenRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(DeclineIncidentReopenRequestCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        incident.DeclineReopenRequest(request.RequestId, modificationContext, request.Reason);
        if (save)
            await db.SaveChangesAsync(cancellationToken);
    }
}
