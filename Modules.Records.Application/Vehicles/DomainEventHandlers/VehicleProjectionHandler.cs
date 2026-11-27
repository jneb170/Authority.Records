using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="VehicleReadModel"/> in step with <see cref="Vehicle"/> (roadmap 1.9). Every event copies the
/// aggregate as it is now, so the handler is idempotent and a replayed event cannot resurrect a deleted vehicle or
/// roll a correction back. A deleted vehicle has no row; restoring it writes the row again.
/// </summary>
public sealed class VehicleProjectionHandler :
    INotificationHandler<VehicleCreatedDomainEvent>,
    INotificationHandler<VehicleDetailsUpdatedDomainEvent>,
    INotificationHandler<VehicleSoftDeletedDomainEvent>,
    INotificationHandler<VehicleRestoredDomainEvent>,
    INotificationHandler<VehiclePlateRecordedDomainEvent>,
    INotificationHandler<VehiclePlateEndedDomainEvent>,
    INotificationHandler<VehiclePlateRemovedDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Vehicle>>,
    INotificationHandler<LockReleasedDomainEvent<Vehicle>>,
    INotificationHandler<LockOverriddenDomainEvent<Vehicle>>
{
    private readonly IApplicationDbContext _dbContext;

    public VehicleProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(VehicleCreatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehicleDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehicleSoftDeletedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehicleRestoredDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehiclePlateRecordedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehiclePlateEndedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(VehiclePlateRemovedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.VehicleId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Vehicle> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Vehicle> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Vehicle> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    private async Task RefreshAsync(Guid vehicleId, CancellationToken cancellationToken)
    {
        // Filters off: the row follows the aggregate whatever the reader's agency, and a deleted vehicle must be
        // seen to remove its row.
        var vehicle = await _dbContext.Vehicles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(v => v.Plates)
            .FirstOrDefaultAsync(v => v.Id == vehicleId, cancellationToken);
        var readModel = await _dbContext.VehicleReadModels
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.Id == vehicleId, cancellationToken);

        if (vehicle is null || vehicle.IsDeleted)
        {
            if (readModel is null)
                return;
            _dbContext.VehicleReadModels.Remove(readModel);
        }
        else if (readModel is null)
        {
            _dbContext.VehicleReadModels.Add(VehicleReadModel.From(vehicle));
        }
        else
        {
            readModel.Refresh(vehicle);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
