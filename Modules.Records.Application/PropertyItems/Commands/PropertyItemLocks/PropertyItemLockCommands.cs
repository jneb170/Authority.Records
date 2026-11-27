using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;

/// <summary>Acquires the edit lock on a property item, as for names and locations.</summary>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record AcquirePropertyItemLockCommand(Guid PropertyItemId) : IRequest;

/// <summary>Renews the edit lock the user holds.</summary>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Reference)]
public sealed record RenewPropertyItemLockCommand(Guid PropertyItemId) : IRequest;

/// <summary>Releases the edit lock the user holds.</summary>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record ReleasePropertyItemLockCommand(Guid PropertyItemId) : IRequest;

/// <summary>
/// Takes over the live lock another user holds, with a reason (issue #127). Who may take over is the
/// agency's <c>LockTakeoverRoles</c> setting, which the handler enforces through the checks every takeover shares
/// (<see cref="LockTakeover.EnsureAllowedAsync{T}"/>).
/// </summary>
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any: the takeover is refused as a
/// conflict when someone else holds the lock by then (1.25 PR 7).</param>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record TakeOverPropertyItemLockCommand(Guid PropertyItemId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest;

public sealed class TakeOverPropertyItemLockCommandValidator : AbstractValidator<TakeOverPropertyItemLockCommand>
{
    public TakeOverPropertyItemLockCommandValidator()
    {
        RuleFor(x => x.PropertyItemId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();

        RuleFor(x => x.ExpectedHolderUserId)
            .NotEqual(Guid.Empty).WithMessage("The expected holder must be a user, or left out.");
    }
}

public sealed class PropertyItemLockHandlers :
    IRequestHandler<AcquirePropertyItemLockCommand>,
    IRequestHandler<RenewPropertyItemLockCommand>,
    IRequestHandler<ReleasePropertyItemLockCommand>,
    IRequestHandler<TakeOverPropertyItemLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IUserLookupService _users;

    public PropertyItemLockHandlers(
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

    public async Task Handle(AcquirePropertyItemLockCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);
        var agencyId = _tenantProvider.GetAgencyId();
        var lockTimeout = await HolderTimeoutAsync(item, agencyId, cancellationToken);
        item.AcquireLock(_modificationContext, lockTimeout, agencyId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RenewPropertyItemLockCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);
        item.RenewLock(_modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ReleasePropertyItemLockCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);
        item.ReleaseLock(_modificationContext);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeOverPropertyItemLockCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);

        // The checks every takeover shares, so CanTakeOverRecordLockQuery's advice and this takeover agree: the
        // agency's takeover roles, the holder the caller was shown, the holder's agency for a live lock (the item is
        // shared), on the holder's agency's lock timeout.
        var grant = await LockTakeover.EnsureAllowedAsync(
            item, new LockTakeoverServices(_dbContext, _tenantProvider, _modificationContext, _currentUser, _users),
            request.ExpectedHolderUserId, cancellationToken);
        item.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout, grant.AgencyId);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }

    /// <summary>
    /// The item is shared by the jurisdiction's agencies, so whether a held lock is still live is
    /// judged by the holder's agency's timeout, as the lock cleanup does; otherwise an agency with a
    /// shorter timeout would treat another agency's live lock as expired and take it without a
    /// take-over. A free item takes the caller's agency's timeout.
    /// </summary>
    private Task<TimeSpan> HolderTimeoutAsync(PropertyItem item, Guid callerAgencyId, CancellationToken cancellationToken) =>
        LockTimeoutResolver.ResolveAsync(
            _dbContext,
            item.LockedByUserId is not null && item.LockedByAgencyId is { } holder ? holder : callerAgencyId,
            cancellationToken);
}
