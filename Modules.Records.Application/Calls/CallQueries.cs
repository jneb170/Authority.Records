using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

// The calls for service (roadmap 1G.0 PR 5a, D10, D11). Every read goes through WhereVisibleTo, so a call its reader may not
// see is not listed, not counted and not found. The caller and the remarks leave only by GetCallRemarksQuery.

/// <summary>
/// One page of the agency's calls for service, filtered and sorted, newest received first unless asked. Every filter is
/// optional. It searches what dispatch sent of the call itself, never the caller or the remarks (D11).
/// </summary>
/// <param name="Search">Ignoring case, in the call number, the report number dispatch issued, the address and the place name.</param>
/// <param name="ReceivedFrom">Calls dispatch received on or after this day of the agency's calendar.</param>
/// <param name="ReceivedTo">Calls dispatch received on or before this day of the agency's calendar.</param>
/// <param name="MineOnly">Calls whose officer, by the connection's officer crosswalk, is the reader.</param>
/// <param name="IncidentId">Calls a report was started from: this report.</param>
/// <param name="HasReport">Calls with (true) or without (false) a report that is not deleted.</param>
[RequiresPermission(Permissions.CallRead)]
[Audited(AuditKind.List)]
public sealed record GetCallsPageQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? Search = null,
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    bool MineOnly = false,
    Guid? UnitId = null,
    Guid? IncidentId = null,
    CallReportNeed? ReportNeed = null,
    bool? HasReport = null,
    [property: AuditKeep] string SortField = CallSortFields.Received,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<CallListItemDto>>
{
    /// <summary>The page only: a search can be an address.</summary>
    public override string ToString() => $"{nameof(GetCallsPageQuery)} {{ PageNumber = {PageNumber}, PageSize = {PageSize} }}";
}

/// <summary>The columns the calls list sorts by.</summary>
public static class CallSortFields
{
    public const string Received = "received";
    public const string CallNumber = "num";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Received, CallNumber };
}

/// <summary>One call, with the reports started from it. Null when the caller may not see it, or there is none.</summary>
[RequiresPermission(Permissions.CallRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.CallForService, SubjectKey = nameof(CallId))]
public sealed record GetCallQuery(Guid CallId) : IRequest<CallDto?>;

/// <summary>
/// The caller and the remarks of one call (D11), in a request and an audit row of their own. Needs <c>call.remarks</c>, and the
/// call visible to the reader as <see cref="GetCallQuery"/> decides it. Null when it is not, or there is none.
/// </summary>
[RequiresPermission(Permissions.CallRemarks)]
[Audited(AuditKind.View, Subject = AuditSubjects.CallForService, SubjectKey = nameof(CallId))]
public sealed record GetCallRemarksQuery(Guid CallId) : IRequest<CallRemarksDto?>;

public sealed class GetCallsPageQueryValidator : AbstractValidator<GetCallsPageQuery>
{
    public const int SearchMaxLength = 100;

    public GetCallsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Search).MaximumLength(SearchMaxLength);
        RuleFor(x => x.SortField).Must(CallSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.ReportNeed).IsInEnum().When(x => x.ReportNeed is not null);
        // A day either side of the calendar's ends has no next day to stop at.
        RuleFor(x => x.ReceivedFrom).Must(InRange).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.ReceivedTo).Must(InRange).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.ReceivedTo).GreaterThanOrEqualTo(x => x.ReceivedFrom)
            .When(x => x.ReceivedFrom is not null && x.ReceivedTo is not null)
            .WithMessage("The last day is before the first.");
    }

    private static bool InRange(DateOnly? date) => date is null || date.Value.Year is >= 1900 and <= 9000;
}

public sealed class GetCallsPageHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetCallsPageQuery, PagedResult<CallListItemDto>>
{
    public async Task<PagedResult<CallListItemDto>> Handle(GetCallsPageQuery request, CancellationToken cancellationToken)
    {
        var query = db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db);
        // A report that is not deleted: the incidents' own filter leaves a deleted one out.
        var reports = db.CallIncidentLinks.Where(l => db.Incidents.Any(i => i.Id == l.IncidentId));

        if (request.ReceivedFrom is not null || request.ReceivedTo is not null)
        {
            var zone = await CallDays.ZoneAsync(db, tenant.GetAgencyId(), cancellationToken);
            if (request.ReceivedFrom is { } from)
            {
                var start = CallDays.StartUtc(from, zone);
                query = query.Where(c => c.CallReceivedUtc >= start);
            }
            if (request.ReceivedTo is { } to)
            {
                var end = CallDays.StartUtc(to.AddDays(1), zone);
                query = query.Where(c => c.CallReceivedUtc < end);
            }
        }
        if (request.MineOnly)
        {
            var me = tenant.GetUserId();
            query = me == Guid.Empty ? query.Where(_ => false) : query.Where(c => c.OfficerUserId == me);
        }
        if (request.UnitId is { } unitId)
            query = query.Where(c => c.UnitId == unitId);
        if (request.IncidentId is { } incidentId)
            query = query.Where(c => db.CallIncidentLinks.Any(l => l.CallId == c.Id && l.IncidentId == incidentId));
        if (request.ReportNeed is { } need)
            query = query.Where(c => c.ReportNeed == need);
        if (request.HasReport is { } has)
            query = query.Where(c => reports.Any(l => l.CallId == c.Id) == has);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(c => c.CallNumber.ToLower().Contains(term)
                                     || (c.DispatchReportNumber != null && c.DispatchReportNumber.ToLower().Contains(term))
                                     || (c.Address != null && c.Address.ToLower().Contains(term))
                                     || (c.PlaceName != null && c.PlaceName.ToLower().Contains(term)));
        }

        var ordered = (request.SortField, request.SortDescending) switch
        {
            (CallSortFields.CallNumber, false) => query.OrderBy(c => c.CallNumber).ThenBy(c => c.Id),
            (CallSortFields.CallNumber, true) => query.OrderByDescending(c => c.CallNumber).ThenByDescending(c => c.Id),
            (_, false) => query.OrderBy(c => c.CallReceivedUtc).ThenBy(c => c.Id),
            (_, true) => query.OrderByDescending(c => c.CallReceivedUtc).ThenByDescending(c => c.Id),
        };
        var (items, total, page) = await ordered
            .Select(c => new CallListItemDto(
                c.Id, c.CallNumber, c.DispatchReportNumber, c.CallReceivedUtc, c.ClearedUtc, c.TypeReceived, c.TypeClosed, c.Priority,
                c.Address, c.PlaceName, c.City, c.Units, c.Officers, c.Disposition, c.ReportNeed, c.HasCaller, c.HasRemarks,
                reports.Count(l => l.CallId == c.Id)))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<CallListItemDto>(items, total, page, request.PageSize);
    }
}

public sealed class GetCallHandler(IApplicationDbContext db, IUserLookupService users) : IRequestHandler<GetCallQuery, CallDto?>
{
    public async Task<CallDto?> Handle(GetCallQuery request, CancellationToken cancellationToken)
    {
        var call = await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db)
            .FirstOrDefaultAsync(c => c.Id == request.CallId, cancellationToken);
        if (call is null)
            return null;

        var connection = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.Id == call.ConnectionId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        var unit = call.UnitId is { } unitId
            ? await db.OrgUnits.AsNoTracking().Where(u => u.Id == unitId && u.AgencyId == call.AgencyId).Select(u => u.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        // The reader may read every report the call is linked to, or it would not be here (WhereVisibleTo).
        var reports = await (
                from link in db.CallIncidentLinks.AsNoTracking()
                join incident in db.Incidents.AsNoTracking() on link.IncidentId equals incident.Id
                where link.CallId == call.Id
                orderby link.LinkedAtUtc, incident.RecordNumber
                select new { incident.Id, incident.RecordNumber, incident.IncidentNum, incident.Status, link.LinkedAtUtc, link.LinkedByUserId })
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            reports.Select(r => r.LinkedByUserId).Where(id => id != Guid.Empty).Concat(call.OfficerUserId is { } officer ? [officer] : Array.Empty<Guid>()).Distinct(), cancellationToken);

        return new CallDto(
            call.Id, call.ConnectionId, connection ?? string.Empty, call.CallNumber, call.SourceCallId, call.DispatchReportNumber,
            call.CallReceivedUtc, call.DispatchedUtc, call.EnrouteUtc, call.ArrivedUtc, call.ClearedUtc,
            call.TypeReceived, call.TypeClosed, call.Priority, call.Address, call.PlaceName, call.City,
            call.Units, call.UnitId, unit, call.Officers, call.OfficerUserId,
            call.OfficerUserId is { } by ? names.GetValueOrDefault(by) ?? "A former user" : null,
            call.Disposition, call.ReportNeed, call.HasCaller, call.HasRemarks, call.FirstHeldUtc, call.LastChangedUtc,
            reports.Select(r => new CallReportDto(
                r.Id, r.RecordNumber, r.IncidentNum, r.Status.ToString(), r.LinkedAtUtc,
                r.LinkedByUserId == Guid.Empty ? null : names.GetValueOrDefault(r.LinkedByUserId) ?? "A former user")).ToList());
    }
}

public sealed class GetCallRemarksHandler(IApplicationDbContext db, IFieldProtector protector) : IRequestHandler<GetCallRemarksQuery, CallRemarksDto?>
{
    public async Task<CallRemarksDto?> Handle(GetCallRemarksQuery request, CancellationToken cancellationToken)
    {
        var call = await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db)
            .Where(c => c.Id == request.CallId).Select(c => new { c.Id, c.AgencyId }).FirstOrDefaultAsync(cancellationToken);
        if (call is null)
            return null;
        var stored = await db.CallRemarks.AsNoTracking()
            .Where(r => r.CallId == call.Id && r.AgencyId == call.AgencyId).Select(r => r.Protected).FirstOrDefaultAsync(cancellationToken);
        if (stored is null)
            return new CallRemarksDto(call.Id, null, null, null, null);

        var opened = await protector.RevealAsync(stored, CallRemarks.ProtectionContext(call.Id), cancellationToken);
        try
        {
            var content = CallRemarksContent.FromJson(opened);
            return new CallRemarksDto(call.Id, content.CallerName, content.CallerPhone, content.CallerAddress, content.Remarks);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(opened);
        }
    }
}

/// <summary>The days of the agency's calendar as instants.</summary>
internal static class CallDays
{
    /// <summary>The agency's own time zone, as the inbound worker reads a call's times in it.</summary>
    public static async Task<TimeZoneInfo> ZoneAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        AgencyTimeZone.FromConfigValue((await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.TimeZoneId));

    /// <summary>When <paramref name="day"/> begins in <paramref name="zone"/>.</summary>
    public static DateTime StartUtc(DateOnly day, TimeZoneInfo zone) =>
        InterfaceMappingRunner.ToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);
}
