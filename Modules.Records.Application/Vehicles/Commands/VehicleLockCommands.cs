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
/// agency's <c>LockTakeoverRoles</c> setting, which the handler enforces through the checks every takeover shares
/// (<see cref="LockTakeover.EnsureAllowedAsync{T}"/>), so <c>CanTakeOverRecordLockQuery</c>'s advice and the takeover agree.
/// </summary>
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any: the takeover is refused as a
/// conflict when someone else holds the lock by then (1.25 PR 7).</param>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record TakeOverVehicleLockCommand(Guid VehicleId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest;

public sealed class TakeOverVehicleLockCommandValidator : AbstractValidator<TakeOverVehicleLockCommand>
{
    public TakeOverVehicleLockCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
        RuleFor(x => x.ExpectedHolderUserId)
            .NotEqual(Guid.Empty).WithMessage("The expected holder must be a user, or left out.");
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
    private readonly IUserLookupService _users;

    public VehicleLockHandlers(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        IUserLookupService users)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        _users = users;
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
        // Before the lookup, as every take-over handler asks it, so a role without records.read learns nothing of the vehicle.
        LockTakeover.EnsureMayTakeOver(_currentUser);
        var item = await VehicleRules.FindAsync(_dbContext, _tenantProvider, request.VehicleId, cancellationToken);

        // The checks every takeover shares: records.read, the agency's takeover roles, the holder the caller was shown,
        // the holder's agency for a live lock (the vehicle is shared), on the holder's agency's lock timeout.
        var grant = await LockTakeover.EnsureAllowedAsync(
            item, new LockTakeoverServices(_dbContext, _tenantProvider, _modificationContext, _currentUser, _users),
            request.ExpectedHolderUserId, cancellationToken);
        item.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout, grant.AgencyId);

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
