using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.DomainEventHandlers;

public sealed class IncidentProjectionHandler :
    INotificationHandler<IncidentCreatedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Incident>>,
    INotificationHandler<IncidentSoftDeletedDomainEvent>,
    INotificationHandler<IncidentRestoredDomainEvent>,
    INotificationHandler<IncidentVoidedDomainEvent>,
    INotificationHandler<IncidentReopenedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Incident>>,
    INotificationHandler<LockReleasedDomainEvent<Incident>>,
    INotificationHandler<IncidentReviewSubmittedDomainEvent>,
    INotificationHandler<IncidentReviewWithdrawnDomainEvent>,
    INotificationHandler<IncidentReviewApprovedDomainEvent>,
    INotificationHandler<IncidentReviewReturnedDomainEvent>,
    INotificationHandler<IncidentAmendedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public IncidentProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task Handle(IncidentCreatedDomainEvent notification, CancellationToken cancellationToken)
    {
        // Idempotency: skip if already projected (handles outbox retry / double-dispatch)
        var exists = await _dbContext.IncidentReadModels
            .AnyAsync(i => i.Id == notification.IncidentId, cancellationToken);
        if (exists)
            return;

        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (incident is null)
            return;

        var readModel = IncidentReadModel.Create(
            id: incident.Id,
            recordNumber: incident.RecordNumber,
            jurisdictionId: incident.JurisdictionId,
            agencyId: incident.AgencyId,
            details: incident.Details,
            status: incident.Status,
            createdAtUtc: notification.OccurredOnUtc,
            createdBy: incident.CreatedBy);
        readModel.ApplyRecordedTime(incident.OccurredOnOffsetMinutes, incident.TimeZoneId);
        readModel.ApplyOwningUnit(incident.OwningUnitId);
        readModel.ApplyReviewStatus(incident.ReviewStatus);

        _dbContext.IncidentReadModels.Add(readModel);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(IncidentDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyDetailsChanged(notification.Details);
        readModel.ApplyOccurredOnChanged(notification.OccurredOn);
        // #134: a payload written before step 2 carries no zone. Its OccurredOn may differ from the one the offset
        // was taken for, so the offset is recomputed in the zone the read model holds (idempotent). A later payload
        // is copied as it is, even with no zone: the incident's own columns were cleared then, and the backfill
        // fills the incident and then copies it here.
        if (notification.CarriesRecordTime || notification.TimeZoneId is not null)
            readModel.ApplyRecordedTime(notification.OccurredOnOffsetMinutes, notification.TimeZoneId);
        else
            readModel.ApplyRecordedTime(ReplayedRecordTime.IncidentOffset(notification.OccurredOn, readModel.TimeZoneId), readModel.TimeZoneId);
        readModel.ApplyLocationChanged(notification.LocationId);
        readModel.ApplyModifiedAudit(notification.ModifiedBy, notification.OccurredOnUtc);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LifecycleStatusChangedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => await ApplyStatusChange(notification.AggregateId, notification.NewStatus.ToString(), cancellationToken);

    public async Task Handle(IncidentSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyDeleted();
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(IncidentRestoredDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyRestored();
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(IncidentReopenedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (readModel is null)
            return;

        // Idempotent: replaying the event writes the same values. The status itself is moved by
        // the LifecycleStatusChangedDomainEvent raised with it.
        readModel.ApplyReopened(notification.Reason, notification.OccurredOnUtc, notification.UserId);
        readModel.ApplyModifiedAudit(notification.UserId, notification.OccurredOnUtc);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(IncidentVoidedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

        if (readModel is null)
            return;

        // Idempotent: replaying the event writes the same values.
        readModel.ApplyVoided(notification.Reason, notification.OccurredOnUtc, notification.UserId);
        readModel.ApplyModifiedAudit(notification.UserId, notification.OccurredOnUtc);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ApplyStatusChange(Guid incidentId, string status, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == incidentId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyStatusChange(status);
        // Opening, closing and reopening also move the review state (roadmap 1.1).
        await CopyReviewStatusAsync(readModel, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    // Review events (roadmap 1.1) carry no state of their own: the read model copies the incident's current
    // review state, which makes replaying any of them idempotent.
    public Task Handle(IncidentReviewSubmittedDomainEvent notification, CancellationToken cancellationToken)
        => RefreshReviewStatusAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewWithdrawnDomainEvent notification, CancellationToken cancellationToken)
        => RefreshReviewStatusAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewApprovedDomainEvent notification, CancellationToken cancellationToken)
        => RefreshReviewStatusAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewReturnedDomainEvent notification, CancellationToken cancellationToken)
        => RefreshReviewStatusAsync(notification.IncidentId, cancellationToken);

    // An amendment under RequiresReapproval sends the report back for approval (1.1 PR 3c).
    public Task Handle(IncidentAmendedDomainEvent notification, CancellationToken cancellationToken)
        => RefreshReviewStatusAsync(notification.IncidentId, cancellationToken);

    private async Task RefreshReviewStatusAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == incidentId, cancellationToken);
        if (readModel is null)
            return;

        await CopyReviewStatusAsync(readModel, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task CopyReviewStatusAsync(IncidentReadModel readModel, CancellationToken cancellationToken)
    {
        var reviewStatus = await _dbContext.Incidents.AsNoTracking().IgnoreQueryFilters()
            .Where(i => i.Id == readModel.Id)
            .Select(i => i.ReviewStatus)
            .FirstOrDefaultAsync(cancellationToken);
        if (reviewStatus is not null)
            readModel.ApplyReviewStatus(reviewStatus);
    }

    public async Task Handle(LockAcquiredDomainEvent<Incident> notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.AggregateId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyLockAcquired(notification.UserId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockReleasedDomainEvent<Incident> notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentReadModels
            .FirstOrDefaultAsync(i => i.Id == notification.AggregateId, cancellationToken);

        if (readModel is null)
            return;

        readModel.ApplyLockReleased();
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
