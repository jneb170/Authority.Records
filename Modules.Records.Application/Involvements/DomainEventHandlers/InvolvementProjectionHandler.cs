using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Involvements.DomainEventHandlers;

/// <summary>
/// Projects involvements of every index into <see cref="InvolvementReadModel"/>. Each event
/// refreshes the row from the involvement as it is now, rather than applying the event's
/// payload, so a replayed or out-of-order event (the outbox redelivers what was already
/// dispatched in-process) can never resurrect an unlinked involvement or undo a later change.
/// </summary>
public sealed class InvolvementProjectionHandler :
    INotificationHandler<InvolvementLinkedDomainEvent>,
    INotificationHandler<InvolvementUpdatedDomainEvent>,
    INotificationHandler<InvolvementUnlinkedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public InvolvementProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(InvolvementLinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    public Task Handle(InvolvementUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    public Task Handle(InvolvementUnlinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    private async Task RefreshAsync(string indexType, Guid involvementId, CancellationToken cancellationToken)
    {
        // The agency filter stays on: in-process the user wrote this involvement in their own
        // agency, and the outbox processor runs without a user, which is unscoped.
        InvolvementLink? involvement = indexType switch
        {
            MasterIndexTypes.Name => await _dbContext.NameInvolvements
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken),
            MasterIndexTypes.Location => await _dbContext.LocationInvolvements
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken),
            MasterIndexTypes.Property => await _dbContext.PropertyInvolvements
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken),
            _ => null
        };

        var readModel = await _dbContext.InvolvementReadModels
            .FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken);

        if (involvement is null || involvement.IsDeleted)
        {
            if (readModel is null)
                return;

            _dbContext.InvolvementReadModels.Remove(readModel);
        }
        else if (readModel is null)
        {
            _dbContext.InvolvementReadModels.Add(ToReadModel(involvement));
        }
        else
        {
            readModel.ApplyUpdated(involvement.RoleId, involvement.InvolvedOn, involvement.SequenceNumber);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    internal static InvolvementReadModel ToReadModel(InvolvementLink involvement) =>
        InvolvementReadModel.Create(
            involvement.Id,
            involvement.JurisdictionId,
            involvement.AgencyId,
            involvement.IndexType,
            involvement.IndexEntryId,
            involvement.OwnerType,
            involvement.OwnerId,
            involvement.RoleId,
            involvement.InvolvedOn,
            involvement.SequenceNumber,
            involvement.LinkedAtUtc,
            involvement.LinkedByUserId);
}
