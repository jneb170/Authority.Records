using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.OwnRecords;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Pins;

// Pinned (favourite) records, roadmap 5.5. A pin is the user's own bookmark: a type, an id and a time, per user and agency.
// Every read and write of a record below (not an unpin, which asks nothing about it) goes through OwnRecordLabels, which
// asks the question the record's own page asks, and more: a deleted, removed or merged-away record is not pinned or listed
// either. A record the user may not see is neither pinned nor listed, and nothing here says why.

/// <summary>
/// The signed-in user's pinned records in the active agency, newest pin first. Only the records the user may see now:
/// one that was deleted, restricted, made juvenile-only or put out of their scope drops out, without a word about why.
/// Takes nothing: whose pins and which agency are the session's. At most <see cref="PinnedRecord.MaxPerUser"/> rows.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMyPinsQuery : IRequest<MyPinsDto>;

/// <summary>One pinned record as the home page shows it: what it is, what to call it and where it stands.</summary>
/// <param name="RecordType">One of <see cref="PinnedRecordTypes"/>.</param>
/// <param name="Identifier">The record's number as the agency writes it, else "#" and its record number; a name's "Last, First"; a location's address.</param>
/// <param name="Status">The record's status where it has one (an incident's, an arrest's, a case's, a warrant's; a citation's Pending or Issued); null otherwise.</param>
public sealed record PinnedRecordItemDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? Status,
    DateTime PinnedAtUtc) : IAuditSubject
{
    // A case's number is its incident's, so a case is named by its id alone, as everywhere else in the audit trail.
    public AuditSubject GetAuditSubject() =>
        RecordType == PinnedRecordTypes.Case ? AuditSubject.ById(RecordType, RecordId) : new(RecordType, RecordId, RecordNumber);
}

/// <summary>The pinned records the user may see; the audit row names exactly these.</summary>
public sealed record MyPinsDto(IReadOnlyList<PinnedRecordItemDto> Items) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Select(i => i.GetAuditSubject());
}

/// <summary>
/// Whether the user has pinned a record, for the pin button on its page. A record the user cannot see is refused as opening it is.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record IsRecordPinnedQuery(string RecordType, Guid RecordId) : IRequest<RecordPinStatusDto>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed record RecordPinStatusDto(bool Pinned);

/// <summary>
/// Pins a record the user may see. A record they cannot see (or that does not exist) is refused as opening it is: "not
/// found". Pinning one already pinned changes nothing. Refused past <see cref="PinnedRecord.MaxPerUser"/> pins.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record PinRecordCommand(string RecordType, Guid RecordId) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>Removes the user's pin of a record. Nothing happens when there is none, and it asks nothing about the record.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record UnpinRecordCommand(string RecordType, Guid RecordId) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed class IsRecordPinnedValidator : AbstractValidator<IsRecordPinnedQuery>
{
    public IsRecordPinnedValidator() => PinValidation.Rules(this, c => c.RecordType, c => c.RecordId);
}

public sealed class PinRecordValidator : AbstractValidator<PinRecordCommand>
{
    public PinRecordValidator() => PinValidation.Rules(this, c => c.RecordType, c => c.RecordId);
}

public sealed class UnpinRecordValidator : AbstractValidator<UnpinRecordCommand>
{
    public UnpinRecordValidator() => PinValidation.Rules(this, c => c.RecordType, c => c.RecordId);
}

internal static class PinValidation
{
    public static void Rules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> type,
        System.Linq.Expressions.Expression<Func<T, Guid>> id)
    {
        validator.RuleFor(type).Must(t => t is not null && PinnedRecordTypes.All.Contains(t))
            .WithMessage("Choose a record type that can be pinned.");
        validator.RuleFor(id).NotEmpty();
    }
}

public sealed class GetMyPinsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user) : IRequestHandler<GetMyPinsQuery, MyPinsDto>
{
    public async Task<MyPinsDto> Handle(GetMyPinsQuery request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        // No user, no pins: never anyone else's.
        if (me == Guid.Empty)
            return new MyPinsDto([]);

        var agencyId = tenant.GetAgencyId();
        var pins = await db.PinnedRecords.AsNoTracking()
            .Where(p => p.UserId == me && p.AgencyId == agencyId)
            .OrderByDescending(p => p.PinnedAtUtc).ThenBy(p => p.Id)
            .Take(PinnedRecord.MaxPerUser)
            .ToListAsync(cancellationToken);

        var items = new List<PinnedRecordItemDto>();
        var visible = new Dictionary<(string, Guid), OwnRecordLabels.Visible>();
        foreach (var group in pins.GroupBy(p => p.RecordType))
        {
            var found = await OwnRecordLabels.VisibleAsync(db, tenant, user, group.Key, group.Select(p => p.RecordId).ToList(), cancellationToken);
            foreach (var (id, row) in found)
                visible[(group.Key, id)] = row;
        }

        foreach (var pin in pins)
            if (visible.TryGetValue((pin.RecordType, pin.RecordId), out var row))
                items.Add(new PinnedRecordItemDto(pin.RecordType, pin.RecordId, row.RecordNumber, row.Identifier, row.Status, pin.PinnedAtUtc));
        return new MyPinsDto(items);
    }
}

public sealed class IsRecordPinnedHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user) : IRequestHandler<IsRecordPinnedQuery, RecordPinStatusDto>
{
    public async Task<RecordPinStatusDto> Handle(IsRecordPinnedQuery request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        // Asked on a record's own page: a record the user cannot see (or that is not there) is refused as opening it is, so the
        // audit row says "not found" and not a successful view.
        var found = await OwnRecordLabels.VisibleAsync(db, tenant, user, request.RecordType, [request.RecordId], cancellationToken);
        if (me == Guid.Empty || !found.ContainsKey(request.RecordId))
            throw new InvalidOperationException(OwnRecordLabels.NotFoundMessage(request.RecordType));
        var pinned = await db.PinnedRecords.AsNoTracking().AnyAsync(
            p => p.UserId == me && p.AgencyId == agencyId && p.RecordType == request.RecordType && p.RecordId == request.RecordId,
            cancellationToken);
        return new RecordPinStatusDto(pinned);
    }
}

public sealed class PinRecordHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user) : IRequestHandler<PinRecordCommand>
{
    // A fresh read: the context that failed to save still holds the row it tried to add.
    private Task<bool> AlreadyPinnedAsync(Guid me, Guid agencyId, Guid recordId, CancellationToken cancellationToken) =>
        db.PinnedRecords.AsNoTracking().AnyAsync(p => p.UserId == me && p.AgencyId == agencyId && p.RecordId == recordId, cancellationToken);

    public async Task Handle(PinRecordCommand request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var found = await OwnRecordLabels.VisibleAsync(db, tenant, user, request.RecordType, [request.RecordId], cancellationToken);
        if (me == Guid.Empty || !found.ContainsKey(request.RecordId))
            throw new InvalidOperationException(OwnRecordLabels.NotFoundMessage(request.RecordType));

        var mine = await db.PinnedRecords.Where(p => p.UserId == me && p.AgencyId == agencyId).ToListAsync(cancellationToken);
        if (mine.Any(p => p.RecordId == request.RecordId))
            return;

        if (mine.Count >= PinnedRecord.MaxPerUser)
        {
            // Pins of records the user can no longer see are theirs to nothing: they take no place from a new pin, and the
            // user cannot see them to remove them. Dropping them says nothing about any record.
            foreach (var group in mine.GroupBy(p => p.RecordType))
            {
                var stillVisible = await OwnRecordLabels.VisibleAsync(db, tenant, user, group.Key, group.Select(p => p.RecordId).ToList(), cancellationToken);
                foreach (var gone in group.Where(p => !stillVisible.ContainsKey(p.RecordId)))
                {
                    db.PinnedRecords.Remove(gone);
                    mine.Remove(gone);
                }
            }

            if (mine.Count >= PinnedRecord.MaxPerUser)
                throw new InvalidOperationException($"You can pin up to {PinnedRecord.MaxPerUser} records. Unpin one first.");
        }

        db.PinnedRecords.Add(new PinnedRecord(
            tenant.GetJurisdictionId(), agencyId, me, request.RecordType, request.RecordId, DateTime.UtcNow));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same user pinned it from another tab at the same moment: it is pinned, as asked. Anything else is a failure.
            if (!await AlreadyPinnedAsync(me, agencyId, request.RecordId, cancellationToken))
                throw;
        }
    }
}

public sealed class UnpinRecordHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<UnpinRecordCommand>
{
    public async Task Handle(UnpinRecordCommand request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var pins = await db.PinnedRecords
            .Where(p => p.UserId == me && p.AgencyId == agencyId && p.RecordType == request.RecordType && p.RecordId == request.RecordId)
            .ToListAsync(cancellationToken);
        if (pins.Count == 0)
            return;
        db.PinnedRecords.RemoveRange(pins);
        await db.SaveChangesAsync(cancellationToken);
    }
}
