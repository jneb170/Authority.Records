using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// The agency's NIBRS submissions, newest first, each with its month, status and counts (roadmap 1.15, "Permissions,
/// visibility and audit"). A submission is the agency's batch: its counts name no record and are the whole submission's,
/// whoever reads them; its items are listed by <see cref="GetNibrsSubmissionItemsQuery"/>, filtered to the reader.
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionQuerySupport.Scope)]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.List)]
public sealed record GetNibrsSubmissionsQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<NibrsSubmissionSummaryDto>>;

/// <summary>
/// One submission's page (roadmap 1.15): status, counts, why it failed, when it was prepared, downloaded and sent, and how
/// many of its items the reader may see and how many others it holds, without naming them. Never its file or an item's
/// projection.
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionQuerySupport.Scope)]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.View, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record GetNibrsSubmissionQuery(Guid SubmissionId) : IRequest<NibrsSubmissionDto>;

/// <summary>
/// A submission's items whose source record the reader may read and their <c>nibrs.report</c> scope reaches, as the work
/// queue lists reports (roadmap 1.15, "Report status and the work queue"), and the zero report, which names no record. The
/// held rules and reasons are reduced as the check's own findings are: those about an arrestee for a reader who may not open
/// every arrest and citation behind the report, those about property for a reader without <c>property.read</c>. The lists
/// the clerk adds from (<see cref="NibrsSubmissionItemFilter.Listed"/>: rejected and unchanged, deleted at the state and
/// reportable again) are held items with a fixed reason. The state's results on an item (its errors and warnings, from a
/// response or recorded by hand) are reduced the same way, by the segment level the line names (<see cref="NibrsResultDetail"/>).
/// Never an item's projection or its contributing records.
/// </summary>
/// <param name="Filter">Written, held or listed items; null for all.</param>
/// <param name="Outcome">Items with this outcome only (a sent submission's).</param>
[ScopeCheckedInHandler(NibrsSubmissionQuerySupport.Scope)]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.List)]
public sealed record GetNibrsSubmissionItemsQuery(
    Guid SubmissionId,
    NibrsSubmissionItemFilter? Filter = null,
    NibrsSubmissionOutcome? Outcome = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<NibrsSubmissionItemDto>>;

/// <summary>Which of a submission's items to list.</summary>
public enum NibrsSubmissionItemFilter
{
    /// <summary>In the file: new reports, replacements, deletes and the zero report.</summary>
    Written,

    /// <summary>Kept out of the file, with why (D5, D10), the listed ones included.</summary>
    Held,

    /// <summary>Held because they are for the clerk to add (D3): rejected and unchanged, or deleted at the state and reportable again.</summary>
    Listed,
}

/// <summary>A submission in the agency's list.</summary>
public sealed record NibrsSubmissionSummaryDto(
    Guid Id,
    int ReportingYear,
    int ReportingMonth,
    int Sequence,
    NibrsSubmissionStatus Status,
    NibrsSubmissionFormat Format,
    bool ZeroReportRequested,
    DateTime? PreparedAtUtc,
    DateOnly? SentOn,
    int NewReportCount,
    int ReplacementCount,
    int DeleteCount,
    int HeldCount,
    int AcceptedCount,
    int AcceptedWithWarningsCount,
    int RejectedCount,
    int PendingCount) : IAuditSubject
{
    /// <summary>The submission, for the audit row of the list that showed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.NibrsSubmission, Id);
}

/// <summary>One submission's page.</summary>
/// <param name="IncludedReportCount">How many reports the clerk added by name (D3 (f)); which, only the items say.</param>
/// <param name="ItemsShown">The items <see cref="GetNibrsSubmissionItemsQuery"/> lists for this reader.</param>
/// <param name="ItemsNotShown">The submission's other items: reports whose source this reader may not read or their scope does not reach.</param>
/// <param name="Responses">The response files loaded for it, removed ones included, in the order they were loaded: what each is, never its text.</param>
public sealed record NibrsSubmissionDto(
    NibrsSubmissionSummaryDto Summary,
    string Ori,
    bool ReportsCargoTheft,
    string? FailureReason,
    Guid PreparedByUserId,
    bool HasFile,
    int FileLineCount,
    DateTime? FileDownloadedAtUtc,
    DateTime? SentAtUtc,
    string? StateReference,
    DateTime? DiscardedAtUtc,
    DateTime? WithdrawnAtUtc,
    DateTime? ClosedAtUtc,
    int ResponseCount,
    int IncludedReportCount,
    Guid? IncludeRejectedFrom,
    int ItemsShown,
    int ItemsNotShown,
    IReadOnlyList<NibrsSubmissionResponseDto> Responses);

/// <summary>
/// A response file loaded for a submission, as its page lists it (roadmap 1.15 PR 8): which file, what kind, whether it
/// carried the EDS ending record, how many of its lines matched, and whether it was removed. Its text is downloaded by
/// <see cref="GetNibrsSubmissionResponseQuery"/> under <c>nibrs.submit</c>, never returned here.
/// </summary>
/// <param name="Sequence">Its place among the responses not removed, 1 first (a removed one keeps the place it had).</param>
public sealed record NibrsSubmissionResponseDto(
    Guid Id,
    int Sequence,
    string FileName,
    NibrsSubmissionResponseKind Kind,
    bool HasEndingRecord,
    int LineCount,
    int MatchedCount,
    int UnmatchedCount,
    DateTime LoadedAtUtc,
    DateTime? RemovedAtUtc);

/// <summary>
/// One item of a submission, as this reader may see it.
/// </summary>
/// <param name="SourceKind">The record the report is kept under; null for the zero report.</param>
/// <param name="RejectedUnchanged">Listed (D3): rejected in an earlier submission and unchanged since; add it with <c>Include</c> to send it as it is.</param>
/// <param name="DeletedAtState">Listed (D3): the state deleted the report and the record is reportable again; add it with <c>Include</c>.</param>
/// <param name="HoldReasons">Why it is held, one per line, reduced for this reader.</param>
/// <param name="HeldRules">The check's or the writer's rule numbers that hold it, as many as are kept (up to 20) and this reader may see.</param>
/// <param name="HeldRulesNotShown">Rules that hold it beyond those listed: past the 20 kept, or withheld from this reader.</param>
/// <param name="ReportNumber">DE 2 or DE 41 as written; null for a delete, a held report never built and the zero report.</param>
/// <param name="DeleteNumber">The accepted DE 2 or DE 41 its delete names (D4), for a replacement and a delete.</param>
/// <param name="Results">The state's errors and warnings on it that this reader may see, in the order the state returned them.</param>
/// <param name="ResultsWithheld">One neutral line for each kind of result withheld from this reader (about an arrestee, property, or not known).</param>
public sealed record NibrsSubmissionItemDto(
    Guid SubmissionId,
    Guid ItemId,
    NibrsReportSourceKind? SourceKind,
    Guid? SourceId,
    long? SourceRecordNumber,
    NibrsReportType? ReportType,
    NibrsSubmissionAction Action,
    bool Held,
    bool RejectedUnchanged,
    bool DeletedAtState,
    IReadOnlyList<string> HoldReasons,
    IReadOnlyList<string> HeldRules,
    int HeldRulesNotShown,
    string? ReportNumber,
    string? DeleteNumber,
    int? FirstLine,
    int? LastLine,
    int? DeleteLine,
    NibrsSubmissionOutcome Outcome,
    DateTime? OutcomeAtUtc,
    NibrsOutcomeSource? OutcomeSource,
    bool RejectedAfterAcceptance,
    IReadOnlyList<NibrsSubmissionResultDto> Results,
    IReadOnlyList<string> ResultsWithheld) : IAuditSubject
{
    /// <summary>The source record, for the audit row of the list that showed it (roadmap 1.4); the zero report names its submission.</summary>
    public AuditSubject GetAuditSubject() => SourceKind is { } kind && SourceId is { } id
        ? new AuditSubject(AuditSubjects.FromOwnerType(kind.ToString()), id, SourceRecordNumber)
        : AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId);
}

public sealed class GetNibrsSubmissionsValidator : AbstractValidator<GetNibrsSubmissionsQuery>
{
    public GetNibrsSubmissionsValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetNibrsSubmissionValidator : AbstractValidator<GetNibrsSubmissionQuery>
{
    public GetNibrsSubmissionValidator() => RuleFor(x => x.SubmissionId).NotEmpty();
}

public sealed class GetNibrsSubmissionItemsValidator : AbstractValidator<GetNibrsSubmissionItemsQuery>
{
    public GetNibrsSubmissionItemsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.Filter).IsInEnum();
        RuleFor(x => x.Outcome).IsInEnum();
    }
}

public sealed class GetNibrsSubmissionsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionsQuery, PagedResult<NibrsSubmissionSummaryDto>>
{
    public async Task<PagedResult<NibrsSubmissionSummaryDto>> Handle(GetNibrsSubmissionsQuery request, CancellationToken cancellationToken)
    {
        var ordered = NibrsSubmissionQuerySupport.Submissions(db, tenant.GetJurisdictionId())
            .OrderByDescending(s => s.Sequence)
            .Select(NibrsSubmissionQuerySupport.Summary);
        var (items, total, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<NibrsSubmissionSummaryDto>(items, total, page, request.PageSize);
    }
}

public sealed class GetNibrsSubmissionHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionQuery, NibrsSubmissionDto>
{
    public async Task<NibrsSubmissionDto> Handle(GetNibrsSubmissionQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var submission = await NibrsSubmissionQuerySupport.Submissions(db, jurisdictionId)
            .Where(s => s.Id == request.SubmissionId)
            .Select(s => new
            {
                Summary = new NibrsSubmissionSummaryDto(
                    s.Id, s.ReportingYear, s.ReportingMonth, s.Sequence, s.Status, s.Format, s.ZeroReportRequested, s.PreparedAtUtc, s.SentOn,
                    s.NewReportCount, s.ReplacementCount, s.DeleteCount, s.HeldCount, s.AcceptedCount, s.AcceptedWithWarningsCount,
                    s.RejectedCount, s.PendingCount),
                s.Ori, s.ReportsCargoTheft, s.FailureReason, s.PreparedByUserId, s.FileSha256, s.FileLineCount, s.FileDownloadedAtUtc,
                s.SentAtUtc, s.StateReference, s.DiscardedAtUtc, s.WithdrawnAtUtc, s.ClosedAtUtc, s.ResponseCount, s.IncludedReports,
                s.IncludeRejectedFrom,
                Items = s.Items.Count,
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);

        var shown = await NibrsSubmissionQuerySupport.ItemsShown(db, jurisdictionId, request.SubmissionId).CountAsync(cancellationToken);
        var agencyId = db.Access.AgencyId;
        var responses = await db.NibrsSubmissionResponses.AsNoTracking()
            .Where(r => r.SubmissionId == request.SubmissionId && r.JurisdictionId == jurisdictionId && r.AgencyId == agencyId)
            .OrderBy(r => r.LoadedAtUtc)
            .ThenBy(r => r.Sequence)
            .Select(r => new NibrsSubmissionResponseDto(
                r.Id, r.Sequence, r.FileName, r.Kind, r.HasEndingRecord, r.LineCount, r.MatchedCount, r.UnmatchedCount, r.LoadedAtUtc,
                r.RemovedAtUtc))
            .ToListAsync(cancellationToken);
        return new NibrsSubmissionDto(
            submission.Summary, submission.Ori, submission.ReportsCargoTheft, submission.FailureReason, submission.PreparedByUserId,
            submission.FileSha256 is not null, submission.FileLineCount, submission.FileDownloadedAtUtc, submission.SentAtUtc,
            submission.StateReference, submission.DiscardedAtUtc, submission.WithdrawnAtUtc, submission.ClosedAtUtc, submission.ResponseCount,
            NibrsReportSource.Split(submission.IncludedReports).Count, submission.IncludeRejectedFrom, shown, submission.Items - shown,
            responses);
    }
}

public sealed class GetNibrsSubmissionItemsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionItemsQuery, PagedResult<NibrsSubmissionItemDto>>
{
    public async Task<PagedResult<NibrsSubmissionItemDto>> Handle(GetNibrsSubmissionItemsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;
        if (!await NibrsSubmissionQuerySupport.Submissions(db, jurisdictionId).AnyAsync(s => s.Id == request.SubmissionId, cancellationToken))
            throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);

        var query = NibrsSubmissionQuerySupport.ItemsShown(db, jurisdictionId, request.SubmissionId);
        query = request.Filter switch
        {
            NibrsSubmissionItemFilter.Written => query.Where(i => !i.Held),
            NibrsSubmissionItemFilter.Held => query.Where(i => i.Held),
            NibrsSubmissionItemFilter.Listed => query.Where(i => i.Held
                && (i.HoldReasons!.Contains(NibrsHoldReasons.RejectedUnchanged) || i.HoldReasons!.Contains(NibrsHoldReasons.DeletedAtState))),
            _ => query,
        };
        if (request.Outcome is { } outcome)
            query = query.Where(i => i.Outcome == outcome);

        // The file's order: written items by their first line, the zero report among them; then the held ones by record.
        var ordered = query
            .OrderBy(i => i.Held)
            .ThenBy(i => i.DeleteLine ?? i.FirstLine)
            .ThenBy(i => i.SourceKind)
            .ThenBy(i => i.SourceRecordNumber)
            .ThenBy(i => i.Id)
            .Select(i => new ItemRow(
                i.SubmissionId, i.Id, i.SourceKind, i.SourceId, i.SourceRecordNumber, i.ReportType, i.Action, i.Held, i.HoldReasons,
                i.HeldRules, i.HeldRuleCount, i.ReportNumber, i.DeleteNumber, i.FirstLine, i.LastLine, i.DeleteLine, i.Outcome,
                i.OutcomeAtUtc, i.OutcomeSource, i.RejectedAfterAcceptance, i.ContributingRecords));
        var (rows, total, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var opensArrestees = await NibrsSubmissionQuerySupport.OpensArresteesAsync(
            db, access, rows.Select(r => (r.ItemId, r.ContributingRecords)), cancellationToken);
        var itemIds = rows.Select(r => r.ItemId).ToList();
        var results = (await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.SubmissionId == request.SubmissionId && r.ItemId != null && itemIds.Contains(r.ItemId.Value))
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.ItemId!.Value);
        var items = rows.Select(r => NibrsHeldDetail.Shown(
            r, opensArrestees.Contains(r.ItemId), access.CanReadProperty,
            NibrsResultDetail.Shown(results[r.ItemId], opensArrestees.Contains(r.ItemId), access.CanReadProperty))).ToList();
        return new PagedResult<NibrsSubmissionItemDto>(items, total, page, request.PageSize);
    }
}

/// <summary>An item as read, before what this reader may see of it is decided.</summary>
internal sealed record ItemRow(
    Guid SubmissionId,
    Guid ItemId,
    NibrsReportSourceKind? SourceKind,
    Guid? SourceId,
    long? SourceRecordNumber,
    NibrsReportType? ReportType,
    NibrsSubmissionAction Action,
    bool Held,
    string? HoldReasons,
    string? HeldRules,
    int HeldRuleCount,
    string? ReportNumber,
    string? DeleteNumber,
    int? FirstLine,
    int? LastLine,
    int? DeleteLine,
    NibrsSubmissionOutcome Outcome,
    DateTime? OutcomeAtUtc,
    NibrsOutcomeSource? OutcomeSource,
    bool RejectedAfterAcceptance,
    string? ContributingRecords);

/// <summary>What the submission queries share.</summary>
internal static class NibrsSubmissionQuerySupport
{
    public const string Scope =
        "A submission is the agency's batch, shown with its counts, which name no record; its items are listed only where the user's nibrs.report scope covers their source record, as the work queue lists reports.";

    /// <summary>The caller's agency's submissions.</summary>
    public static IQueryable<NibrsSubmission> Submissions(IApplicationDbContext db, Guid jurisdictionId)
    {
        var agencyId = db.Access.AgencyId;
        return db.NibrsSubmissions.AsNoTracking().Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId);
    }

    public static readonly System.Linq.Expressions.Expression<Func<NibrsSubmission, NibrsSubmissionSummaryDto>> Summary = s =>
        new NibrsSubmissionSummaryDto(
            s.Id, s.ReportingYear, s.ReportingMonth, s.Sequence, s.Status, s.Format, s.ZeroReportRequested, s.PreparedAtUtc, s.SentOn,
            s.NewReportCount, s.ReplacementCount, s.DeleteCount, s.HeldCount, s.AcceptedCount, s.AcceptedWithWarningsCount,
            s.RejectedCount, s.PendingCount);

    /// <summary>
    /// The submission's items this reader may see, as the work queue lists reports: a report's item goes with its source
    /// record (the read permission for its kind, its restrictions and read scope, <c>WhereVisibleTo</c> for report states)
    /// and only where the reader's <c>nibrs.report</c> scope reaches it; the zero report names no record and is shown to all.
    /// As for report states, a deleted source does not hide its item: its delete is <c>nibrs.report</c>'s work.
    /// </summary>
    public static IQueryable<NibrsSubmissionItem> ItemsShown(IApplicationDbContext db, Guid jurisdictionId, Guid submissionId) =>
        Visible(Submissions(db, jurisdictionId).Where(s => s.Id == submissionId).SelectMany(s => s.Items), db.Access);

    /// <summary>
    /// <paramref name="items"/> narrowed to those <paramref name="access"/>'s reader may see, as <see cref="ItemsShown"/> says: the
    /// one filter the submission's items, the work queue's submission kinds and a record's last submission share.
    /// </summary>
    public static IQueryable<NibrsSubmissionItem> Visible(IQueryable<NibrsSubmissionItem> items, RecordAccess access)
    {
        if (access.AgencyId == Guid.Empty)
            return items.Where(_ => false);

        var incidents = access.CanReadIncidents;
        var arrests = access.CanReadArrests;
        var citations = access.CanReadCitations;
        var scope = access.ScopeFor(Permissions.NibrsReport);
        return items
            .Where(i => i.SourceKind == null
                        || (incidents && i.SourceKind == NibrsReportSourceKind.Incident)
                        || (arrests && i.SourceKind == NibrsReportSourceKind.Arrest)
                        || (citations && i.SourceKind == NibrsReportSourceKind.Citation))
            .WhereRestrictionsAllow(access, i => i.SourceId ?? Guid.Empty)
            .WhereInReadScope(access, RestrictableRecordTypes.Incident, i => i.SourceKind == NibrsReportSourceKind.Incident, i => i.SourceId ?? Guid.Empty)
            .WhereInReadScope(access, RestrictableRecordTypes.Arrest, i => i.SourceKind == NibrsReportSourceKind.Arrest, i => i.SourceId ?? Guid.Empty)
            .WhereInReadScope(access, RestrictableRecordTypes.Citation, i => i.SourceKind == NibrsReportSourceKind.Citation, i => i.SourceId ?? Guid.Empty)
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, i => i.SourceKind == NibrsReportSourceKind.Incident, i => i.SourceId ?? Guid.Empty)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, i => i.SourceKind == NibrsReportSourceKind.Arrest, i => i.SourceId ?? Guid.Empty)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, i => i.SourceKind == NibrsReportSourceKind.Citation, i => i.SourceId ?? Guid.Empty);
    }

    /// <summary>
    /// The items whose every arrest and citation behind the report the reader may open: the permission for its kind, and the
    /// record visible to them (restrictions and read scope), as <c>NibrsArresteeViews.CanOpen</c> asks of the check's
    /// findings, here with each record's own visibility too, since an item names no apprehension to read it from. Each item
    /// is given with its stored contributing records (<see cref="NibrsSubmissionItem.ContributingRecords"/>).
    /// </summary>
    public static async Task<HashSet<Guid>> OpensArresteesAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<(Guid ItemId, string? ContributingRecords)> items,
        CancellationToken cancellationToken)
    {
        var behind = items.ToDictionary(r => r.ItemId, r => NibrsContributingRecord.Split(r.ContributingRecords));
        var arrestIds = behind.Values.SelectMany(c => c).Where(c => c.Kind == NibrsReportSourceKind.Arrest).Select(c => c.Id).Distinct().ToList();
        var citationIds = behind.Values.SelectMany(c => c).Where(c => c.Kind == NibrsReportSourceKind.Citation).Select(c => c.Id).Distinct().ToList();
        var visible = new HashSet<Guid>();
        if (arrestIds.Count > 0 && access.CanReadArrests)
        {
            visible.UnionWith(await db.Arrests.AsNoTracking().Where(a => arrestIds.Contains(a.Id)).WhereVisibleTo(access)
                .Select(a => a.Id).ToListAsync(cancellationToken));
        }
        if (citationIds.Count > 0 && access.CanReadCitations)
        {
            visible.UnionWith(await db.Citations.AsNoTracking().Where(c => citationIds.Contains(c.Id)).WhereVisibleTo(access)
                .Select(c => c.Id).ToListAsync(cancellationToken));
        }
        return behind.Where(b => b.Value.All(c => visible.Contains(c.Id))).Select(b => b.Key).ToHashSet();
    }

    /// <summary>The state's results on <paramref name="itemIds"/>, by item, in no order (<see cref="NibrsResultDetail"/> orders them).</summary>
    public static async Task<ILookup<Guid, NibrsSubmissionResult>> ResultsOfAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
            return Array.Empty<NibrsSubmissionResult>().ToLookup(r => r.ItemId!.Value);
        return (await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.AgencyId == agencyId && r.ItemId != null && itemIds.Contains(r.ItemId.Value))
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.ItemId!.Value);
    }
}

/// <summary>
/// What a reader is told of why an item is held (roadmap 1.15, "Report status and the work queue": "What a reader is told of
/// the state's errors and the held rules"). The held rules and reasons are findings by another hand, reduced as the check's
/// own are: what is about an arrestee (a rule the check files under Level 6 or a Group B report's Level 7, a writer refusal
/// about either or about a Segment 9 line's arrest numbers, an arrest awaiting review) goes to a reader who may open every
/// arrest and citation behind the report, as <c>NibrsArresteeViews.Redact</c> gives the check's findings; what is about
/// property (Level 3, Segment 8's drug part) to a reader of property (1.10N D15). Anyone else gets one neutral line for each.
/// A writer refusal is held with the segment it is about (<see cref="NibrsHoldReasons.Refused"/>; the owner's answer on #644,
/// question 3) and reduced by that segment, never by its wording; a refusal held before refusals carried one, or any other
/// line this does not know, is told only to a reader who may open the arrestees and read property. A held rule is told by
/// where the check's catalogue or the writers' table files it (<see cref="NibrsSegments.OfRule"/>), and one neither knows
/// likewise only to a reader of both. The preparation's own reasons (<see cref="NibrsHoldReasons"/>) name no value and are
/// shown as they are.
/// </summary>
public static class NibrsHeldDetail
{
    public const string ArresteeWithheld =
        "Something about an arrestee of this report holds it. Someone who may open every arrest and citation behind it can see what.";

    public const string PropertyWithheld =
        "Something about this report's property holds it. Someone who may read property can see what.";

    public const string OtherWithheld =
        "Something in this report's file holds it. Someone who may open every arrest and citation behind it and read property can see what.";

    /// <summary>Whether a held rule is about an arrestee: filed under Level 6 or 7 by the check or the writers (<see cref="NibrsSegments.OfRule"/>).</summary>
    public static bool IsArresteeRule(string rule) => NibrsSegments.IsAboutArrestee(NibrsSegments.OfRule(rule));

    /// <summary>Whether a held rule is about property: filed under the Property Segment (Level 3, Segment 8's drug part) by the check or the writers.</summary>
    public static bool IsPropertyRule(string rule) => NibrsSegments.IsAboutProperty(NibrsSegments.OfRule(rule));

    /// <summary>A held rule neither the check's catalogue nor the writers' table knows: told only to a reader of both, as an unknown reason is.</summary>
    public static bool IsUnknownRule(string rule) => NibrsSegments.OfRule(rule) is null;

    /// <summary>What a held reason is about, for the reader: by its segment for a writer refusal, the fixed reasons by name.</summary>
    public static HeldReasonKind KindOf(string reason)
    {
        if (reason == NibrsHoldReasons.ArrestAwaitsApproval)
            return HeldReasonKind.Arrestee;
        if (NibrsHoldReasons.Fixed.Contains(reason) || reason.StartsWith(NibrsHoldReasons.CheckErrorsPrefix, StringComparison.Ordinal))
            return HeldReasonKind.Shown;
        return NibrsHoldReasons.RefusalSegment(reason) switch
        {
            null => HeldReasonKind.Unknown,
            var segment when NibrsSegments.IsAboutArrestee(segment) => HeldReasonKind.Arrestee,
            var segment when NibrsSegments.IsAboutProperty(segment) => HeldReasonKind.Property,
            _ => HeldReasonKind.Shown,
        };
    }

    /// <summary>What a held reason is about: shown to every reader, about an arrestee, about property, or not known (told only to a reader of everything).</summary>
    public enum HeldReasonKind { Shown, Arrestee, Property, Unknown }

    internal static NibrsSubmissionItemDto Shown(
        ItemRow row, bool opensArrestees, bool readsProperty,
        (IReadOnlyList<NibrsSubmissionResultDto> Shown, IReadOnlyList<string> Withheld) results)
    {
        var reasons = (row.HoldReasons ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var keptRules = (row.HeldRules ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var notKept = Math.Max(0, row.HeldRuleCount - keptRules.Count);

        var shownReasons = new List<string>();
        var arresteeWithheld = false;
        var propertyWithheld = false;
        var otherWithheld = false;
        foreach (var reason in reasons)
        {
            switch (KindOf(reason))
            {
                case HeldReasonKind.Arrestee when !opensArrestees:
                    arresteeWithheld = true;
                    break;
                case HeldReasonKind.Property when !readsProperty:
                    propertyWithheld = true;
                    break;
                case HeldReasonKind.Unknown when !(opensArrestees && readsProperty):
                    otherWithheld = true;
                    break;
                default:
                    shownReasons.Add(reason);
                    break;
            }
        }

        var readsEverything = opensArrestees && readsProperty;
        var shownRules = keptRules
            .Where(r => (opensArrestees || !IsArresteeRule(r)) && (readsProperty || !IsPropertyRule(r)) && (readsEverything || !IsUnknownRule(r)))
            .ToList();
        arresteeWithheld |= !opensArrestees && keptRules.Any(IsArresteeRule);
        propertyWithheld |= !readsProperty && keptRules.Any(IsPropertyRule);
        otherWithheld |= !readsEverything && keptRules.Any(IsUnknownRule);
        if (arresteeWithheld)
            shownReasons.Add(ArresteeWithheld);
        if (propertyWithheld)
            shownReasons.Add(PropertyWithheld);
        if (otherWithheld)
            shownReasons.Add(OtherWithheld);

        return new NibrsSubmissionItemDto(
            row.SubmissionId, row.ItemId, row.SourceKind, row.SourceId, row.SourceRecordNumber, row.ReportType, row.Action, row.Held,
            reasons.Contains(NibrsHoldReasons.RejectedUnchanged), reasons.Contains(NibrsHoldReasons.DeletedAtState),
            shownReasons, shownRules, notKept + (keptRules.Count - shownRules.Count), row.ReportNumber, row.DeleteNumber, row.FirstLine,
            row.LastLine, row.DeleteLine, row.Outcome, row.OutcomeAtUtc, row.OutcomeSource, row.RejectedAfterAcceptance,
            results.Shown, results.Withheld);
    }
}

/// <summary>One of the state's results on an item, as a reader may see it.</summary>
/// <param name="Number">The error number, or a warning's violation number.</param>
/// <param name="SegmentLevel">The segment level the line names; null for an error number recorded by hand.</param>
/// <param name="ValueInError">The value in error or in violation, as the state returned it.</param>
/// <param name="SubmissionRecordNumber">The line of the submission's file it names, if any.</param>
/// <param name="ResponseLine">The line of the response it was read from; null when recorded by hand.</param>
public sealed record NibrsSubmissionResultDto(
    NibrsSubmissionResultKind Kind,
    string Number,
    string? SegmentLevel,
    string? DataElement,
    string? ValueInError,
    string? Message,
    int? SubmissionRecordNumber,
    int? ResponseLine,
    bool RecordedByHand);

/// <summary>
/// What a reader is told of the state's results on an item (roadmap 1.15, "Report status and the work queue": "What a reader
/// is told of the state's errors and the held rules"), reduced as the held rules are (<see cref="NibrsHeldDetail"/>): a
/// result on Level 6 or 7 only to a reader who may open every arrest and citation behind the report (error 652 would
/// otherwise tell an incident reader that an arrestee is a juvenile); one on Level 3 only to a reader of property; one on
/// Texas Levels 8 or 9 (family violence with the drug part, a sexual assault line with arrest numbers), or on a level the
/// layouts do not know, only to a reader of both. An error number recorded by hand names no level: it is told by where the
/// check's catalogue or the writers' table files it (<see cref="NibrsSegments.OfRule"/>), one neither knows only to a reader
/// of both. The number, the value in error and the message go together: a reader who may not see one sees none, and one
/// neutral line for each kind withheld.
/// </summary>
public static class NibrsResultDetail
{
    public const string ArresteeWithheld =
        "The state returned something about an arrestee of this report. Someone who may open every arrest and citation behind it can see what.";

    public const string PropertyWithheld =
        "The state returned something about this report's property. Someone who may read property can see what.";

    public const string OtherWithheld =
        "The state returned something about this report that someone who may open every arrest and citation behind it and read property can see.";

    /// <summary>What a result is about, for the reader: by the segment level it names, or by its number when it names none.</summary>
    public static NibrsHeldDetail.HeldReasonKind KindOf(string? segmentLevel, string number)
    {
        if (segmentLevel is null)
        {
            return NibrsSegments.OfRule(number) switch
            {
                null => NibrsHeldDetail.HeldReasonKind.Unknown,
                var segment when NibrsSegments.IsAboutArrestee(segment) => NibrsHeldDetail.HeldReasonKind.Arrestee,
                var segment when NibrsSegments.IsAboutProperty(segment) => NibrsHeldDetail.HeldReasonKind.Property,
                _ => NibrsHeldDetail.HeldReasonKind.Shown,
            };
        }
        if (segmentLevel is not { Length: 1 } || segmentLevel[0] is < '0' or > '7')
            return NibrsHeldDetail.HeldReasonKind.Unknown;
        var level = NibrsSegments.OfLevel(segmentLevel[0]);
        return NibrsSegments.IsAboutArrestee(level) ? NibrsHeldDetail.HeldReasonKind.Arrestee
            : NibrsSegments.IsAboutProperty(level) ? NibrsHeldDetail.HeldReasonKind.Property
            : NibrsHeldDetail.HeldReasonKind.Shown;
    }

    internal static (IReadOnlyList<NibrsSubmissionResultDto> Shown, IReadOnlyList<string> Withheld) Shown(
        IEnumerable<NibrsSubmissionResult> results, bool opensArrestees, bool readsProperty)
    {
        var shown = new List<NibrsSubmissionResultDto>();
        var (arrestee, property, other) = (false, false, false);
        foreach (var result in results.OrderBy(r => r.ResponseId is null).ThenBy(r => r.CreatedAtUtc).ThenBy(r => r.ResponseLine).ThenBy(r => r.Number, StringComparer.Ordinal).ThenBy(r => r.Id))
        {
            switch (KindOf(result.SegmentLevel, result.Number))
            {
                case NibrsHeldDetail.HeldReasonKind.Arrestee when !opensArrestees:
                    arrestee = true;
                    break;
                case NibrsHeldDetail.HeldReasonKind.Property when !readsProperty:
                    property = true;
                    break;
                case NibrsHeldDetail.HeldReasonKind.Unknown when !(opensArrestees && readsProperty):
                    other = true;
                    break;
                default:
                    shown.Add(new NibrsSubmissionResultDto(
                        result.Kind, result.Number, result.SegmentLevel, result.DataElement, result.ValueInError, result.Message,
                        result.SubmissionRecordNumber, result.ResponseLine, result.ResponseId is null));
                    break;
            }
        }

        var withheld = new List<string>();
        if (arrestee)
            withheld.Add(ArresteeWithheld);
        if (property)
            withheld.Add(PropertyWithheld);
        if (other)
            withheld.Add(OtherWithheld);
        return (shown, withheld);
    }
}
