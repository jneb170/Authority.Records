using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentActions;

/// <summary>
/// The incident's lifecycle actions the caller may take now, each with the refusal its command would give (1.25 PR 10).
/// Each action, the review's (roadmap 1.1) included, is asked of its own command's handler (<see cref="TransitionChecks"/>),
/// so a screen is never offered what the server then refuses.
/// </summary>
/// <remarks>
/// Audited as a view of the incident, as its readiness, review and lock reads are: the answer tells where the record
/// stands (deleted, voided, closed, awaiting review, locked by someone) and the refusals can quote what it still lacks.
/// A screen's repeated reads coalesce in the audit like its other views. The checks inside write nothing: asking is not
/// an attempt, and the command still writes its own row when it is sent.
/// </remarks>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentActionsQuery(Guid IncidentId) : IRequest<IncidentActionsDto?>;

/// <summary>What the caller may do with the incident now (1.25 PR 10). See <see cref="RecordActionDto"/>.</summary>
public sealed record IncidentActionsDto(
    Guid IncidentId,
    RecordActionDto Open,
    RecordActionDto Close,
    RecordActionDto Archive,
    RecordActionDto Void,
    RecordActionDto Reopen,
    RecordActionDto Delete,
    RecordActionDto Restore,
    RecordActionDto Submit,
    RecordActionDto Withdraw,
    RecordActionDto Approve,
    RecordActionDto Return,
    // Reopen on request (roadmap 1.1 PR 8), asked for the request waiting now if there is one.
    RecordActionDto RequestReopen,
    RecordActionDto WithdrawReopenRequest,
    RecordActionDto ApproveReopenRequest,
    RecordActionDto DeclineReopenRequest,
    // Correct incident number (the owner's ruling of 14 December 2026): the report's state, lock and the permission, whatever
    // number is typed; the number itself is checked when it is sent.
    RecordActionDto CorrectNumber,
    // Write a supplement (post-MVP item 3): the report opened and not archived or void, and the agency's choice of who writes
    // supplements admits the caller (POST /incidents/{id}/narratives with asSupplement). Its text is the caller's to type.
    RecordActionDto WriteSupplement);

public sealed class GetIncidentActionsQueryValidator : AbstractValidator<GetIncidentActionsQuery>
{
    public GetIncidentActionsQueryValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class GetIncidentActionsHandler(
    IApplicationDbContext db,
    ICurrentUserContext currentUser,
    IServiceProvider services)
    : IRequestHandler<GetIncidentActionsQuery, IncidentActionsDto?>
{
    public async Task<IncidentActionsDto?> Handle(GetIncidentActionsQuery request, CancellationToken cancellationToken)
    {
        // As the incident's own read finds it: visible to the caller. A deleted incident is there only for a caller who
        // may see deleted incidents (roadmap 1.3, D30: incident.delete beside incident.read), who alone may restore it;
        // for anyone else its actions are not found, as the incident is on every other route.
        var incident = await db.Incidents.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken);
        if (incident is null)
            return null;

        var id = request.IncidentId;
        Task<RecordActionDto> Check<TRequest>(TRequest command) where TRequest : IRequest =>
            TransitionChecks.CheckAsync(services, currentUser, command, cancellationToken);

        // A deleted incident's commands do not find it: only its restore is asked, of a caller who may see it.
        if (incident.IsDeleted)
        {
            var deleted = RecordActionDto.No(RecordActionDto.DeletedCode, "This incident is deleted. Restore it first.");
            return new IncidentActionsDto(id, deleted, deleted, deleted, deleted, deleted, deleted,
                Restore: await Check(new RestoreIncidentCommand(id)),
                deleted, deleted, deleted, deleted, deleted, deleted, deleted, deleted, CorrectNumber: deleted, WriteSupplement: deleted);
        }

        // A command that would go through but leave the incident where it is (closing a closed report) is not one to
        // offer. Asked first, so a refusal (the lock, a pending review, the permission) is still the command's own.
        static RecordActionDto Unless(bool already, string state, RecordActionDto answer) =>
            answer.Allowed && already ? RecordActionDto.No(RecordActionDto.NoChangeCode, $"This incident is {state}.") : answer;

        var status = incident.Status;
        var pendingReview = incident.PendingReview?.Id ?? Guid.Empty;
        var pendingReopen = incident.PendingReopenRequest?.Id ?? Guid.Empty;
        return new IncidentActionsDto(
            id,
            Open: Unless(status == RecordStatus.Open, "already open", await Check(new OpenIncidentCommand(id))),
            Close: Unless(status == RecordStatus.Closed, "already closed", await Check(new CloseIncidentCommand(id))),
            Archive: await Check(new ArchiveIncidentCommand(id)),
            Void: Unless(status == RecordStatus.Voided, "already void", await Check(new VoidIncidentCommand(id, TransitionChecks.PlaceholderReason))),
            Reopen: await Check(new ReopenIncidentCommand(id, TransitionChecks.PlaceholderReason)),
            Delete: await Check(new SoftDeleteIncidentCommand(id)),
            Restore: Unless(true, "not deleted", await Check(new RestoreIncidentCommand(id))),
            // The review's commands (roadmap 1.1), asked the same way, for the review waiting now if there is one.
            Submit: await TransitionChecks.CheckAsync<SubmitIncidentForReviewCommand, Guid>(
                services, currentUser, new SubmitIncidentForReviewCommand(id), cancellationToken),
            Withdraw: await Check(new WithdrawIncidentReviewCommand(id, pendingReview)),
            Approve: await Check(new ApproveIncidentReportCommand(id, pendingReview)),
            Return: await Check(new ReturnIncidentReportCommand(id, pendingReview, TransitionChecks.PlaceholderReason)),
            RequestReopen: await TransitionChecks.CheckAsync<RequestIncidentReopenCommand, Guid>(
                services, currentUser, new RequestIncidentReopenCommand(id, TransitionChecks.PlaceholderReason), cancellationToken),
            WithdrawReopenRequest: await Check(new WithdrawIncidentReopenRequestCommand(id, pendingReopen)),
            ApproveReopenRequest: await Check(new ApproveIncidentReopenRequestCommand(id, pendingReopen)),
            DeclineReopenRequest: await Check(new DeclineIncidentReopenRequestCommand(id, pendingReopen, TransitionChecks.PlaceholderReason)),
            CorrectNumber: await Check(new CorrectIncidentNumberCommand(id, string.Empty, TransitionChecks.PlaceholderReason)),
            WriteSupplement: await TransitionChecks.CheckSupplementAsync(services, currentUser, id, cancellationToken));
    }
}
