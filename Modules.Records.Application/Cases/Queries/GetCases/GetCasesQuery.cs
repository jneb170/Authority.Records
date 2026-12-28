using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCases;

public enum CaseQueue
{
    /// <summary>Open cases where the signed-in user is primary investigator.</summary>
    Mine,
    /// <summary>Waiting for a supervisor to assign them, oldest first.</summary>
    Unassigned,
    /// <summary>Every open case: unassigned, active and pending.</summary>
    Open,
    /// <summary>
    /// Assigned, open cases with no activity or supplement in the agency's
    /// <c>CaseStalledAfterDays</c>, quietest first.
    /// </summary>
    Stalled,
    /// <summary>
    /// Open cases with a task past its due date, or active cases whose progress supplement is past
    /// due under the agency's <c>CaseSupplementIntervalDays</c>; longest overdue first.
    /// </summary>
    Overdue,
    Suspended,
    Closed,
    All,
    /// <summary>
    /// New cases waiting for the screening decision (unassigned, never assigned, not screened):
    /// felonies first, then the highest solvability score, then the oldest. Cases whose factors
    /// were never recorded come after scored ones.
    /// </summary>
    Screening,
    /// <summary>Suspension and closure requests waiting for a supervisor, oldest request first.</summary>
    Approvals,
    /// <summary>
    /// Open cases with something to send the prosecutor: a draft filing, a returned filing not yet
    /// refiled, or an arrest on the incident with no filing. A defendant in custody comes first,
    /// longest in custody first, because the prosecutor's intake deadline and the release clock run
    /// from the arrest.
    /// </summary>
    Filing,
}

/// <param name="InvestigatorUserId">With <see cref="CaseQueue.Open"/>, limits the list to one investigator's caseload.</param>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.List)]
public sealed record GetCasesQuery(CaseQueue Queue, Guid? InvestigatorUserId = null, [property: AuditRedact(AuditMask.FreeText)] string? Search = null)
    : IRequest<IReadOnlyList<CaseListItemDto>>
{
    /// <summary>
    /// For the cases export, which substitutes victim pseudonyms itself: the incident summaries as recorded (roadmap 1.27).
    /// Which cases are listed are the caller's either way. Not settable from outside the application.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

public sealed class GetCasesHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetCasesQuery, IReadOnlyList<CaseListItemDto>>
{
    /// <summary>The most rows a queue returns; the cases export says so when it reaches it.</summary>
    internal const int MaxRows = 500;

    public async Task<IReadOnlyList<CaseListItemDto>> Handle(GetCasesQuery request, CancellationToken cancellationToken)
        => (await CaseQueueReader.ReadPageAsync(
            db, tenantProvider, users, currentUser, request.Queue, request.InvestigatorUserId, request.Search, 1, MaxRows, cancellationToken,
            request.AsRecorded)).Items;
}

/// <summary>
/// One page of a case queue, in the queue's order: the Cases page's list (its first <see cref="GetCasesHandler.MaxRows"/>
/// rows) and the paged <c>GetCasesPageQuery</c> (1.25 slice D) read it the same way, so the two never disagree.
/// </summary>
internal static class CaseQueueReader
{
    public static async Task<(IReadOnlyList<CaseListItemDto> Items, int TotalCount, int PageNumber)> ReadPageAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IUserLookupService users,
        ICurrentUserContext currentUser,
        CaseQueue queue,
        Guid? investigatorUserId,
        string? search,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken,
        bool asRecorded = false)
    {
        CaseCommandSupport.EnsureCanReadCases(db.Access);
        var clock = await CaseCommandSupport.GetClockAsync(db, tenantProvider.GetAgencyId(), DateTime.UtcNow, cancellationToken);
        var screening = await CaseCommandSupport.GetScreeningSettingsAsync(db, tenantProvider.GetAgencyId(), cancellationToken);

        var access = db.Access;
        var query = CaseQueues.Filter(
            db.CaseReadModels.AsNoTracking()
                .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
                .WhereVisibleTo(access)
                .Listed(),
            queue,
            tenantProvider.GetUserId(),
            clock,
            access.CanReadArrests);

        if (investigatorUserId is { } investigator)
            query = query.Where(c => c.PrimaryInvestigatorUserId == investigator);

        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (term is not null)
        {
            // Victim pseudonyms (roadmap 1.27): a summary the caller is shown with a victim's details replaced is not
            // searched, or a true name typed here would find the case and tie the name to it.
            var hidingText = await ScreenPseudonyms.IncidentsHidingTextAsync(db, currentUser, cancellationToken);
            query = hidingText is null
                ? query.Where(c => c.IncidentNum.Contains(term) || c.IncidentSummary.Contains(term))
                : query.Where(c => c.IncidentNum.Contains(term) || (c.IncidentSummary.Contains(term) && !hidingText.Contains(c.IncidentId)));
        }

        // A typed term puts the incident whose number it is first, then numbers starting with it, ahead of the queue's
        // own order, so the number a person was given is not pushed off the first page by newer cases that merely
        // contain its digits (the API session's incident search, PR 15). Without a term every case ranks the same.
        // Ordinal in memory, as the database compares in the queues it pages (round 2's and 3's nits): one rule for
        // the rows the queue reads and the rows the Screening queue sorts after mapping.
        int RankOf(string incidentNum) =>
            term is null || incidentNum == term ? 0 : incidentNum.StartsWith(term, StringComparison.Ordinal) ? 1 : 2;
        int Rank(CaseReadModel r) => RankOf(r.IncidentNum);
        IOrderedQueryable<CaseReadModel> Ranked() => term is null
            ? query.OrderBy(_ => 0)
            : query.OrderBy(c => c.IncidentNum == term ? 0 : c.IncidentNum.StartsWith(term) ? 1 : 2);

        async Task<IReadOnlyList<CaseListItemDto>> MapAsync(List<CaseReadModel> rows, CaseArrestTimes? arrests = null)
        {
            var ids = rows.Select(r => r.Id).ToList();
            arrests ??= await CaseArrestTimes.AsSeenAsync(
                db, db.CaseReadModels.AsNoTracking().WhereVisibleTo(access).Where(c => ids.Contains(c.Id)), cancellationToken);
            var mapped = await CaseListMapper.MapAsync(db, users, rows, clock, screening, arrests, cancellationToken);
            return asRecorded ? mapped : await CaseListMapper.ScreenedAsync(db, currentUser, mapped, cancellationToken);
        }

        // The Stalled, Overdue and Screening orders are computed from the agency's settings, so those queues are
        // sorted after loading, as the page has always sorted them; their filters keep them to the cases that need
        // attention. The id ends every order, so a page boundary never moves.
        if (queue == CaseQueue.Stalled)
        {
            // Quietest first. "Quiet since" is the later of two columns, so sort after loading;
            // the filter has already narrowed this to cases nobody has touched in weeks.
            var sorted = (await query.ToListAsync(cancellationToken))
                .OrderBy(Rank)
                .ThenBy(CaseListMapper.QuietSince)
                .ThenBy(r => r.Id)
                .ToList();
            var (rows, total, page) = InMemoryPage(sorted, pageNumber, pageSize);
            return (await MapAsync(rows), total, page);
        }

        if (queue == CaseQueue.Overdue)
        {
            // Longest overdue first, by the earlier of the task and supplement due dates.
            var sorted = (await query.ToListAsync(cancellationToken))
                .OrderBy(Rank)
                .ThenBy(r => CaseListMapper.OverdueSince(r, clock))
                .ThenBy(r => r.OpenedAtUtc)
                .ThenBy(r => r.Id)
                .ToList();
            var (rows, total, page) = InMemoryPage(sorted, pageNumber, pageSize);
            return (await MapAsync(rows), total, page);
        }

        if (queue == CaseQueue.Screening)
        {
            // The score depends on the agency's weights, so sort after loading; seriousness first,
            // because most agencies assign every felony whatever its leads.
            var mapped = (await MapAsync(await query.ToListAsync(cancellationToken)))
                .OrderBy(c => RankOf(c.IncidentNum))
                .ThenByDescending(c => c.IsFelony)
                .ThenBy(c => c.SolvabilityScore is null ? 1 : 0)
                .ThenByDescending(c => c.SolvabilityScore ?? 0)
                .ThenBy(c => c.OpenedAtUtc)
                .ThenBy(c => c.Id)
                .ToList();
            var (items, total, page) = InMemoryPage(mapped, pageNumber, pageSize);
            return (items, total, page);
        }

        // The rows hold the times of every arrest on the report. A reader who may not open one of them is shown the queue by the others
        // alone, sorted after loading: neither the place of a case nor its being there tells of an arrest they may not see (roadmap 1.3, D17).
        var arrestTimes = queue == CaseQueue.Filing ? await CaseArrestTimes.AsSeenAsync(db, query, cancellationToken) : null;
        if (arrestTimes is { IsWithheld: false, AreAsStored: false })
        {
            var sorted = (await query.ToListAsync(cancellationToken))
                .Where(arrestTimes.IsToFile)
                .OrderBy(Rank)
                .ThenBy(r => arrestTimes.InCustodySince(r) is null ? 1 : 0)
                .ThenBy(arrestTimes.InCustodySince)
                .ThenBy(r => arrestTimes.UnfiledArrest(r) is null ? 1 : 0)
                .ThenBy(arrestTimes.UnfiledArrest)
                .ThenBy(r => r.OpenedAtUtc)
                .ThenBy(r => r.Id)
                .ToList();
            var (rows, total, page) = InMemoryPage(sorted, pageNumber, pageSize);
            return (await MapAsync(rows, arrestTimes), total, page);
        }

        IOrderedQueryable<CaseReadModel> ordered;
        if (queue == CaseQueue.Filing && !access.CanReadArrests)
        {
            // Custody and unfiled arrests are arrest facts (roadmap 1.3): a reader who cannot read arrests gets the
            // drafts and refilings in the order the cases were opened, so the order tells nothing about arrests.
            ordered = Ranked().ThenBy(c => c.OpenedAtUtc);
        }
        else if (queue == CaseQueue.Filing)
        {
            // In custody first, longest first; then arrests with no filing, oldest first; then the rest.
            ordered = Ranked()
                .ThenBy(c => c.FilingInCustodySinceUtc == null ? 1 : 0)
                .ThenBy(c => c.FilingInCustodySinceUtc)
                .ThenBy(c => c.UnfiledArrestAtUtc == null ? 1 : 0)
                .ThenBy(c => c.UnfiledArrestAtUtc)
                .ThenBy(c => c.OpenedAtUtc);
        }
        else if (queue == CaseQueue.Approvals)
        {
            ordered = Ranked().ThenBy(c => c.PendingRequestedAtUtc);
        }
        else
        {
            // Working queues show the oldest first so nothing ages unnoticed; finished ones, the latest first.
            ordered = queue is CaseQueue.Suspended or CaseQueue.Closed or CaseQueue.All
                ? Ranked().ThenByDescending(c => c.StatusChangedAtUtc)
                : Ranked().ThenBy(c => c.OpenedAtUtc);
        }

        var (pageRows, totalCount, pageNumberRead) = await ordered.ThenBy(c => c.Id).ReadPageAsync(pageNumber, pageSize, cancellationToken);
        return (await MapAsync(pageRows, arrestTimes), totalCount, pageNumberRead);
    }

    /// <summary>One page of rows already in order, with the same clamping as <see cref="ListPaging.ReadPageAsync{T}"/>.</summary>
    private static (List<T> Items, int TotalCount, int PageNumber) InMemoryPage<T>(List<T> sorted, int pageNumber, int pageSize)
    {
        var lastPage = Math.Max(1, (int)Math.Ceiling(sorted.Count / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        return (sorted.Skip((page - 1) * pageSize).Take(pageSize).ToList(), sorted.Count, page);
    }
}

/// <summary>Case counts for the queue tabs and the home page.</summary>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCaseQueueCountsQuery : IRequest<CaseQueueCountsDto>;

public sealed class GetCaseQueueCountsHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetCaseQueueCountsQuery, CaseQueueCountsDto>
{
    public async Task<CaseQueueCountsDto> Handle(GetCaseQueueCountsQuery request, CancellationToken cancellationToken)
    {
        CaseCommandSupport.EnsureCanReadCases(db.Access);
        var userId = tenantProvider.GetUserId();
        var clock = await CaseCommandSupport.GetClockAsync(db, tenantProvider.GetAgencyId(), DateTime.UtcNow, cancellationToken);
        var screening = await CaseCommandSupport.GetScreeningSettingsAsync(db, tenantProvider.GetAgencyId(), cancellationToken);

        // Each count runs in the database with the same filter as its queue, so a tab never
        // disagrees with the list it opens.
        var access = db.Access;
        var cases = db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereVisibleTo(access)
            .Listed();
        Task<int> CountAsync(CaseQueue queue) =>
            CaseQueues.Filter(cases, queue, userId, clock, access.CanReadArrests).CountAsync(cancellationToken);

        // One context, so the counts run one after another.
        var mine        = await CountAsync(CaseQueue.Mine);
        var unassigned  = await CountAsync(CaseQueue.Unassigned);
        var open        = await CountAsync(CaseQueue.Open);
        var suspended   = await CountAsync(CaseQueue.Suspended);
        var closed      = await CountAsync(CaseQueue.Closed);
        var stalled     = await CountAsync(CaseQueue.Stalled);
        var overdue     = await CountAsync(CaseQueue.Overdue);
        var toScreen    = await CountAsync(CaseQueue.Screening);
        var approvals   = await CountAsync(CaseQueue.Approvals);
        // As the queue does, less the cases that are in it only by an arrest the reader may not open.
        var filing      = CaseQueues.Filter(cases, CaseQueue.Filing, userId, clock, access.CanReadArrests);
        var arrestTimes = await CaseArrestTimes.AsSeenAsync(db, filing, cancellationToken);
        var toFile      = Math.Max(0, await filing.CountAsync(cancellationToken) - arrestTimes.OnlyHiddenToFile);
        // Time in custody is measured from the arrest, so a reader who cannot read arrests is not given it: withheld
        // (null), not zero (the rule book, after #248).
        int? custodyOverdue = !access.CanReadArrests
            ? null
            : clock.InCustodyFilingCutoffUtc is { } custodyCutoff
                ? Math.Max(0, await filing.CountAsync(c => c.FilingInCustodySinceUtc != null && c.FilingInCustodySinceUtc < custodyCutoff, cancellationToken)
                              - arrestTimes.OnlyHiddenInCustodyBefore(custodyCutoff))
                : 0;
        var myReturned  = await cases
            .CountAsync(c => c.RequestReturnedAtUtc != null && c.PrimaryInvestigatorUserId == userId, cancellationToken);

        var myTaskDueDates = await CaseTaskQueries.OpenTasksFor(db, userId)
            .Select(t => t.DueOn)
            .ToListAsync(cancellationToken);

        return new CaseQueueCountsDto(
            Mine:       mine,
            Unassigned: unassigned,
            Open:       open,
            Suspended:  suspended,
            Closed:     closed,
            Stalled:    stalled,
            StalledAfterDays: clock.StalledAfterDays,
            Overdue:    overdue,
            MyTasks:    myTaskDueDates.Count,
            MyOverdueTasks: myTaskDueDates.Count(d => d < clock.Today),
            SupplementIntervalDays: clock.SupplementIntervalDays,
            ToScreen:   toScreen,
            SolvabilityWeighted: screening.Weights.IsWeighted,
            AwaitingApproval: approvals,
            MyReturnedRequests: myReturned,
            ToFile:     toFile,
            ToFileInCustodyOverdue: custodyOverdue,
            InCustodyFilingDays: clock.InCustodyFilingDays);
    }
}

internal static class CaseQueues
{
    private static readonly string Suspended = nameof(CaseStatus.Suspended);
    private static readonly string Closed = nameof(CaseStatus.Closed);
    private static readonly string Unassigned = nameof(CaseStatus.Unassigned);
    private static readonly string Active = nameof(CaseStatus.Active);

    /// <param name="arrestsReadable">
    /// Whether the reader can read arrests. An arrest waiting to be filed puts a case in the filing queue only for a
    /// reader who can (roadmap 1.3); drafts and refilings are the case's own and count for everyone who sees the case.
    /// </param>
    public static IQueryable<CaseReadModel> Filter(
        IQueryable<CaseReadModel> query, CaseQueue queue, Guid userId, CaseClock clock, bool arrestsReadable)
    {
        var stalledCutoffUtc = clock.StalledCutoffUtc;
        return queue switch
        {
            CaseQueue.Mine       => query.Where(c => c.PrimaryInvestigatorUserId == userId && c.Status != Suspended && c.Status != Closed),
            CaseQueue.Unassigned => query.Where(c => c.Status == Unassigned),
            CaseQueue.Open       => query.Where(c => c.Status != Suspended && c.Status != Closed),
            CaseQueue.Stalled    => query.Where(c =>
                                        c.Status != Suspended && c.Status != Closed && c.Status != Unassigned &&
                                        (c.LastActivityAtUtc == null || c.LastActivityAtUtc < stalledCutoffUtc) &&
                                        (c.AssignedAtUtc == null || c.AssignedAtUtc < stalledCutoffUtc)),
            CaseQueue.Overdue    => Overdue(query, clock),
            CaseQueue.Suspended  => query.Where(c => c.Status == Suspended),
            CaseQueue.Closed     => query.Where(c => c.Status == Closed),
            CaseQueue.Screening  => query.Where(c => c.AwaitingScreening),
            CaseQueue.Approvals  => query.Where(c => c.PendingRequestKind != null),
            CaseQueue.Filing     => query.Where(c =>
                                        c.Status != Suspended && c.Status != Closed &&
                                        (c.FilingDraftCount > 0 || c.FilingNeedsRefiling ||
                                         (arrestsReadable && c.UnfiledArrestAtUtc != null))),
            _                    => query,
        };
    }

    /// <summary>
    /// The SQL form of <see cref="CaseListMapper.OverdueSince"/>: an open task due before today, or
    /// an active case whose supplement clock (latest of the move to Active, the assignment and the
    /// last supplement) started before the supplement cutoff.
    /// </summary>
    private static IQueryable<CaseReadModel> Overdue(IQueryable<CaseReadModel> query, CaseClock clock)
    {
        var today = clock.Today;
        var open = query.Where(c => c.Status != Suspended && c.Status != Closed);
        if (clock.SupplementCutoffUtc is not { } cutoff)
            return open.Where(c => c.NextTaskDueOn != null && c.NextTaskDueOn < today);

        return open.Where(c =>
            (c.NextTaskDueOn != null && c.NextTaskDueOn < today) ||
            (c.Status == Active &&
             c.StatusChangedAtUtc < cutoff &&
             (c.AssignedAtUtc == null || c.AssignedAtUtc < cutoff) &&
             (c.LastSupplementAtUtc == null || c.LastSupplementAtUtc < cutoff)));
    }
}
