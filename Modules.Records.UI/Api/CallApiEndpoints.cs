using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// The calls for service dispatch sent (roadmap 1G.0 PR 5a, D10 to D12; <c>Documents/specs/1G.0-interface-engine.md</c>): the
/// list, a call, its caller and remarks, and a report started from it. A call is dispatch's record: no route changes one.
/// </summary>
/// <remarks>
/// <para>Who sees a call is decided in every request (D11): <c>call.read</c>; for a call that has reports, every one of them
/// readable; and for a type of call the agency's crosswalk does not answer as general, juvenile records. A call the caller may
/// not see is left out of the list and its count, and is a 404 by its id.</para>
/// <para>The caller and the remarks have a route of their own (<c>GET /calls/{id}/remarks</c>, <c>call.remarks</c>), each
/// reading audited; every other answer says only whether dispatch sent them. An address or a call number is searched by a
/// POST, so it never travels in a URL.</para>
/// </remarks>
public static class CallApiEndpoints
{
    public static RouteGroupBuilder MapCallApi(this RouteGroupBuilder api)
    {
        var calls = api.MapGroup("/calls").WithTags("Calls");

        calls.MapGet("/", ListAsync).Produces<PagedResult<CallListItemDto>>()
            .WithSummary("One page of the agency's calls for service, filtered and sorted")
            .WithDescription("Needs call.read. Every filter is optional: receivedFrom and receivedTo are days of the agency's calendar, mine "
                + "keeps the calls whose officer is you, unitId and incidentId those of a unit of ours and of a report, reportNeed what "
                + "dispatch's disposition says of a report, hasReport the calls with or without one. sort is received (the default) or num; "
                + "newest first unless descending=false. hasCaller and hasRemarks say what dispatch sent, never what it says. A search by "
                + "number or address is POST /calls/search. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        calls.MapPost("/search", SearchAsync).Produces<PagedResult<CallListItemDto>>()
            .WithSummary("The calls list, with its filters in the body: what to send to search by a call number or an address")
            .WithDescription("The same filters, limits and answer as GET /calls, and search: the call number, the report number dispatch "
                + "issued, the address or the place name, ignoring case. The caller and the remarks are never searched. Nothing is changed.");
        calls.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetCallQuery(id), ct) is { } call ? TypedResults.Ok(call) : NotFound())
            .Produces<CallDto>()
            .WithSummary("One call for service, with the reports started from it")
            .WithDescription("Needs call.read. Dispatch's values as sent; a newer message from dispatch replaces them. officerName and "
                + "unitName are who and what of ours the connection's crosswalks say they are.");
        calls.MapGet("/{id:guid}/remarks", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetCallRemarksQuery(id), ct) is { } remarks ? TypedResults.Ok(remarks) : NotFound())
            .Produces<CallRemarksDto>()
            .WithSummary("A call's caller and remarks")
            .WithDescription("Needs call.remarks, and the call visible to you. Remarks can hold criminal justice information and a caller's "
                + "identity is confidential: each reading is recorded in the audit log, and nothing of them is copied into a report.");
        calls.MapPost("/{id:guid}/reports", StartReportAsync).Produces<IncidentDto>(StatusCodes.Status201Created)
            .WithSummary("Start a report from a call (201 with the draft incident)")
            .WithDescription("Needs incident.write, and the call visible to you. The body is what POST /incidents takes. The incident number "
                + "comes from the agency's own sequence; cfsNum left blank is the call's number, and reportedOn left out is when dispatch "
                + "received the call. The report is linked to the call in the same save. A call may have several reports. Counts toward a "
                + "demo visitor's records as any new incident.");

        return api;
    }

    private static Task<PagedResult<CallListItemDto>> ListAsync([AsParameters] CallListParameters parameters, ISender sender, CancellationToken ct) =>
        PageAsync(parameters, search: null, sender, ct);

    private static Task<PagedResult<CallListItemDto>> SearchAsync(CallSearchRequest? filters, ISender sender, CancellationToken ct) =>
        PageAsync((filters ?? new()).ToParameters(), filters?.Search, sender, ct);

    private static Task<PagedResult<CallListItemDto>> PageAsync(CallListParameters parameters, string? search, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCallsPageQuery(
            string.IsNullOrWhiteSpace(search) ? null : search,
            parameters.ReceivedFrom,
            parameters.ReceivedTo,
            parameters.Mine ?? false,
            parameters.UnitId,
            parameters.IncidentId,
            parameters.ReportNeed,
            parameters.HasReport,
            parameters.Sort ?? CallSortFields.Received,
            parameters.Descending ?? true,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> StartReportAsync(
        Guid id, CreateIncidentRequest request, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var recordNumber = await sender.Send(new CreateIncidentCommand(request.ToDetails(), request.ReportedOn?.UtcDateTime, id, EntryTypeId: request.EntryTypeId), ct);

        // The create has happened: whatever the read-back says, answer 201 so a client does not create it twice.
        var incident = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetIncidentByRecordNumberQuery(recordNumber), ct));
        return incident is null
            ? TypedResults.Created((string?)null, new CreatedRecordResponse(recordNumber))
            : TypedResults.Created(links.GetPathByName(http, IncidentApiEndpoints.GetRouteName, new { id = incident.Id }), incident);
    }

    private static IResult NotFound() => ApiProblems.NotFound("call");

    /// <summary>The calls' enumerations as strings, for HTTP only.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options) =>
        options.Converters.Add(new JsonStringEnumConverter<CallReportNeed>());
}

/// <summary>The calls list's filters, sort and page, in the query string of <c>GET /calls</c>. Every one is optional.</summary>
public sealed record CallListParameters(
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    bool? Mine = null,
    Guid? UnitId = null,
    Guid? IncidentId = null,
    CallReportNeed? ReportNeed = null,
    bool? HasReport = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>The body of <c>POST /calls/search</c>: the list's filters, and <paramref name="Search"/>, which only a body carries.</summary>
/// <param name="Search">The call number, the report number dispatch issued, the address or the place name, ignoring case.</param>
public sealed record CallSearchRequest(
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    bool? Mine = null,
    Guid? UnitId = null,
    Guid? IncidentId = null,
    CallReportNeed? ReportNeed = null,
    bool? HasReport = null,
    string? Sort = null,
    bool? Descending = null,
    int? Page = null,
    int? PageSize = null,
    string? Search = null)
{
    public CallListParameters ToParameters() =>
        new(ReceivedFrom, ReceivedTo, Mine, UnitId, IncidentId, ReportNeed, HasReport, Sort, Descending, Page, PageSize);
}
