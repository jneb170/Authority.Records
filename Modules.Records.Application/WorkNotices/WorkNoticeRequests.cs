using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.OwnRecords;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.WorkNotices;

// The home page's notifications, roadmap 4.4. WorkNoticeHandler writes them; these read and clear the signed-in user's own. A notice
// says only what its record's own page would tell the same user now: the number is read through OwnRecordLabels each time, and a notice
// about a record they may not see (deleted, restricted, sealed, out of their scope) is left out, uncounted and unexplained.

/// <summary>The signed-in user's notifications in the active agency, the latest first. Whose they are and which agency are the session's.</summary>
/// <param name="Take">At most how many, counted after those the user may not see are left out; all of them without it.</param>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMyNoticesQuery(int? Take = null) : IRequest<MyNoticesDto>;

/// <summary>Something that happened to the user's work.</summary>
/// <param name="Kind">One of <see cref="WorkNoticeKinds"/>: the screen has the words.</param>
/// <param name="RecordType">One of <see cref="WorkNoticeRecordTypes"/>.</param>
/// <param name="RecordNumber">The record's number; 0 for an interface connection, which has none.</param>
/// <param name="Identifier">The record's number as the agency writes it; an interface connection's name.</param>
/// <param name="ByName">
/// Who did it, as the record's own page names them; null where it names nobody (who returned a field contact) or the account has no
/// name. For a task the user was given it is who the case says gave it.
/// </param>
/// <param name="DueOn">When the task a notice tells of is due, as the task says now.</param>
public sealed record WorkNoticeDto(
    Guid Id,
    string Kind,
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? ByName,
    DateOnly? DueOn,
    DateTime HappenedAtUtc) : IAuditSubject
{
    // A case's number is its incident's, so a case is named by its id alone, as everywhere else in the audit trail. A connection has no number.
    public AuditSubject GetAuditSubject() =>
        RecordType is PinnedRecordTypes.Case or WorkNoticeRecordTypes.InterfaceConnection
            ? AuditSubject.ById(RecordType, RecordId)
            : new(RecordType, RecordId, RecordNumber);
}

/// <param name="TotalCount">How many the user could read, <paramref name="Items"/> among them.</param>
/// <param name="KeptDays">How many days the agency keeps one that is not cleared.</param>
public sealed record MyNoticesDto(IReadOnlyList<WorkNoticeDto> Items, int TotalCount, int KeptDays) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Select(i => i.GetAuditSubject()).Distinct();
}

/// <summary>
/// Clears the user's notifications in the active agency, or one of them. Nothing happens when it is gone already, and it asks nothing
/// about the records.
/// </summary>
/// <param name="UpToUtc">
/// When the newest one the user was looking at happened: one that came, or changed, since then stays.
/// </param>
/// <param name="NoticeId">The one to clear; all of them without it.</param>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Change)]
public sealed record ClearMyNoticesCommand(DateTime UpToUtc, Guid? NoticeId = null) : IRequest;

public sealed class GetMyNoticesValidator : AbstractValidator<GetMyNoticesQuery>
{
    public GetMyNoticesValidator() => RuleFor(q => q.Take).InclusiveBetween(1, WorkNotice.MaxPerUser);
}

public sealed class ClearMyNoticesValidator : AbstractValidator<ClearMyNoticesCommand>
{
    public ClearMyNoticesValidator()
    {
        RuleFor(c => c.UpToUtc).NotEmpty();
        RuleFor(c => c.NoticeId).NotEqual(Guid.Empty);
    }
}

/// <summary>The rows of one user in one agency that they have not cleared: both requests start here.</summary>
internal static class MyNotices
{
    public static IQueryable<WorkNotice> Of(IApplicationDbContext db, Guid userId, Guid agencyId) =>
        db.WorkNotices.Where(n => n.UserId == userId && n.AgencyId == agencyId && n.ClearedAtUtc == null);
}

public sealed class GetMyNoticesHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, TimeProvider? clock = null)
    : IRequestHandler<GetMyNoticesQuery, MyNoticesDto>
{
    public async Task<MyNoticesDto> Handle(GetMyNoticesQuery request, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var agencyId = tenant.GetAgencyId();
        var keptDays = (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).EffectiveInt(ConfigurationKeys.WorkNoticeDays);
        // No user, no list: never anyone else's.
        if (me == Guid.Empty)
            return new MyNoticesDto([], 0, keptDays);

        // The age is asked here too, not left to the daily cleanup: a setting made shorter holds at once.
        var since = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime.AddDays(-keptDays);
        var rows = await MyNotices.Of(db, me, agencyId).AsNoTracking()
            .Where(n => n.HappenedAtUtc >= since)
            .OrderByDescending(n => n.HappenedAtUtc).ThenBy(n => n.Id)
            .ToListAsync(cancellationToken);

        var records = new Dictionary<Guid, OwnRecordLabels.Visible>();
        foreach (var group in rows.GroupBy(n => n.RecordType))
            foreach (var (id, record) in await VisibleAsync(group.Key, group.Select(n => n.RecordId).Distinct().ToList(), cancellationToken))
                records[id] = record;
        var supplements = await SupplementsAsync(rows, cancellationToken);
        var tasks = await TasksAsync(rows, me, cancellationToken);

        // Counted and cut only after what is out of the user's sight is gone, so the answer never says that something was left out.
        var told = rows.Where(n => records.ContainsKey(n.RecordId) && n.Kind switch
        {
            WorkNoticeKinds.SupplementReturned or WorkNoticeKinds.SupplementApproved or WorkNoticeKinds.SupplementBackForReview =>
                supplements.Contains(n.AboutId),
            WorkNoticeKinds.TaskAssigned or WorkNoticeKinds.TaskDone => tasks.ContainsKey(n.AboutId),
            _ => true,
        }).ToList();
        var shown = told.Take(request.Take ?? told.Count).ToList();
        // Whoever the record's page names for it. A returned contact keeps no reviewer, and a task handed on still names who gave it.
        Guid? By(WorkNotice n) => n switch
        {
            { RecordType: RestrictableRecordTypes.FieldContact or WorkNoticeRecordTypes.InterfaceConnection } => null,
            { Kind: WorkNoticeKinds.TaskAssigned } => tasks[n.AboutId].By is var giver && giver != me ? giver : null,
            _ => n.ByUserId,
        };
        var names = await users.GetNamesInJurisdictionAsync(
            shown.Select(By).OfType<Guid>().Distinct().ToList(), tenant.GetJurisdictionId(), cancellationToken);

        return new MyNoticesDto(
            [.. shown.Select(n => new WorkNoticeDto(
                n.Id, n.Kind, n.RecordType, n.RecordId, records[n.RecordId].RecordNumber, records[n.RecordId].Identifier,
                By(n) is { } by ? names.GetValueOrDefault(by) : null,
                n.Kind == WorkNoticeKinds.TaskAssigned ? tasks[n.AboutId].DueOn : null, n.HappenedAtUtc))],
            told.Count, keptDays);
    }

    private async Task<Dictionary<Guid, OwnRecordLabels.Visible>> VisibleAsync(
        string recordType, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (recordType == WorkNoticeRecordTypes.InterfaceConnection)
            return await StoppedConnectionsAsync(ids, cancellationToken);
        if (recordType != RestrictableRecordTypes.FieldContact)
            return await OwnRecordLabels.VisibleAsync(db, tenant, user, recordType, ids, cancellationToken);
        // A field contact has no pin, so OwnRecordLabels does not know it: read as its own list reads it.
        var jurisdictionId = tenant.GetJurisdictionId();
        return (await db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(c => c.JurisdictionId == jurisdictionId && !c.IsDeleted && ids.Contains(c.Id))
                .Select(c => new { c.Id, c.RecordNumber }).ToListAsync(cancellationToken))
            .ToDictionary(c => c.Id, c => new OwnRecordLabels.Visible(c.RecordNumber, $"#{c.RecordNumber}", null));
    }

    /// <summary>
    /// The connections whose automatic acceptance is still stopped (roadmap 1G.0 PR 23, A18), by name, for a reader who may open a
    /// connection's page and start its acceptance again now. A stop somebody answered, a retired connection and a reader who lost either
    /// permission since leave nothing.
    /// </summary>
    private async Task<Dictionary<Guid, OwnRecordLabels.Visible>> StoppedConnectionsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (!user.HasPermission(Permissions.InterfaceRead) || !user.HasPermission(Permissions.InterfaceActivate))
            return [];
        var agencyId = tenant.GetAgencyId();
        return (await db.InterfaceConnections.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && ids.Contains(c.Id) && c.Status != InterfaceConnectionStatus.Retired
                            && (c.AcceptanceStoppedUtc != null || c.AcceptanceStopReason != null))
                .Select(c => new { c.Id, c.Name }).ToListAsync(cancellationToken))
            .ToDictionary(c => c.Id, c => new OwnRecordLabels.Visible(0, c.Name, null));
    }

    /// <summary>The supplements told of that are still on their report.</summary>
    private async Task<HashSet<Guid>> SupplementsAsync(List<WorkNotice> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Where(n => n.RecordType == PinnedRecordTypes.Incident && n.AboutId != n.RecordId).Select(n => n.AboutId).ToList();
        return ids.Count == 0
            ? []
            : (await db.NarrativeLinks.AsNoTracking()
                .Where(l => ids.Contains(l.Id) && db.Narratives.Any(n => n.Id == l.NarrativeId))
                .Select(l => l.Id).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>
    /// The tasks told of that still are as told, open and the user's, or done: each with the day it is due and who gave it.
    /// </summary>
    private async Task<Dictionary<Guid, (DateOnly DueOn, Guid By)>> TasksAsync(List<WorkNotice> rows, Guid me, CancellationToken cancellationToken)
    {
        var ids = rows.Where(n => n.Kind is WorkNoticeKinds.TaskAssigned or WorkNoticeKinds.TaskDone).Select(n => n.AboutId).ToList();
        return ids.Count == 0
            ? []
            : (await db.CaseTasks.AsNoTracking()
                .Where(t => ids.Contains(t.Id) && (t.Status == CaseTaskStatus.Done || (t.Status == CaseTaskStatus.Open && t.AssigneeUserId == me)))
                .Select(t => new { t.Id, t.DueOn, t.AssignedByUserId }).ToListAsync(cancellationToken))
            .ToDictionary(t => t.Id, t => (t.DueOn, t.AssignedByUserId));
    }
}

public sealed class ClearMyNoticesHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<ClearMyNoticesCommand>
{
    public Task Handle(ClearMyNoticesCommand request, CancellationToken cancellationToken)
    {
        // The row stays, cleared, until its days are over: an event delivered twice must not bring it back.
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return MyNotices.Of(db, tenant.GetUserId(), tenant.GetAgencyId())
            .Where(n => n.HappenedAtUtc <= request.UpToUtc && (request.NoticeId == null || n.Id == request.NoticeId))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ClearedAtUtc, now), cancellationToken);
    }
}
