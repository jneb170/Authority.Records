using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>Acquires the edit lock on a vehicle, as for names, locations and property.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record AcquireVehicleLockCommand(Guid VehicleId) : IRequest;

/// <summary>Renews the edit lock the user holds.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Reference)]
public sealed record RenewVehicleLockCommand(Guid VehicleId) : IRequest;

/// <summary>Releases the edit lock the user holds.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record ReleaseVehicleLockCommand(Guid VehicleId) : IRequest;

/// <summary>
/// Takes over the live lock another user holds, with a reason (issue #127). Who may take over is the
/// agency's <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record TakeOverVehicleLockCommand(Guid VehicleId, string Reason) : IRequest;

public sealed class TakeOverVehicleLockCommandValidator : AbstractValidator<TakeOverVehicleLockCommand>
{
    public TakeOverVehicleLockCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}

public sealed class VehicleLockHandlers :
    IRequestHandler<AcquireVehicleLockCommand>,
    IRequestHandler<RenewVehicleLockCommand>,
    IRequestHandler<ReleaseVehicleLockCommand>,
    IRequestHandler<TakeOverVehicleLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public VehicleLockHandlers(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public async Task Handle(AcquireVehicleLockCommand request, CancellationToken cancellationToken)
    {
        var item = await VehicleRules.FindAsync(_dbContext, _tenantProvider, request.VehicleId, cancellationToken);
        var agencyId = _tenantProvider.GetAgencyId();
        var lockTimeout = await HolderTimeoutAsync(item, agencyId, cancellationToken);
        item.AcquireLock(_modificationContext, lockTimeout, agencyId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RenewVehicleLockCommand request, CancellationToken cancellationToken)
    {
        var item = await VehicleRules.FindAsync(_dbContext, _tenantProvider, request.VehicleId, cancellationToken);
        item.RenewLock(_modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ReleaseVehicleLockCommand request, CancellationToken cancellationToken)
    {
        var item = await VehicleRules.FindAsync(_dbContext, _tenantProvider, request.VehicleId, cancellationToken);
        item.ReleaseLock(_modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeOverVehicleLockCommand request, CancellationToken cancellationToken)
    {
        var item = await VehicleRules.FindAsync(_dbContext, _tenantProvider, request.VehicleId, cancellationToken);
        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        var lockTimeout = await HolderTimeoutAsync(item, agencyId, cancellationToken);
        if (item.IsLockActive(lockTimeout))
            LockTakeover.EnsureHolderInAgency(item.LockedByAgencyId, agencyId);
        item.TakeOverLock(context, request.Reason, lockTimeout, agencyId);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }

    /// <summary>
    /// The vehicle is shared by the jurisdiction's agencies, so whether a held lock is still live is
    /// judged by the holder's agency's timeout, as the lock cleanup does; otherwise an agency with a
    /// shorter timeout would treat another agency's live lock as expired and take it without a
    /// take-over. A free vehicle takes the caller's agency's timeout.
    /// </summary>
    private Task<TimeSpan> HolderTimeoutAsync(Vehicle item, Guid callerAgencyId, CancellationToken cancellationToken) =>
        LockTimeoutResolver.ResolveAsync(
            _dbContext,
            item.LockedByUserId is not null && item.LockedByAgencyId is { } holder ? holder : callerAgencyId,
            cancellationToken);
}
