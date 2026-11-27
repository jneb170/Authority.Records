using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentActions;

/// <summary>
/// The incident's lifecycle actions the caller may take now, each with the refusal its command would give (1.25 PR 10).
/// Each transition is asked of its own command's handler (<see cref="TransitionChecks"/>), so a screen is never offered
/// what the server then refuses. The review actions are <see cref="GetIncidentReviewQuery"/>'s.
/// </summary>
/// <remarks>
/// Audited as reference data, as the record's lock state is: it says what may be done, from the record's status, its
/// lock and the caller's permissions, and carries none of its contents. The record's read is audited by its own query.
/// </remarks>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.Reference)]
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
    RecordActionDto Return);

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
        // As the incident's own read finds it: visible to the caller, and still found once deleted.
        var incident = await db.Incidents.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .WhereVisibleTo(db.Access)
            .Where(i => i.Id == request.IncidentId)
            .Select(i => new { i.Status, i.IsDeleted })
            .FirstOrDefaultAsync(cancellationToken);
        if (incident is null)
            return null;

        var id = request.IncidentId;
        Task<RecordActionDto> Check<TRequest>(TRequest command) where TRequest : IRequest =>
            TransitionChecks.CheckAsync(services, currentUser, command, cancellationToken);

        if (incident.IsDeleted)
        {
            var deleted = RecordActionDto.No(RecordActionDto.DeletedCode, "This incident is deleted. Restore it first.");
            return new IncidentActionsDto(id, deleted, deleted, deleted, deleted, deleted,
                Delete: RecordActionDto.No(RecordActionDto.NoChangeCode, "This incident is already deleted."),
                Restore: await Check(new RestoreIncidentCommand(id)),
                deleted, deleted, deleted, deleted);
        }

        // A transition to where the incident already is goes through and changes nothing: not one to offer.
        RecordActionDto Already(string state) => RecordActionDto.No(RecordActionDto.NoChangeCode, $"This incident is already {state}.");

        var open = incident.Status == RecordStatus.Open ? Already("open") : await Check(new OpenIncidentCommand(id));
        var close = incident.Status == RecordStatus.Closed ? Already("closed") : await Check(new CloseIncidentCommand(id));
        var archive = await Check(new ArchiveIncidentCommand(id));
        var @void = incident.Status == RecordStatus.Voided ? Already("void") : await Check(new VoidIncidentCommand(id, TransitionChecks.PlaceholderReason));
        var reopen = await Check(new ReopenIncidentCommand(id, TransitionChecks.PlaceholderReason));
        var delete = await Check(new SoftDeleteIncidentCommand(id));
        var restore = RecordActionDto.No(RecordActionDto.NoChangeCode, "This incident isn't deleted.");

        var review = await ReviewActionsAsync(id, cancellationToken);
        return new IncidentActionsDto(id, open, close, archive, @void, reopen, delete, restore,
            review.Submit, review.Withdraw, review.Approve, review.Return);
    }

    /// <summary>
    /// The review's own answer (roadmap 1.1, the Approval track's), asked of its handler directly: it needs
    /// <c>incident.read</c>, as this query does, and is not another view of the incident to audit. Its refusals carry reasons and no codes, so they are given as <c>refused</c>.
    /// </summary>
    private async Task<(RecordActionDto Submit, RecordActionDto Withdraw, RecordActionDto Approve, RecordActionDto Return)> ReviewActionsAsync(
        Guid id, CancellationToken cancellationToken)
    {
        var handler = services.GetRequiredService<IRequestHandler<GetIncidentReviewQuery, IncidentReviewDto>>();
        var actions = (await handler.Handle(new GetIncidentReviewQuery(id), cancellationToken)).Actions;

        static RecordActionDto From(bool allowed, string? reason, string otherwise) =>
            allowed ? RecordActionDto.Yes : RecordActionDto.No("refused", reason ?? otherwise);

        return (
            From(actions.CanSubmit, actions.CannotSubmitReason, "This report can't be submitted for review."),
            From(actions.CanWithdraw, null, "You can't withdraw this report from review."),
            From(actions.CanApprove, actions.CannotApproveReason, "You can't approve this report."),
            From(actions.CanReturn, actions.CannotReturnReason, "You can't return this report."));
    }
}
