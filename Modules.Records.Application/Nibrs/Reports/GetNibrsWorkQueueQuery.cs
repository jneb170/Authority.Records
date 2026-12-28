using FluentValidation;
using MediatR;
using Modules.Records.Application.Incidents.RecordsChecks;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// The NIBRS work queue (roadmap 1.2, specification section 5): the agency's reports the state accepted that are now
/// <see cref="NibrsReportStatus.ChangedSinceAcceptance"/> (resubmit) or <see cref="NibrsReportStatus.DeletionNeeded"/>
/// (ask the state to delete), newest change first. It lists, and counts, only reports whose source the caller may read
/// (<c>incident.read</c>, <c>arrest.read</c>, <c>citation.read</c>), filtered in the query. Lists use the status the
/// tracker stored; a record's own NIBRS view recomputes it.
/// </summary>
/// <param name="Status">One of the two queue statuses, or null for both.</param>
[ScopeCheckedInHandler("Lists only the reports whose source record the user's nibrs.report scope covers.")]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.List)]
public sealed record GetNibrsWorkQueueQuery(NibrsReportStatus? Status = null, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<NibrsWorkQueueItemDto>>;

/// <summary>One report in the NIBRS work queue.</summary>
/// <param name="SourceRecordNumber">The source's record number, for its page.</param>
/// <param name="AcceptedNumber">DE 2 (Group A) or DE 41 (Group B) as the state accepted it.</param>
/// <param name="ChangeSummary">Which segments changed, or why the report needs deleting.</param>
/// <param name="RecordsCheckState">For an incident report Records has not checked as it stands, while the agency has Records
/// check approved reports (post-MVP item 14, decision 8): <c>Due</c> ("Not yet checked by Records") or <c>WithOfficer</c>.
/// Null otherwise. A plain mark: nothing here waits for it.</param>
/// <param name="RecordsSentBackAtUtc">When Records sent it back, for one that is with the officer.</param>
public sealed record NibrsWorkQueueItemDto(
    Guid ReportId,
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    long SourceRecordNumber,
    NibrsReportType ReportType,
    NibrsReportStatus Status,
    string AcceptedNumber,
    DateOnly AcceptedOn,
    DateTime? ChangedAtUtc,
    string? ChangeSummary,
    string? RecordsCheckState,
    DateTime? RecordsSentBackAtUtc) : IAuditSubject
{
    /// <summary>The source record, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.FromOwnerType(SourceKind.ToString()), SourceId, SourceRecordNumber);
}

public sealed class GetNibrsWorkQueueValidator : AbstractValidator<GetNibrsWorkQueueQuery>
{
    public GetNibrsWorkQueueValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Status)
            .Must(s => s is null or NibrsReportStatus.ChangedSinceAcceptance or NibrsReportStatus.DeletionNeeded)
            .WithMessage("The work queue holds reports changed since acceptance or needing deletion.");
    }
}

public sealed class GetNibrsWorkQueueHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<GetNibrsWorkQueueQuery, PagedResult<NibrsWorkQueueItemDto>>
{
    public async Task<PagedResult<NibrsWorkQueueItemDto>> Handle(GetNibrsWorkQueueQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;

        // The tenant and agency filters, then the caller's read permission on each source kind, in the query, so a
        // report of a kind the caller may not read is neither listed nor counted.
        var query = db.NibrsReportStates.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(s => s.JurisdictionId == jurisdictionId);
        // Only the reports whose source record the user's nibrs.report reaches (roadmap 1.3, PR 5), each looked up by kind.
        var scope = access.ScopeFor(Permissions.NibrsReport);
        query = query
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, s => s.SourceKind == NibrsReportSourceKind.Incident, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, s => s.SourceKind == NibrsReportSourceKind.Arrest, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, s => s.SourceKind == NibrsReportSourceKind.Citation, s => s.SourceId);

        query = request.Status is { } status
            ? query.Where(s => s.Status == status)
            : query.Where(s => s.Status == NibrsReportStatus.ChangedSinceAcceptance || s.Status == NibrsReportStatus.DeletionNeeded);

        var ordered = query
            .OrderByDescending(s => s.ChangedAtUtc)
            .ThenBy(s => s.Id)
            .Select(s => new NibrsWorkQueueItemDto(
                s.Id, s.SourceKind, s.SourceId, s.SourceRecordNumber, s.ReportType, s.Status, s.AcceptedNumber, s.AcceptedOn,
                s.ChangedAtUtc, s.ChangeSummary, null, null));

        var (items, total, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        // A reader who may not open every arrest and citation is not told that an incident's Arrestee segment changed:
        // which part of the report changed would say something about an arrestee they cannot see.
        var seesArrestees = access.CanReadArrests && access.CanReadCitations;
        var shown = seesArrestees
            ? items
            : items.Select(i => i with { ChangeSummary = NibrsReportState.WithoutArresteeDetail(i.ChangeSummary) }).ToList();

        // Records' check of the incident reports on the page (post-MVP item 14, decision 8): a mark and no more. Nothing is
        // marked while the agency's check is off.
        var marks = await RecordsCheckMarks.ForAsync(
            db, tenant.GetAgencyId(),
            [.. shown.Where(i => i.SourceKind == NibrsReportSourceKind.Incident).Select(i => i.SourceId).Distinct()],
            clock ?? TimeProvider.System, cancellationToken);
        if (marks.Count > 0)
        {
            shown = [.. shown.Select(i => i.SourceKind == NibrsReportSourceKind.Incident && marks.TryGetValue(i.SourceId, out var mark)
                ? i with { RecordsCheckState = mark.State, RecordsSentBackAtUtc = mark.SentBackAtUtc }
                : i)];
        }
        return new PagedResult<NibrsWorkQueueItemDto>(shown, total, page, request.PageSize);
    }
}
