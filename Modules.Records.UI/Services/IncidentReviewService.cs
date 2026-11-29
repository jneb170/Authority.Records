using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;

namespace Modules.Records.UI.Services;

/// <summary>
/// Supervisor review of incident reports (roadmap 1.1) for the Blazor pages: thin over the same MediatR requests the
/// <c>/api/v1</c> review routes send, so the permissions, author rules, freeze and locks are theirs.
/// </summary>
public interface IIncidentReviewService
{
    Task<IncidentReviewDto> GetAsync(Guid incidentId);

    /// <summary>Submits the report; <paramref name="approveNow"/> approves it in the same step where the review allows it.</summary>
    Task SubmitAsync(Guid incidentId, bool approveNow);

    Task WithdrawAsync(Guid incidentId, Guid reviewId);

    Task ApproveAsync(Guid incidentId, Guid reviewId, string? note);

    Task ReturnAsync(Guid incidentId, Guid reviewId, string comments);

    /// <summary>Takes the approved report for editing: its lock and an amendment with the reason (1.1 PR 3).</summary>
    Task StartAmendmentAsync(Guid incidentId, string reason);

    Task<PagedResult<ReviewQueueItemDto>> GetAwaitingAsync(int pageNumber = 1, int pageSize = 10);

    Task<PagedResult<ReviewQueueItemDto>> GetReturnedToMeAsync(int pageNumber = 1, int pageSize = 10);

    // Supplement review (1.1 PR 6), keyed by the supplement's narrative on the incident.
    Task<SupplementReviewDto> GetSupplementAsync(Guid incidentId, Guid narrativeId);

    Task SubmitSupplementAsync(Guid incidentId, Guid narrativeId);

    Task WithdrawSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId);

    Task ApproveSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId, string? note);

    Task ReturnSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId, string comments);

    Task<PagedResult<SupplementQueueItemDto>> GetSupplementsAwaitingAsync(int pageNumber = 1, int pageSize = 10);
}

public sealed class IncidentReviewService(ISender sender) : IIncidentReviewService
{
    public Task<IncidentReviewDto> GetAsync(Guid incidentId) => sender.Send(new GetIncidentReviewQuery(incidentId));

    public Task SubmitAsync(Guid incidentId, bool approveNow) => sender.Send(new SubmitIncidentForReviewCommand(incidentId, approveNow));

    public Task WithdrawAsync(Guid incidentId, Guid reviewId) => sender.Send(new WithdrawIncidentReviewCommand(incidentId, reviewId));

    public Task ApproveAsync(Guid incidentId, Guid reviewId, string? note) =>
        sender.Send(new ApproveIncidentReportCommand(incidentId, reviewId, note));

    public Task ReturnAsync(Guid incidentId, Guid reviewId, string comments) =>
        sender.Send(new ReturnIncidentReportCommand(incidentId, reviewId, comments));

    public Task StartAmendmentAsync(Guid incidentId, string reason) =>
        sender.Send(new StartIncidentAmendmentCommand(incidentId, reason));

    public Task<PagedResult<ReviewQueueItemDto>> GetAwaitingAsync(int pageNumber = 1, int pageSize = 10) =>
        sender.Send(new GetReportsAwaitingReviewQuery(pageNumber, pageSize));

    public Task<PagedResult<ReviewQueueItemDto>> GetReturnedToMeAsync(int pageNumber = 1, int pageSize = 10) =>
        sender.Send(new GetReportsReturnedToMeQuery(pageNumber, pageSize));

    public Task<SupplementReviewDto> GetSupplementAsync(Guid incidentId, Guid narrativeId) =>
        sender.Send(new GetSupplementReviewQuery(incidentId, narrativeId));

    public Task SubmitSupplementAsync(Guid incidentId, Guid narrativeId) =>
        sender.Send(new SubmitSupplementForReviewCommand(incidentId, narrativeId));

    public Task WithdrawSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId) =>
        sender.Send(new WithdrawSupplementReviewCommand(incidentId, narrativeId, reviewId));

    public Task ApproveSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId, string? note) =>
        sender.Send(new ApproveSupplementCommand(incidentId, narrativeId, reviewId, note));

    public Task ReturnSupplementAsync(Guid incidentId, Guid narrativeId, Guid reviewId, string comments) =>
        sender.Send(new ReturnSupplementCommand(incidentId, narrativeId, reviewId, comments));

    public Task<PagedResult<SupplementQueueItemDto>> GetSupplementsAwaitingAsync(int pageNumber = 1, int pageSize = 10) =>
        sender.Send(new GetSupplementsAwaitingReviewQuery(pageNumber, pageSize));
}
