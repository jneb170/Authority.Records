using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants.Commands;

public sealed class CreateWarrantHandler : IRequestHandler<CreateWarrantCommand, CreateWarrantResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public CreateWarrantHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<CreateWarrantResult> Handle(CreateWarrantCommand request, CancellationToken cancellationToken)
    {
        var agencyId = _tenant.GetAgencyId();
        var agency = await WarrantAgency.ReadAsync(_db, agencyId, cancellationToken);
        var details = await WarrantRules.ResolveAsync(_db, _tenant, agency, request.Details, existing: null, cancellationToken);

        var warrant = new WarrantFactory().Create(
            _tenant.GetJurisdictionId(), agencyId, details, agency.Today(DateTime.UtcNow), _tenant.GetUserId());
        await WarrantRules.RefreshJuvenileAsync(_db, warrant, cancellationToken);

        _db.Warrants.Add(warrant);
        await _db.SaveChangesAsync(cancellationToken);

        return new CreateWarrantResult(warrant.Id, warrant.RecordNumber, await WarrantRules.AdvisoriesAsync(_db, warrant, cancellationToken));
    }
}

public sealed class UpdateWarrantHandler : IRequestHandler<UpdateWarrantCommand, IReadOnlyList<WarrantAdvisoryDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly IModificationContext _modification;

    public UpdateWarrantHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    {
        _db = db;
        _tenant = tenant;
        _modification = modification;
    }

    public async Task<IReadOnlyList<WarrantAdvisoryDto>> Handle(UpdateWarrantCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        warrant.EnsureVersion(request.ExpectedVersion, "warrant");
        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var details = await WarrantRules.ResolveAsync(_db, _tenant, agency, request.Details, warrant, cancellationToken);

        warrant.Update(details, _modification, agency.Today(DateTime.UtcNow));
        await WarrantRules.RefreshJuvenileAsync(_db, warrant, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        return await WarrantRules.AdvisoriesAsync(_db, warrant, cancellationToken);
    }
}

public sealed class LinkWarrantRecordsHandler : IRequestHandler<LinkWarrantRecordsCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly IModificationContext _modification;

    public LinkWarrantRecordsHandler(IApplicationDbContext db, IModificationContext modification)
    {
        _db = db;
        _modification = modification;
    }

    public async Task Handle(LinkWarrantRecordsCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var access = _db.Access;

        // D14: a link to a type the caller cannot read is kept as it is, so it can be neither cleared nor replaced from
        // a view that does not show it; a record named must be one the caller can read.
        var incidentId = access.CanReadIncidents ? request.IncidentId : warrant.IncidentId;
        var citationId = access.CanReadCitations ? request.CitationId : warrant.CitationId;
        var caseId = access.CanReadCases ? request.CaseId : warrant.CaseId;
        if (!access.CanReadIncidents && request.IncidentId is not null && request.IncidentId != warrant.IncidentId)
            throw new InvalidOperationException("Incident not found.");
        if (!access.CanReadCitations && request.CitationId is not null && request.CitationId != warrant.CitationId)
            throw new InvalidOperationException("Citation not found.");
        if (!access.CanReadCases && request.CaseId is not null && request.CaseId != warrant.CaseId)
            throw new InvalidOperationException("Case not found.");

        await WarrantRules.EnsureLinkableAsync(_db,
            incidentId != warrant.IncidentId ? incidentId : null,
            citationId != warrant.CitationId ? citationId : null,
            caseId != warrant.CaseId ? caseId : null,
            cancellationToken);

        if (warrant.LinkRecords(incidentId, citationId, caseId, _modification))
            await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SealWarrantHandlers : IRequestHandler<SealWarrantCommand>, IRequestHandler<UnsealWarrantCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _user;
    private readonly IModificationContext _modification;

    public SealWarrantHandlers(IApplicationDbContext db, ICurrentUserContext user, IModificationContext modification)
    {
        _db = db;
        _user = user;
        _modification = modification;
    }

    public async Task Handle(SealWarrantCommand request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsurePermission(_user, Permissions.WarrantWrite);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        // D21: an unsealed warrant superseded by this one would then tell every reader a later warrant exists that they
        // cannot see. The caller holds warrant.confidential, so naming the reason tells them nothing new.
        var supersedesUnsealed = await _db.Warrants.AsNoTracking()
            .AnyAsync(w => !w.IsSealed && w.Id != warrant.Id && w.StatusEntries.Any(e =>
                e.Kind == WarrantStatusKind.Superseded && e.SupersededByWarrantId == warrant.Id && e.WithdrawnAtUtc == null),
                cancellationToken);
        if (supersedesUnsealed && !warrant.IsSealed)
            throw new DomainException("warrant.seal.supersedes-unsealed",
                "This warrant supersedes a warrant that is not sealed. Seal that warrant first.");
        warrant.Seal(request.Reason, _modification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(UnsealWarrantCommand request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsurePermission(_user, Permissions.WarrantWrite);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        // The same rule from the other side: unsealed while the warrant that supersedes it stays sealed, it would show
        // every reader a later warrant they cannot see.
        if (warrant.IsSealed && warrant.StandingClosing() is { Kind: WarrantStatusKind.Superseded, SupersededByWarrantId: { } laterId }
            && await _db.Warrants.AsNoTracking().AnyAsync(w => w.Id == laterId && w.IsSealed, cancellationToken))
            throw new DomainException("warrant.unseal.superseded-by-sealed",
                "The warrant that supersedes this one is sealed. Unseal that warrant first.");
        warrant.Unseal(_modification);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SoftDeleteWarrantHandler : IRequestHandler<SoftDeleteWarrantCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public SoftDeleteWarrantHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task Handle(SoftDeleteWarrantCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        // Not while someone else has it open: their save would follow a record that is gone.
        var timeout = await LockTimeoutResolver.ResolveAsync(_db, warrant.AgencyId, cancellationToken);
        if (warrant.IsLockedByAnother(_tenant.GetUserId(), timeout))
            throw new DomainException("record.locked", "This warrant is being edited by another user. Try again when it is released.");
        // Named by another warrant as the one that supersedes it (D5), it has a history too: deleted, the earlier warrant
        // would read "superseded" by nothing. The refusal is the history refusal word for word, so it names no other
        // warrant (which may be sealed).
        if (await _db.Warrants.AsNoTracking().AnyAsync(w => w.Id != warrant.Id && w.StatusEntries.Any(e =>
                e.Kind == WarrantStatusKind.Superseded && e.SupersededByWarrantId == warrant.Id && e.WithdrawnAtUtc == null),
                cancellationToken))
            throw new DomainException("warrant.delete.not-allowed",
                "This warrant has a history, so it cannot be deleted. Close it as cancelled (entered in error) instead.");

        warrant.SoftDelete(_tenant.GetUserId(), request.Reason);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RestoreWarrantHandler : IRequestHandler<RestoreWarrantCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public RestoreWarrantHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task Handle(RestoreWarrantCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken, includeDeleted: true);
        // D27: a warrant never comes back on a name that has since been deleted, where no name surface would show it.
        if (warrant.IsDeleted
            && await Names.Merging.ActiveNames.FindAsync(_db, warrant.SubjectNameId, warrant.JurisdictionId, cancellationToken) is null)
            throw new DomainException("warrant.restore.subject-deleted",
                "The wanted person's name record has been deleted, so this warrant cannot be restored. Restore the name first.");
        warrant.Restore(_tenant.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// The edit lock on a warrant's facts (D26): one agency's record, under that agency's lock timeout. Only a writer takes
/// it; what happens to the warrant (service, a recall, a validation) is recorded without it.
/// </summary>
public sealed class WarrantLockHandlers :
    IRequestHandler<AcquireWarrantLockCommand>,
    IRequestHandler<RenewWarrantLockCommand>,
    IRequestHandler<ReleaseWarrantLockCommand>,
    IRequestHandler<TakeOverWarrantLockCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly IModificationContext _modification;
    private readonly ICurrentUserContext _user;
    private readonly IUserLookupService _users;

    public WarrantLockHandlers(
        IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification, ICurrentUserContext user, IUserLookupService users)
    {
        _db = db;
        _tenant = tenant;
        _modification = modification;
        _user = user;
        _users = users;
    }

    public async Task Handle(AcquireWarrantLockCommand request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsurePermission(_user, Permissions.WarrantWrite);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        var timeout = await LockTimeoutResolver.ResolveAsync(_db, warrant.AgencyId, cancellationToken);
        warrant.AcquireLock(_modification, timeout);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RenewWarrantLockCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        warrant.RenewLock(_modification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ReleaseWarrantLockCommand request, CancellationToken cancellationToken)
    {
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        warrant.ReleaseLock(_modification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeOverWarrantLockCommand request, CancellationToken cancellationToken)
    {
        // Before the lookup, so a role without records.read learns nothing of the warrant (#342).
        LockTakeover.EnsureMayTakeOver(_user);
        var warrant = await WarrantRules.FindAsync(_db, request.WarrantId, cancellationToken);
        // Every check CanTakeOverRecordLockQuery asks too, so the lock refusal's advice and the takeover agree, and the
        // holder the caller was shown (1.25 PR 7): a takeover offered for one holder never takes the lock from another.
        var grant = await LockTakeover.EnsureAllowedAsync(
            warrant, new LockTakeoverServices(_db, _tenant, _modification, _user, _users), request.ExpectedHolderUserId, cancellationToken);
        warrant.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);
        await LockTakeover.SaveAsync(_db, cancellationToken);
    }
}
