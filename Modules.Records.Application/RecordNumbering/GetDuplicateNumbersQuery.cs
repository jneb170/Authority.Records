using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.RecordNumbering;

/// <summary>
/// The numbers that two or more records of one type share (roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>), each with those records, for the records
/// clerk who decides which keeps it. They are from before the list of numbers in use, which refuses a second use since. Only records the reader may open count: a number
/// is listed when at least two of them have it, so nothing is hinted of a deleted or restricted one.
/// </summary>
[ScopeCheckedInHandler("Lists only the records the user may read and their incident.correct-number scope covers.")]
[RequiresPermission(Permissions.IncidentCorrectNumber)]
[Audited(AuditKind.List)]
public sealed record GetDuplicateNumbersQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<DuplicateNumbersPage>;

/// <summary>One page of shared numbers. The page counts numbers, not records.</summary>
public sealed record DuplicateNumbersPage(PagedResult<DuplicateNumberDto> Page) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Page.Items.SelectMany(n => n.Records.Select(r => new AuditSubject(n.RecordType, r.Id, r.RecordNumber)));
}

/// <param name="RecordType">Incident, Arrest or Citation.</param>
/// <param name="RecordCount">How many records the reader may open have it.</param>
/// <param name="Records">Those records, the one that had it first leading: the first <see cref="GetDuplicateNumbersHandler.MostRecords"/> of them.</param>
public sealed record DuplicateNumberDto(string RecordType, int RecordCount, IReadOnlyList<DuplicateNumberRecordDto> Records);

/// <summary>One record that shares its number. It names no person: whoever decides opens the record.</summary>
/// <param name="Number">The number as it was typed on this record.</param>
/// <param name="On">The day it happened: the incident's, or the day it was reported when that is not known, the arrest's, or the day the citation was written.</param>
/// <param name="Status">The incident's or the arrest's status; Issued or Draft for a citation.</param>
public sealed record DuplicateNumberRecordDto(Guid Id, long RecordNumber, string Number, DateOnly? On, string Status);

public sealed class GetDuplicateNumbersValidator : AbstractValidator<GetDuplicateNumbersQuery>
{
    public GetDuplicateNumbersValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetDuplicateNumbersHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetDuplicateNumbersQuery, DuplicateNumbersPage>
{
    /// <summary>
    /// How many of a number's records are shown, the oldest: old data can have one word, such as NONE, as the number of thousands. The page says how to find the rest,
    /// because those shown may all be closed. The longest page still names no more records than its audit row holds (<c>AuditBehavior.MaxListSubjects</c>).
    /// </summary>
    public const int MostRecords = 25;

    public async Task<DuplicateNumbersPage> Handle(GetDuplicateNumbersQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var access = db.Access;
        var scope = access.ScopeFor(Permissions.IncidentCorrectNumber);
        var incidents = db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access).Where(i => !i.IsDeleted);
        var arrests = db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access);
        var citations = db.CitationReadModels.AsNoTracking().WhereVisibleTo(access);

        // The rows of every number that was shared when the list was made, few or none; the visible ones among them are counted, not the rows.
        var listed = db.RecordNumbersInUse.AsNoTracking().Where(n => n.JurisdictionId == jurisdictionId && n.AgencyId == agencyId);
        // The numbers first and then their rows: asked for each row whether another has its number, a list of 100,000 took longer than a request may.
        var sharedNumbers = listed.Where(o => o.Occurrence > RecordNumberInUse.Holder).Select(o => new { o.RecordType, o.Number }).Distinct();
        var shared = sharedNumbers.Join(listed, s => s, n => new { n.RecordType, n.Number }, (_, n) => n);
        var visible = shared.Where(n =>
            (n.RecordType == InvolvementOwnerTypes.Incident && incidents.Any(i => i.Id == n.RecordId))
            || (n.RecordType == InvolvementOwnerTypes.Arrest && arrests.Any(a => a.Id == n.RecordId))
            || (n.RecordType == InvolvementOwnerTypes.Citation && citations.Any(c => c.Id == n.RecordId)))
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, n => n.RecordType == InvolvementOwnerTypes.Incident, n => n.RecordId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, n => n.RecordType == InvolvementOwnerTypes.Arrest, n => n.RecordId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, n => n.RecordType == InvolvementOwnerTypes.Citation, n => n.RecordId);
        var (numbers, total, page) = await visible
            .GroupBy(n => new { n.RecordType, n.Number })
            .Where(g => g.Count() > 1)
            .Select(g => new { g.Key.RecordType, g.Key.Number, Count = g.Count() })
            .OrderBy(k => k.RecordType).ThenBy(k => k.Number)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var keys = numbers.Select(n => n.Number).Distinct().ToList();
        var rows = (await visible.Where(n => keys.Contains(n.Number))
            .GroupBy(n => new { n.RecordType, n.Number })
            .Select(g => g.OrderBy(n => n.Occurrence).Take(MostRecords).Select(n => new { n.RecordType, n.Number, n.RecordId, n.Occurrence }).ToList())
            .ToListAsync(cancellationToken)).SelectMany(g => g).ToList();
        var ids = rows.Select(r => r.RecordId).ToList();
        var records = new Dictionary<Guid, DuplicateNumberRecordDto>();
        foreach (var i in await incidents.Where(i => ids.Contains(i.Id))
                     .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum, i.OccurredOn, i.OccurredOnOffsetMinutes, i.ReportedOnUtc, i.ReportedOnOffsetMinutes, i.TimeZoneId, i.Status })
                     .ToListAsync(cancellationToken))
            records[i.Id] = new(i.Id, i.RecordNumber, i.IncidentNum,
                Day(i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId) ?? Day(i.ReportedOnUtc, i.ReportedOnOffsetMinutes, i.TimeZoneId), i.Status);
        foreach (var a in await arrests.Where(a => ids.Contains(a.Id))
                     .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt, a.Status }).ToListAsync(cancellationToken))
            records[a.Id] = new(a.Id, a.RecordNumber, a.ArrestNum, DateOnly.FromDateTime(a.ArrestedAt), a.Status);
        foreach (var c in await citations.Where(c => ids.Contains(c.Id))
                     .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IssueDate, c.IsIssued }).ToListAsync(cancellationToken))
            records[c.Id] = new(c.Id, c.RecordNumber, c.CitationNum, DateOnly.FromDateTime(c.IssueDate), c.IsIssued ? "Issued" : "Draft");

        return new DuplicateNumbersPage(new PagedResult<DuplicateNumberDto>(
            numbers.Select(n => new DuplicateNumberDto(n.RecordType, n.Count,
                    rows.Where(r => r.RecordType == n.RecordType && r.Number == n.Number).OrderBy(r => r.Occurrence)
                        .Select(r => records.GetValueOrDefault(r.RecordId)).OfType<DuplicateNumberRecordDto>().ToList()))
                .ToList(),
            total, page, request.PageSize));
    }

    /// <summary>The day a stored instant fell on where it was entered.</summary>
    private static DateOnly? Day(DateTime? utc, short? offsetMinutes, string? timeZoneId) => utc is not { } at
        ? null
        : DateOnly.FromDateTime(offsetMinutes is { } offset ? at.AddMinutes(offset) : AgencyTimeZone.ToAgencyTime(at, AgencyTimeZone.FromConfigValue(timeZoneId)));
}
