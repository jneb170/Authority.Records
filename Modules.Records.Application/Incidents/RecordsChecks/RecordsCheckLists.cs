using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.RecordsChecks;

/// <summary>The two lists of Records' check (post-MVP item 14, decision 9).</summary>
public static class RecordsCheckLists
{
    /// <summary>Approved reports Records has not checked as they stand, and nobody is changing right now.</summary>
    public const string ToCheck = "ToCheck";

    /// <summary>Reports Records sent back that nobody has changed or answered yet.</summary>
    public const string WithOfficer = "WithOfficer";

    public static readonly IReadOnlyList<string> All = [ToCheck, WithOfficer];
}

/// <summary>Why a report stands in "To check".</summary>
public static class RecordsCheckDueReasons
{
    /// <summary>Approved, and Records has not looked at it yet.</summary>
    public const string New = "New";

    /// <summary>Something changed on it since Records last looked.</summary>
    public const string Changed = "Changed";

    /// <summary>Records sent it back and the officer answered.</summary>
    public const string Answered = "Answered";
}

/// <summary>One report in a list of Records' check.</summary>
/// <param name="OfficerName">Its reporting officer, or whoever made it where it names none.</param>
/// <param name="DueReason">For a report to check, one of <see cref="RecordsCheckDueReasons"/>; null in the other lists.</param>
/// <param name="LastOutcome">The latest step on it (<c>RecordsCheckOutcomes</c>), if any, with who, when and the note.</param>
/// <param name="CannotCheckReason">Why the reader may not check this one themselves (decision 7); null when they may, and in the officer's own list.</param>
public sealed record RecordsCheckListItemDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    string Description,
    DateTime? OccurredOn,
    Guid? OwningUnitId,
    string? UnitName,
    Guid? OfficerUserId,
    string? OfficerName,
    DateTime ApprovedAtUtc,
    string? DueReason,
    string? LastOutcome,
    string? LastAnswer,
    string? LastAnswerLabel,
    Guid? LastByUserId,
    string? LastByName,
    DateTime? LastAtUtc,
    string? LastNote,
    string? CannotCheckReason) : IAuditSubject
{
    /// <summary>The report, for the audit row of the list that showed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}

/// <summary>A page of one of the lists, with how many reports stand in each.</summary>
/// <param name="On">The agency has Records check approved reports. False: the list is empty and the counts are 0.</param>
/// <param name="ToCheckCount">Reports to check that the reader may see, under the same filters.</param>
/// <param name="WithOfficerCount">Reports with the officer that the reader may see, under the same filters.</param>
/// <param name="Officers">
/// The officers of the reports in this list under its other filters, by name, for the list's officer filter: each is
/// the officer of a report the list shows the reader. Empty in the officer's own list.
/// </param>
public sealed record RecordsCheckListDto(
    IReadOnlyList<RecordsCheckListItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    bool On,
    int ToCheckCount,
    int WithOfficerCount,
    IReadOnlyList<RecordsCheckOfficerDto> Officers)
{
    public static RecordsCheckListDto Off(int pageSize) => new([], 0, 1, pageSize, false, 0, 0, []);
}

/// <summary>An officer the list can be narrowed to.</summary>
public sealed record RecordsCheckOfficerDto(Guid UserId, string Name);

/// <summary>
/// Records' two lists (decision 9): approved reports to check, oldest approval first, and those sent back that are with
/// the officer. Only reports the reader may see and their <c>incident.records-check</c> reaches. A report the reader
/// wrote or approved is listed with why somebody else checks it, not left out, so the counts are the same for every
/// clerk.
/// </summary>
/// <param name="List">One of <see cref="RecordsCheckLists"/>.</param>
/// <param name="UnitId">Only reports of this unit.</param>
/// <param name="OfficerUserId">Only reports this person made or is the reporting officer of.</param>
/// <param name="ApprovedDaysAgo">Only reports approved at least this many days ago.</param>
[ScopeCheckedInHandler("Lists only the reports the reader's incident.records-check scope covers.")]
[RequiresPermission(Permissions.IncidentRecordsCheck)]
[Audited(AuditKind.List)]
public sealed record GetReportsForRecordsCheckQuery(
    [property: AuditKeep] string List = RecordsCheckLists.ToCheck,
    Guid? UnitId = null,
    Guid? OfficerUserId = null,
    int? ApprovedDaysAgo = null,
    int PageNumber = 1,
    int PageSize = 25) : IRequest<RecordsCheckListDto>;

public sealed class GetReportsForRecordsCheckValidator : AbstractValidator<GetReportsForRecordsCheckQuery>
{
    public GetReportsForRecordsCheckValidator()
    {
        RuleFor(x => x.List).Must(RecordsCheckLists.All.Contains).WithMessage("Choose the list: to check, or with the officer.");
        RuleFor(x => x.ApprovedDaysAgo).InclusiveBetween(0, 3650).When(x => x.ApprovedDaysAgo.HasValue);
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

public sealed class GetReportsForRecordsCheckHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    IUserLookupService users,
    ICurrentUserContext currentUser,
    TimeProvider? clock = null)
    : IRequestHandler<GetReportsForRecordsCheckQuery, RecordsCheckListDto>
{
    public async Task<RecordsCheckListDto> Handle(GetReportsForRecordsCheckQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        var terms = await RecordsCheckDue.TermsAsync(db, agencyId, clock ?? TimeProvider.System, cancellationToken);
        if (terms.FromUtc is not { } fromUtc)
            return RecordsCheckListDto.Off(request.PageSize);

        // The tenant, agency and soft-delete query filters apply; WhereVisibleTo leaves the list empty for a user who can't
        // read incidents and keeps out a report a restriction hides from them; the agency is also named, so a
        // jurisdiction-wide user never sees another agency's list. Only what the reader's incident.records-check reaches
        // (roadmap 1.3, PR 5).
        var reachable = db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.IncidentRecordsCheck), i => i.Id, i => i.OwningUnitId)
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId);
        if (request.UnitId is { } unit)
            reachable = reachable.Where(i => i.OwningUnitId == unit);
        if (request.ApprovedDaysAgo is { } days and > 0)
        {
            var before = terms.UtcNow.AddDays(-days);
            reachable = reachable.Where(i => i.ApprovedAtUtc <= before);
        }

        var covered = RecordsCheckDue.Covered(reachable, fromUtc);
        var listed = request.List == RecordsCheckLists.WithOfficer
            ? RecordsCheckDue.WithOfficer(db, covered)
            : RecordsCheckDue.Due(db, covered, terms);

        // The list is worked out, never stored, so the costly part is deciding which reports stand in it. That is asked
        // once, for the ids in the list's order: the count is their number, and the page's reports are then read by id,
        // where reading them through the list's own filter would work the list out again for every part of a report.
        // It is asked without the officer filter, so the same answer also says which officers the list can be narrowed to.
        var rows = await listed.OrderBy(i => i.ApprovedAtUtc).ThenBy(i => i.RecordNumber)
            .Select(i => new { i.Id, i.CreatedBy }).ToListAsync(cancellationToken);
        var allIds = rows.Select(r => r.Id).ToList();
        var reporting = await RecordsCheckListItems.ReportingOfficersAsync(db, allIds, cancellationToken);
        var officerIds = rows.Select(r => RecordsCheckListItems.OfficerOf(reporting, r.Id, r.CreatedBy)).OfType<Guid>().Distinct().ToList();
        var officerNames = officerIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(officerIds, jurisdictionId, cancellationToken);
        var officers = officerIds.Where(officerNames.ContainsKey)
            .Select(id => new RecordsCheckOfficerDto(id, officerNames[id]))
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.UserId).ToList();

        // Only reports this person made or is the reporting officer of.
        var ids = request.OfficerUserId is { } officer
            ? rows.Where(r => r.CreatedBy == officer || (reporting.TryGetValue(r.Id, out var named) && named.Contains(officer)))
                .Select(r => r.Id).ToList()
            : allIds;

        // The other list's count, under the same filters.
        var others = covered;
        if (request.OfficerUserId is { } of)
        {
            others = others.Where(i => i.CreatedBy == of || db.OfficersOfRecord.Any(o =>
                o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == i.Id
                && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == of));
        }
        var otherCount = await (request.List == RecordsCheckLists.WithOfficer
            ? RecordsCheckDue.Due(db, others, terms)
            : RecordsCheckDue.WithOfficer(db, others)).CountAsync(cancellationToken);
        var (incidents, total, page) = await RecordsCheckListItems.PageAsync(db, ids, request.PageNumber, request.PageSize, cancellationToken);

        var reasons = await RecordsCheckDue.CannotCheckReasonsAsync(db, agencyId, incidents, modificationContext.UserId, cancellationToken);
        var items = await RecordsCheckListItems.BuildAsync(
            db, users, currentUser, jurisdictionId, incidents,
            dueReasons: request.List == RecordsCheckLists.ToCheck, withNotes: true, reasons, cancellationToken);

        return new RecordsCheckListDto(
            items, total, page, request.PageSize, On: true,
            ToCheckCount: request.List == RecordsCheckLists.ToCheck ? total : otherCount,
            WithOfficerCount: request.List == RecordsCheckLists.WithOfficer ? total : otherCount,
            officers);
    }
}

/// <summary>
/// The reports Records sent back to the current user (decision 5): they are its reporting officer, its creator or whoever
/// submitted its approved version, and nothing has changed and nobody has answered since. Each carries Records' note.
/// For the officer's Home page; a report the user may no longer see, or change, is not listed.
/// </summary>
[ScopeCheckedInHandler("Lists only reports the user may see, their incident.write scope covers, and they are the reporting officer, creator or submitter of.")]
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.List)]
public sealed record GetReportsSentBackByRecordsToMeQuery(int PageNumber = 1, int PageSize = 25) : IRequest<RecordsCheckListDto>;

public sealed class GetReportsSentBackByRecordsToMeValidator : AbstractValidator<GetReportsSentBackByRecordsToMeQuery>
{
    public GetReportsSentBackByRecordsToMeValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetReportsSentBackByRecordsToMeHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    IUserLookupService users,
    ICurrentUserContext currentUser,
    TimeProvider? clock = null)
    : IRequestHandler<GetReportsSentBackByRecordsToMeQuery, RecordsCheckListDto>
{
    public async Task<RecordsCheckListDto> Handle(GetReportsSentBackByRecordsToMeQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        var terms = await RecordsCheckDue.TermsAsync(db, agencyId, clock ?? TimeProvider.System, cancellationToken);
        if (terms.FromUtc is not { } fromUtc)
            return RecordsCheckListDto.Off(request.PageSize);

        // The reports that may be the user's: they made it, are its reporting officer, or submitted a version that was
        // approved. Which approved version is the latest is read from the report's own history below, as OfficersAsync does.
        // Only those their incident.write reaches, as the reports a supervisor returned to them are: one they could neither
        // correct nor answer is not theirs to act on (somebody who has moved to another unit).
        var mine = db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.IncidentWrite), i => i.Id, i => i.OwningUnitId)
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId)
            .Where(i => i.CreatedBy == me
                        || i.Reviews.Any(r => r.Outcome == ReviewOutcomes.Approved && r.SubmittedByUserId == me)
                        || db.OfficersOfRecord.Any(o =>
                            o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == i.Id
                            && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == me));
        var candidateIds = await RecordsCheckDue.WithOfficer(db, RecordsCheckDue.Covered(mine, fromUtc))
            .OrderBy(i => i.ApprovedAtUtc).ThenBy(i => i.RecordNumber).Select(i => i.Id)
            .ToListAsync(cancellationToken);

        // A person's own reports with Records waiting are few, so which approved version is the latest is read in memory, as
        // the review queues do.
        var (candidates, _, _) = await RecordsCheckListItems.PageAsync(db, candidateIds, 1, Math.Max(1, candidateIds.Count), cancellationToken);
        var reporting = candidates.Count == 0
            ? []
            : (await db.OfficersOfRecord.AsNoTracking()
                .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && candidateIds.Contains(o.OwnerId)
                            && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == me)
                .Select(o => o.OwnerId).ToListAsync(cancellationToken)).ToHashSet();
        var ordered = candidates
            .Where(i => i.CreatedBy == me || reporting.Contains(i.Id) || RecordsCheckDue.ApprovedSubmitter(i) == me)
            .ToList();

        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var incidents = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var items = await RecordsCheckListItems.BuildAsync(
            db, users, currentUser, jurisdictionId, incidents,
            dueReasons: false, withNotes: true, new Dictionary<Guid, string>(), cancellationToken);
        return new RecordsCheckListDto(items, total, page, request.PageSize, On: true, ToCheckCount: 0, WithOfficerCount: total, Officers: []);
    }
}

/// <summary>Builds the rows of a list from the incidents on its page.</summary>
internal static class RecordsCheckListItems
{
    /// <summary>The users named as reporting officer on each of the reports, in a fixed order.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> ReportingOfficersAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<Guid>>();
        return (await db.OfficersOfRecord.AsNoTracking()
                .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && incidentIds.Contains(o.OwnerId)
                            && o.Role == OfficerOfRecordRoles.Reporting && o.UserId != null)
                .Select(o => new { o.OwnerId, UserId = o.UserId!.Value })
                .ToListAsync(cancellationToken))
            .GroupBy(o => o.OwnerId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)[.. g.Select(o => o.UserId).Order()]);
    }

    /// <summary>The officer a list names for a report: its reporting officer, else whoever made it.</summary>
    public static Guid? OfficerOf(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> reporting, Guid incidentId, Guid createdBy) =>
        reporting.TryGetValue(incidentId, out var officers) ? officers[0]
        : createdBy == Guid.Empty ? null : createdBy;

    /// <summary>
    /// One page of the reports whose <paramref name="ids"/> a list holds, in that order, read by id. As
    /// <c>ListPaging</c>: a page past the last reads the last page.
    /// </summary>
    public static async Task<(IReadOnlyList<Incident> Incidents, int Total, int Page)> PageAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> ids, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        var total = ids.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        var pageIds = ids.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        if (pageIds.Count == 0)
            return ([], total, page);

        // The tenant, agency and soft-delete filters still apply; what the reader may see was decided with the ids.
        var incidents = await db.Incidents.AsNoTracking().Where(i => pageIds.Contains(i.Id)).ToListAsync(cancellationToken);
        var position = pageIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        return ([.. incidents.OrderBy(i => position[i.Id])], total, page);
    }

    public static async Task<IReadOnlyList<RecordsCheckListItemDto>> BuildAsync(
        IApplicationDbContext db,
        IUserLookupService users,
        ICurrentUserContext currentUser,
        Guid jurisdictionId,
        IReadOnlyList<Incident> incidents,
        bool dueReasons,
        bool withNotes,
        IReadOnlyDictionary<Guid, string> cannotCheckReasons,
        CancellationToken cancellationToken)
    {
        if (incidents.Count == 0)
            return [];
        var ids = incidents.Select(i => i.Id).ToList();

        // The latest step on each report: of two written in the same instant an answer is the later, as the reading takes it.
        var rows = await db.IncidentRecordsChecks.AsNoTracking()
            .Where(c => ids.Contains(c.IncidentId))
            .ToListAsync(cancellationToken);
        var last = rows.GroupBy(c => c.IncidentId).ToDictionary(
            g => g.Key,
            g => g.OrderBy(c => c.AtUtc).ThenBy(c => c.Outcome == RecordsCheckOutcomes.Answered ? 1 : 0).Last());

        var reportingOfficers = await ReportingOfficersAsync(db, ids, cancellationToken);
        Guid? OfficerOf(Incident i) => RecordsCheckListItems.OfficerOf(reportingOfficers, i.Id, i.CreatedBy);

        var unitIds = incidents.Select(i => i.OwningUnitId).OfType<Guid>().Distinct().ToList();
        var units = unitIds.Count == 0
            ? []
            : await db.OrgUnits.AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        var userIds = incidents.Select(OfficerOf).OfType<Guid>()
            .Concat(last.Values.Select(c => c.ByUserId))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(userIds, jurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): the description and the note as the caller may see them.
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, ids.Select(id => (Guid?)id), cancellationToken);
        return [.. incidents.Select(i =>
        {
            var screen = screens.For(i.Id);
            var step = last.GetValueOrDefault(i.Id);
            var officer = OfficerOf(i);
            return new RecordsCheckListItemDto(
                i.Id, i.RecordNumber, i.IncidentNum, screen.Text(i.Description) ?? i.Description, i.OccurredOn,
                i.OwningUnitId, i.OwningUnitId is { } unit ? units.GetValueOrDefault(unit) : null,
                officer, NameOf(officer),
                i.ApprovedAtUtc!.Value,
                DueReason: !dueReasons ? null
                    : step is null ? RecordsCheckDueReasons.New
                    : step.Outcome == RecordsCheckOutcomes.Answered ? RecordsCheckDueReasons.Answered
                    : RecordsCheckDueReasons.Changed,
                step?.Outcome, step?.Answer, step?.Answer is { } answer ? RecordsCheckAnswers.Label(answer) : null,
                step?.ByUserId, NameOf(step?.ByUserId), step?.AtUtc,
                withNotes ? screen.Text(step?.Note) : null,
                cannotCheckReasons.GetValueOrDefault(i.Id));
        })];
    }
}

/// <summary>The plain mark a report carries where Records prepares state reporting or a release copy (decision 8).</summary>
/// <param name="State"><c>RecordsCheckStates.Due</c> ("Not yet checked by Records") or <c>RecordsCheckStates.WithOfficer</c>.</param>
/// <param name="SentBackAtUtc">When Records sent it back, for a report with the officer.</param>
public sealed record RecordsCheckMark(string State, DateTime? SentBackAtUtc);

public static class RecordsCheckMarks
{
    /// <summary>
    /// The marks of the reports among <paramref name="incidentIds"/> that carry one: covered, and not checked as they
    /// stand. Empty while the check is off. The caller has already decided the reader may see these reports; the query
    /// filters still apply.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, RecordsCheckMark>> ForAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> incidentIds, TimeProvider clock, CancellationToken cancellationToken)
    {
        var marks = new Dictionary<Guid, RecordsCheckMark>();
        if (incidentIds.Count == 0)
            return marks;
        var terms = await RecordsCheckDue.TermsAsync(db, agencyId, clock, cancellationToken);
        if (terms.FromUtc is not { } fromUtc)
            return marks;

        var covered = RecordsCheckDue.Covered(db.Incidents.AsNoTracking().Where(i => incidentIds.Contains(i.Id)), fromUtc);
        foreach (var id in await RecordsCheckDue.NotChecked(db, covered).Select(i => i.Id).ToListAsync(cancellationToken))
            marks[id] = new RecordsCheckMark(RecordsCheckStates.Due, null);

        var waiting = await (
            from i in covered
            from c in RecordsCheckDue.WaitingRows(db)
            where c.IncidentId == i.Id && c.BasisUtc >= i.ApprovedAtUtc
            select new { i.Id, c.AtUtc }).ToListAsync(cancellationToken);
        foreach (var row in waiting)
            marks[row.Id] = new RecordsCheckMark(RecordsCheckStates.WithOfficer, row.AtUtc);
        return marks;
    }
}
