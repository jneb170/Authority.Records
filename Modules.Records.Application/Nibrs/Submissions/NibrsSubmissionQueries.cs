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
/// reportable again) are held items with a fixed reason. Never an item's projection or its contributing records.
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
    int ItemsNotShown);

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
    bool RejectedAfterAcceptance) : IAuditSubject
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
        return new NibrsSubmissionDto(
            submission.Summary, submission.Ori, submission.ReportsCargoTheft, submission.FailureReason, submission.PreparedByUserId,
            submission.FileSha256 is not null, submission.FileLineCount, submission.FileDownloadedAtUtc, submission.SentAtUtc,
            submission.StateReference, submission.DiscardedAtUtc, submission.WithdrawnAtUtc, submission.ClosedAtUtc, submission.ResponseCount,
            NibrsReportSource.Split(submission.IncludedReports).Count, submission.IncludeRejectedFrom, shown, submission.Items - shown);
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

        var opensArrestees = await OpensArresteesAsync(rows, access, cancellationToken);
        var items = rows.Select(r => NibrsHeldDetail.Shown(r, opensArrestees.Contains(r.ItemId), access.CanReadProperty)).ToList();
        return new PagedResult<NibrsSubmissionItemDto>(items, total, page, request.PageSize);
    }

    /// <summary>
    /// The page's items whose every arrest and citation behind the report the reader may open: the permission for its kind,
    /// and the record visible to them (restrictions and read scope), as <c>NibrsArresteeViews.CanOpen</c> asks of the check's
    /// findings, here with each record's own visibility too, since an item names no apprehension to read it from.
    /// </summary>
    private async Task<HashSet<Guid>> OpensArresteesAsync(IReadOnlyList<ItemRow> rows, RecordAccess access, CancellationToken cancellationToken)
    {
        var behind = rows.ToDictionary(r => r.ItemId, r => NibrsContributingRecord.Split(r.ContributingRecords));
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
    public static IQueryable<NibrsSubmissionItem> ItemsShown(IApplicationDbContext db, Guid jurisdictionId, Guid submissionId)
    {
        var access = db.Access;
        var items = Submissions(db, jurisdictionId).Where(s => s.Id == submissionId).SelectMany(s => s.Items);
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
}

/// <summary>
/// What a reader is told of why an item is held (roadmap 1.15, "Report status and the work queue": "What a reader is told of
/// the state's errors and the held rules"). The held rules and reasons are findings by another hand, reduced as the check's
/// own are: a rule the check files under the arrestee (Level 6 or a Group B report's Level 7), a writer refusal about an
/// arrestee field, and a Segment 9 line's arrest numbers (T-943) go to a reader who may open every arrest and citation behind
/// the report, as <c>NibrsArresteeViews.Redact</c> gives the check's findings; a property rule (Level 3, Segment 8's drug
/// part) and a writer refusal about property to a reader of property (1.10N D15). Anyone else gets one neutral line for each.
/// The preparation's own reasons (<see cref="NibrsHoldReasons"/>) name no value and are shown as they are.
/// </summary>
public static class NibrsHeldDetail
{
    public const string ArresteeWithheld =
        "Something about an arrestee of this report holds it. Someone who may open every arrest and citation behind it can see what.";

    public const string PropertyWithheld =
        "Something about this report's property holds it. Someone who may read property can see what.";

    /// <summary>Rules the writer gives that the check's catalogue does not list, by what they are about.</summary>
    private static readonly HashSet<string> ArresteeWriterRules = ["615", "715", "797", "T-943"];
    private static readonly HashSet<string> PropertyWriterRules = ["T-840"];

    /// <summary>The preparation's fixed reasons, shown as they are (the arrest one is about an arrestee, so it is reduced).</summary>
    private static readonly HashSet<string> FixedReasons =
    [
        NibrsHoldReasons.AwaitsApproval, NibrsHoldReasons.BeforeStartMonth, NibrsHoldReasons.RejectedUnchanged,
        NibrsHoldReasons.DeletedAtState, NibrsHoldReasons.StateCopyShapeUnknown, NibrsHoldReasons.AcceptedUnreadable,
        NibrsHoldReasons.NotBuilt,
    ];

    /// <summary>Whether a held rule is about an arrestee: filed under Level 6 or 7 by the check, or one of the writer's.</summary>
    public static bool IsArresteeRule(string rule) =>
        ArresteeWriterRules.Contains(rule) || SegmentOf(rule) is "Arrestee" or "Group B";

    /// <summary>Whether a held rule is about property: filed under the Property Segment (Level 3, Segment 8's drug part) or one of the writer's.</summary>
    public static bool IsPropertyRule(string rule) => PropertyWriterRules.Contains(rule) || SegmentOf(rule) == "Property";

    /// <summary>
    /// Whether a held reason is about an arrestee: the arrest awaiting approval, or a writer refusal on a Level 6 or 7 field
    /// (its layout's name begins it) or naming an arrest or an arrestee (DE 41 or DE 42, a Segment 9 line's arrest numbers).
    /// </summary>
    public static bool IsArresteeReason(string reason) =>
        reason == NibrsHoldReasons.ArrestAwaitsApproval
        || (IsWriterRefusal(reason)
            && (ArresteeLayouts.Any(l => reason.StartsWith(l, StringComparison.Ordinal))
                || reason.Contains("arrest", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Whether a held reason is a writer refusal about property: on a Level 3 or Texas Segment 8 field (its layout's name
    /// begins it, whatever the field), or naming property, a recovery or Segment 8's drug part.
    /// </summary>
    public static bool IsPropertyReason(string reason) =>
        IsWriterRefusal(reason) && reason != NibrsHoldReasons.ArrestAwaitsApproval
        && (PropertyLayouts.Any(l => reason.StartsWith(l, StringComparison.Ordinal))
            || PropertyWords.Any(w => reason.Contains(w, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Not one of the preparation's own reasons, which name no value and are shown as they are.</summary>
    private static bool IsWriterRefusal(string reason) =>
        !FixedReasons.Contains(reason) && !reason.StartsWith(NibrsHoldReasons.CheckErrorsPrefix, StringComparison.Ordinal);

    /// <summary>How the writers begin a refusal on a field of these segments (<c>"{layout}: {field} ..."</c>) or name them.</summary>
    private static readonly string[] ArresteeLayouts =
        [NibrsSegmentLayouts.Arrestee.Layout.Name, NibrsSegmentLayouts.GroupBArrest.Layout.Name, "Level 6", "Level 7"];

    private static readonly string[] PropertyLayouts =
        [NibrsSegmentLayouts.Property.Layout.Name, NibrsSegmentLayouts.TexasSegment8.Layout.Name, "Level 3", "Texas Segment 8", "Texas Segment Level 8"];

    private static readonly string[] PropertyWords = ["property", "recovered", "drug", "precursor", "lab count", "seizure"];

    private static string? SegmentOf(string rule) => NibrsRules.All.FirstOrDefault(r => r.Number == rule)?.Segment;

    internal static NibrsSubmissionItemDto Shown(ItemRow row, bool opensArrestees, bool readsProperty)
    {
        var reasons = (row.HoldReasons ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var keptRules = (row.HeldRules ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var notKept = Math.Max(0, row.HeldRuleCount - keptRules.Count);

        var shownReasons = new List<string>();
        var arresteeWithheld = false;
        var propertyWithheld = false;
        foreach (var reason in reasons)
        {
            if (!opensArrestees && IsArresteeReason(reason))
                arresteeWithheld = true;
            else if (!readsProperty && IsPropertyReason(reason))
                propertyWithheld = true;
            else
                shownReasons.Add(reason);
        }

        var shownRules = keptRules
            .Where(r => (opensArrestees || !IsArresteeRule(r)) && (readsProperty || !IsPropertyRule(r)))
            .ToList();
        arresteeWithheld |= !opensArrestees && keptRules.Any(IsArresteeRule);
        propertyWithheld |= !readsProperty && keptRules.Any(IsPropertyRule);
        if (arresteeWithheld)
            shownReasons.Add(ArresteeWithheld);
        if (propertyWithheld)
            shownReasons.Add(PropertyWithheld);

        return new NibrsSubmissionItemDto(
            row.SubmissionId, row.ItemId, row.SourceKind, row.SourceId, row.SourceRecordNumber, row.ReportType, row.Action, row.Held,
            reasons.Contains(NibrsHoldReasons.RejectedUnchanged), reasons.Contains(NibrsHoldReasons.DeletedAtState),
            shownReasons, shownRules, notKept + (keptRules.Count - shownRules.Count), row.ReportNumber, row.DeleteNumber, row.FirstLine,
            row.LastLine, row.DeleteLine, row.Outcome, row.OutcomeAtUtc, row.OutcomeSource, row.RejectedAfterAcceptance);
    }
}
