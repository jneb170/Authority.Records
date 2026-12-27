using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.OwnRecords;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.RecentRecords;

// Recently opened records, roadmap 5.1. A row is the user's own: a type, an id and when, per user and agency. What a record is
// called, and whether it is listed at all, is asked of OwnRecordLabels each time, as for a pin: a record the user may not see is
// neither noted nor listed, and nothing here says why. A name merged into another is listed as the record that was kept.

/// <summary>
/// The records the signed-in user opened or used lately in the active agency, the latest first. Only those they may see now:
/// one that was deleted, restricted, sealed or put out of their scope drops out, without a word about it. Whose list and which
/// agency are the session's.
/// </summary>
/// <param name="Take">At most how many, counted after the records the user may not see are left out; all of them without it.</param>
/// <param name="IncludePinned">Whether to give the user's pinned records too, for the panel, which leads with them.</param>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMyRecentRecordsQuery(int? Take = null, bool IncludePinned = false) : IRequest<MyRecentRecordsDto>;

/// <summary>One record on the user's recent list.</summary>
/// <param name="RecordType">One of <see cref="PinnedRecordTypes"/>.</param>
/// <param name="Identifier">The record's number as the agency writes it, a name's "Last, First", a location's place or address, a vehicle's year, make and model.</param>
/// <param name="Detail">What tells it from others of its kind: a person's date of birth, a place's address or name, a vehicle's plate, an item's make and model. Null for a report.</param>
/// <param name="NameType">For a name, Person or Business; null otherwise.</param>
/// <param name="FullName">For a name, <paramref name="Identifier"/> with the middle name, as the name search writes it: what a form given the person calls them, and saves where it keeps a name.</param>
/// <param name="DateOfBirth">For a person, the date <paramref name="Detail"/> says in words: a form given the person asks what it asks of one chosen in its search, a new arrest a juvenile's answers.</param>
/// <param name="Status">The record's status where it has one.</param>
/// <param name="Pinned">Whether the user has pinned it too.</param>
/// <param name="LastAtUtc">When the user last opened or used it; null for a pinned record they did not open within the agency's days.</param>
public sealed record RecentRecordItemDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? Detail,
    string? NameType,
    string? FullName,
    DateTime? DateOfBirth,
    string? Status,
    bool Pinned,
    DateTime? LastAtUtc) : IAuditSubject
{
    // A case's number is its incident's, so a case is named by its id alone, as everywhere else in the audit trail.
    public AuditSubject GetAuditSubject() =>
        RecordType == PinnedRecordTypes.Case ? AuditSubject.ById(RecordType, RecordId) : new(RecordType, RecordId, RecordNumber);
}

/// <summary>The recent records the user may see, and the pinned ones where asked for; the audit row names exactly these.</summary>
/// <param name="PinnedItems">The user's pinned records, newest pin first, recent or not; empty where not asked for.</param>
/// <param name="KeptDays">How many days the agency keeps a record on the list.</param>
public sealed record MyRecentRecordsDto(
    IReadOnlyList<RecentRecordItemDto> Items, IReadOnlyList<RecentRecordItemDto> PinnedItems, int KeptDays) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Concat(PinnedItems).Select(i => i.GetAuditSubject()).Distinct();
}

/// <summary>
/// Notes that the user opened a record's page, or put the record into a form, so that it is at the top of their recent list. A
/// record they cannot see (or that does not exist) is refused as opening it is: "not found".
/// </summary>
/// <remarks>
/// Audited as a bookkeeping write, whose refusals alone make a row: opening the record has the row that says who read it, and a
/// second one for each page would say nothing more.
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record NoteRecentRecordCommand(string RecordType, Guid RecordId, RecentRecordAct Act) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>Takes a record off the user's recent list. Nothing happens when it is not on it, and it asks nothing about the record.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record RemoveRecentRecordCommand(string RecordType, Guid RecordId) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

/// <summary>Empties the user's recent list in the active agency, records they can no longer see included. Their pins stay.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record ClearMyRecentRecordsCommand : IRequest;

public sealed class GetMyRecentRecordsValidator : AbstractValidator<GetMyRecentRecordsQuery>
{
    public GetMyRecentRecordsValidator() =>
        RuleFor(q => q.Take).InclusiveBetween(1, RecentRecord.MaxPerType * PinnedRecordTypes.All.Count);
}

public sealed class NoteRecentRecordValidator : AbstractValidator<NoteRecentRecordCommand>
{
    public NoteRecentRecordValidator()
    {
        RecentRecordValidation.Rules(this, c => c.RecordType, c => c.RecordId);
        RuleFor(c => c.Act).IsInEnum();
    }
}

public sealed class RemoveRecentRecordValidator : AbstractValidator<RemoveRecentRecordCommand>
{
    public RemoveRecentRecordValidator() => RecentRecordValidation.Rules(this, c => c.RecordType, c => c.RecordId);
}

internal static class RecentRecordValidation
{
    public static void Rules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> type,
        System.Linq.Expressions.Expression<Func<T, Guid>> id)
    {
        validator.RuleFor(type).Must(t => t is not null && PinnedRecordTypes.All.Contains(t))
            .WithMessage("Choose a record type that has a page of its own.");
        validator.RuleFor(id).NotEmpty();
    }
}

/// <summary>The rows of one user in one agency: every read and write of the recent list starts here.</summary>
internal static class MyRecentRecords
{
    public static IQueryable<RecentRecord> Of(IApplicationDbContext db, Guid userId, Guid agencyId) =>
        db.RecentRecords.Where(r => r.UserId == userId && r.AgencyId == agencyId);
}

public sealed class GetMyRecentRecordsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, TimeProvider? clock = null)
    : IRequestHandler<GetMyRecentRecordsQuery, MyRecentRecordsDto>
{
    public async Task<MyRecentRecordsDto> Handle(GetMyRecentRecordsQuery request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var keptDays = (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).EffectiveInt(ConfigurationKeys.RecentRecordsDays);
        // No user, no list: never anyone else's.
        if (me == Guid.Empty)
            return new MyRecentRecordsDto([], [], keptDays);

        // The age is asked here too, not left to the daily cleanup: a setting made shorter holds at once.
        var since = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime.AddDays(-keptDays);
        var rows = await MyRecentRecords.Of(db, me, agencyId).AsNoTracking()
            .Where(r => r.LastAtUtc >= since)
            .Select(r => new { r.RecordType, r.RecordId, r.LastAtUtc })
            .ToListAsync(cancellationToken);

        // A name merged into another is the record that was kept; both on the list are one row, at the later time.
        var kept = await OwnRecordLabels.KeptNamesAsync(
            db, tenant, rows.Where(r => r.RecordType == PinnedRecordTypes.Name).Select(r => r.RecordId).ToList(), cancellationToken);
        var listed = rows
            .GroupBy(r => (r.RecordType, RecordId: kept.GetValueOrDefault(r.RecordId, r.RecordId)))
            .Select(g => (g.Key.RecordType, g.Key.RecordId, LastAtUtc: g.Max(r => r.LastAtUtc)))
            .OrderByDescending(r => r.LastAtUtc).ThenBy(r => r.RecordId)
            .ToList();

        var pins = await db.PinnedRecords.AsNoTracking()
            .Where(p => p.UserId == me && p.AgencyId == agencyId)
            .OrderByDescending(p => p.PinnedAtUtc).ThenBy(p => p.Id)
            .Select(p => new { p.RecordType, p.RecordId })
            .ToListAsync(cancellationToken);
        var pinned = pins.Select(p => p.RecordId).ToHashSet();

        var visible = new Dictionary<(string, Guid), OwnRecordLabels.Visible>();
        foreach (var group in listed.Select(r => (r.RecordType, r.RecordId))
                     .Concat(request.IncludePinned ? pins.Select(p => (p.RecordType, p.RecordId)) : [])
                     .Distinct()
                     .GroupBy(r => r.RecordType))
        {
            var found = await OwnRecordLabels.VisibleAsync(
                db, tenant, user, group.Key, group.Select(r => r.RecordId).ToList(), cancellationToken, details: true);
            foreach (var (id, row) in found)
                visible[(group.Key, id)] = row;
        }

        RecentRecordItemDto Item(string type, Guid id, OwnRecordLabels.Visible row, DateTime? lastAtUtc) => new(
            type, id, row.RecordNumber, row.Identifier, row.Detail(), row.NameType, row.FullName, row.DateOfBirth, row.Status, pinned.Contains(id), lastAtUtc);

        // Cut to the number asked for only after the records out of the user's sight are gone, so a short answer never says
        // that something was left out.
        var items = new List<RecentRecordItemDto>();
        foreach (var (type, id, lastAtUtc) in listed)
        {
            if (items.Count == request.Take)
                break;
            if (visible.TryGetValue((type, id), out var row))
                items.Add(Item(type, id, row, lastAtUtc));
        }

        var pinnedItems = new List<RecentRecordItemDto>();
        if (request.IncludePinned)
        {
            var lastAt = listed.ToDictionary(r => (r.RecordType, r.RecordId), r => r.LastAtUtc);
            foreach (var pin in pins)
                if (visible.TryGetValue((pin.RecordType, pin.RecordId), out var row))
                    pinnedItems.Add(Item(pin.RecordType, pin.RecordId, row, lastAt.TryGetValue((pin.RecordType, pin.RecordId), out var at) ? at : null));
        }
        return new MyRecentRecordsDto(items, pinnedItems, keptDays);
    }
}

public sealed class NoteRecentRecordHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, TimeProvider? clock = null) : IRequestHandler<NoteRecentRecordCommand>
{
    public async Task Handle(NoteRecentRecordCommand request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var recordId = request.RecordId;
        if (request.RecordType == PinnedRecordTypes.Name)
            recordId = (await OwnRecordLabels.KeptNamesAsync(db, tenant, [recordId], cancellationToken)).GetValueOrDefault(recordId, recordId);
        var found = await OwnRecordLabels.VisibleAsync(db, tenant, user, request.RecordType, [recordId], cancellationToken);
        if (me == Guid.Empty || !found.ContainsKey(recordId))
            throw new InvalidOperationException(OwnRecordLabels.NotFoundMessage(request.RecordType));

        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        if (await MoveToTopAsync())
            return;

        db.RecentRecords.Add(new RecentRecord(
            tenant.GetJurisdictionId(), agencyId, me, request.RecordType, recordId, request.Act, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same user opened it in another tab at the same moment: the row is there now. Anything else is a failure.
            if (!await MoveToTopAsync())
                throw;
            return;
        }

        // One more of this type: the oldest beyond the limit goes.
        await MyRecentRecords.Of(db, me, agencyId)
            .Where(r => r.RecordType == request.RecordType)
            .OrderByDescending(r => r.LastAtUtc).ThenBy(r => r.Id)
            .Skip(RecentRecord.MaxPerType)
            .ExecuteDeleteAsync(cancellationToken);

        // In the database, not on a loaded row: two pages opened at once must not fail one another.
        async Task<bool> MoveToTopAsync()
        {
            var row = MyRecentRecords.Of(db, me, agencyId).Where(r => r.RecordType == request.RecordType && r.RecordId == recordId);
            return (request.Act == RecentRecordAct.Used
                ? await row.ExecuteUpdateAsync(s => s.SetProperty(r => r.LastUsedAtUtc, now).SetProperty(r => r.LastAtUtc, now), cancellationToken)
                : await row.ExecuteUpdateAsync(s => s.SetProperty(r => r.LastOpenedAtUtc, now).SetProperty(r => r.LastAtUtc, now), cancellationToken)) > 0;
        }
    }
}

public sealed class RemoveRecentRecordHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<RemoveRecentRecordCommand>
{
    public async Task Handle(RemoveRecentRecordCommand request, CancellationToken cancellationToken)
    {
        var mine = MyRecentRecords.Of(db, tenant.GetUserId(), tenant.GetAgencyId()).Where(r => r.RecordType == request.RecordType);
        List<Guid> ids = [request.RecordId];
        if (request.RecordType == PinnedRecordTypes.Name)
        {
            // The list shows a merged name as the one that was kept, so taking that one off takes both.
            var kept = await OwnRecordLabels.KeptNamesAsync(
                db, tenant, await mine.Select(r => r.RecordId).ToListAsync(cancellationToken), cancellationToken);
            ids.AddRange(kept.Where(k => k.Value == request.RecordId).Select(k => k.Key));
        }
        await mine.Where(r => ids.Contains(r.RecordId)).ExecuteDeleteAsync(cancellationToken);
    }
}

public sealed class ClearMyRecentRecordsHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<ClearMyRecentRecordsCommand>
{
    public Task Handle(ClearMyRecentRecordsCommand request, CancellationToken cancellationToken) =>
        MyRecentRecords.Of(db, tenant.GetUserId(), tenant.GetAgencyId()).ExecuteDeleteAsync(cancellationToken);
}
