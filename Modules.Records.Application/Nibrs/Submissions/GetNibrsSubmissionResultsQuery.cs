using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// The lines of a submission's responses that matched no item of it (roadmap 1.15, "HTTP API", <c>GET
/// .../results?unmatched=true</c>; the build packet's question 2, taken as recommended), as the state wrote them, page by page, by response
/// then line: a number no report of this submission carries (another submission's report), one more than one report carries,
/// or none at all. A report's own results are on its item (<see cref="GetNibrsSubmissionItemsQuery"/>); only the unmatched lines
/// are listed here (<paramref name="Unmatched"/> must be true). <c>nibrs.submit</c>, agency-wide only, since an unmatched line
/// is about no item whose source could be checked against the reader's scope, and may carry any record's number and value in
/// error. Audited as a list naming the submission and, as the response's download does, every record the listed lines may be
/// about: the sources of the reports carrying a listed line's number, and every written report's when a listed line names
/// neither a line nor a report, with the arrests and citations behind them (D23). Lines that would name more records than one
/// list's audit row holds are refused rather than listed with some unnamed (<c>nibrs.submission.too-many-records</c>): the
/// response's download, whose audit row holds more, shows them.
/// </summary>
/// <param name="Unmatched">The lines matched to no item: the only lines listed here, so it must be true.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.List)]
public sealed record GetNibrsSubmissionResultsQuery(
    Guid SubmissionId,
    bool Unmatched = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<NibrsSubmissionResultsDto>, IAuditSubjectSource
{
    /// <summary>The submission, from the request alone, so a refusal's row names it too.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId)];
}

/// <summary>A page of a submission's unmatched response lines.</summary>
public sealed record NibrsSubmissionResultsDto(Guid SubmissionId, PagedResult<NibrsUnmatchedLineDto> Page) : IAuditSubjects
{
    /// <summary>The records the listed lines may be about (D23); never serialized (not public).</summary>
    internal IReadOnlyList<AuditSubject> DrawnFrom { get; init; } = [];

    /// <summary>The submission and every record the listed lines may be about, for the list's audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId), .. DrawnFrom];
}

/// <summary>A line of a response that matched no item of the submission, as the state wrote it.</summary>
/// <param name="ResponseSequence">The response's place among the submission's responses, 1 first.</param>
/// <param name="ResponseLine">The line of that response it was read from.</param>
/// <param name="Number">The error number, or a warning's violation number.</param>
/// <param name="ReturnedNumber">The incident or transaction number the line names, as returned; null when it names none.</param>
public sealed record NibrsUnmatchedLineDto(
    Guid ResponseId,
    int ResponseSequence,
    int? ResponseLine,
    NibrsSubmissionResultKind Kind,
    string Number,
    string? SegmentLevel,
    string? DataElement,
    string? ReturnedNumber,
    string? ValueInError,
    string? Message);

public sealed class GetNibrsSubmissionResultsValidator : AbstractValidator<GetNibrsSubmissionResultsQuery>
{
    public GetNibrsSubmissionResultsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.Unmatched).Equal(true)
            .WithMessage("Only the lines matched to no report are listed here (unmatched=true): a report's results are on its item.");
    }
}

public sealed class GetNibrsSubmissionResultsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionResultsQuery, NibrsSubmissionResultsDto>
{
    public async Task<NibrsSubmissionResultsDto> Handle(GetNibrsSubmissionResultsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = db.Access.AgencyId;
        var submission = await db.NibrsSubmissions.AsNoTracking()
                             .SingleOrDefaultAsync(s => s.Id == request.SubmissionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken)
                         ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);

        // A removed response's lines go with it, so every line left is a loaded response's.
        var ordered = db.NibrsSubmissionResults.AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id && r.AgencyId == submission.AgencyId && r.ItemId == null && r.ResponseId != null)
            .Join(db.NibrsSubmissionResponses.AsNoTracking().Where(p => p.SubmissionId == submission.Id && p.AgencyId == submission.AgencyId),
                r => r.ResponseId!.Value, p => p.Id, (r, p) => new { Result = r, p.Sequence })
            .OrderBy(x => x.Sequence)
            .ThenBy(x => x.Result.ResponseLine)
            .ThenBy(x => x.Result.Id)
            .Select(x => new NibrsUnmatchedLineDto(
                x.Result.ResponseId!.Value, x.Sequence, x.Result.ResponseLine, x.Result.Kind, x.Result.Number, x.Result.SegmentLevel,
                x.Result.DataElement, x.Result.ReturnedNumber, x.Result.ValueInError, x.Result.Message));
        var (lines, total, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        // As the response's download names them: a line whose number more than one report carries may be about any of them,
        // and one naming neither a line nor a report about any written report.
        var numbers = lines.Where(l => l.ReturnedNumber is not null).Select(l => l.ReturnedNumber!).ToHashSet(StringComparer.Ordinal);
        var unattributed = lines.Any(l => l.ReturnedNumber is null);
        var drawnFrom = lines.Count == 0
            ? []
            : NibrsSubmissionSendingSupport.DrawnFrom(submission, i => unattributed || NibrsResponseMatching.CarriesAny(i, numbers));
        EnsureListNamesFit(drawnFrom.Count);

        return new NibrsSubmissionResultsDto(submission.Id, new PagedResult<NibrsUnmatchedLineDto>(lines, total, page, request.PageSize))
        {
            DrawnFrom = drawnFrom,
        };
    }

    /// <summary>
    /// Refuses a page whose lines may be about more records than one list's audit row names (<c>AuditBehavior.MaxListSubjects</c>,
    /// with the submission itself), rather than listing them with some unnamed, as the downloads refuse past their cap.
    /// </summary>
    /// <param name="records">The records the listed lines may be about, the submission aside.</param>
    internal static void EnsureListNamesFit(int records, int max = AuditBehavior<object, object>.MaxListSubjects)
    {
        if (records + 1 > max)
        {
            throw new DomainException("nibrs.submission.too-many-records", string.Create(CultureInfo.InvariantCulture,
                $"These lines may be about {records:N0} records, more than the {max - 1:N0} one list's audit can name, so they are not listed: download the response, whose audit names them all."));
        }
    }
}
