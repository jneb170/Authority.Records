using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// NIBRS over HTTP (roadmap 1.2, PR 6a, <c>Documents/specs/1.2-nibrs-completion.md</c>, "API changes"): an incident's
/// NIBRS view, the incident's own administrative answers (cargo theft, exceptional clearance), the Texas DPS addendum
/// (the family violence override and the Segment 9 sexual assault lines), recording by hand that the state accepted or
/// deleted the incident's report, and the agency's work queue. Each endpoint sends the MediatR request the incident
/// page's NIBRS section sends (<c>IncidentNibrsService</c>), so permissions, validation, the lock and lifecycle rules,
/// the Texas gate and what each reader is shown are the server's. Another agency's incident is a 404.
/// </summary>
/// <remarks>
/// <para><b>Locks.</b> The segment answers (cargo theft, family violence, the Segment 9 lines) follow the NIBRS
/// segments' rules: free on a draft nobody holds, the caller's own lock afterwards (409 <c>record.lock.required</c>,
/// or the lock conflict naming the holder), refused once voided or archived. The exceptional clearance takes no lock
/// and is allowed on a closed incident, but not while another user holds the incident's lock (409
/// <c>record.locked</c>). Recording the state's acceptance or deletion writes the report's state, not the incident, so
/// it takes no lock either.</para>
/// <para><b>Texas only.</b> The <c>/texas</c> routes are a 404 (<c>nibrs.texas.unavailable</c>) for an agency whose
/// state has no DPS addendum, and the view's <c>texas</c> is null for it.</para>
/// <para><b>Who sees what.</b> The view answers what the query gives this reader: an arrestee's details only to a
/// reader who may open its arrests and citations, and the report's <c>currentFingerprint</c> (what an acceptance sends
/// back) only to a holder of <c>nibrs.report</c> who may open every record the report draws on.</para>
/// <para><b>The confirmation number.</b> An acceptance's <c>reference</c> travels in its body only. Its answer is a
/// 204 that does not echo it, and the audit trail scrubs it as typed text (#369): an SSN- or phone-shaped run is
/// replaced. The incident's view returns it as the record keeps it.</para>
/// <para>The NIBRS enumerations are strings over HTTP (<see cref="AddJsonConverters"/>): they reach the API first
/// here. The arrest and citation <c>/nibrs</c> routes and the offense, victim and offender writes come with PR 6b.</para>
/// <para>The request bodies live here, not in <c>ApiContracts.cs</c>, so this item does not edit the API track's
/// shared contracts file.</para>
/// </remarks>
public static class NibrsApiEndpoints
{
    public static RouteGroupBuilder MapNibrsApi(this RouteGroupBuilder api)
    {
        var incident = api.MapGroup("/incidents/{id:guid}/nibrs").WithTags("NIBRS");

        incident.MapGet("/", GetIncidentAsync)
            .WithSummary("The incident's NIBRS report: its segments, administrative answers, arrestees, Texas segments, report status and the check's findings")
            .WithDescription("Needs incident.read. An arrestee's details are given only to a reader who may open its arrests and citations; anyone "
                + "else sees its sequence number, DE 44 and a finding count. texas is null for an agency outside Texas. reportStatus is recomputed "
                + "now; its currentFingerprint is given only to a holder of nibrs.report who may open every arrestee, and is what POST "
                + "/nibrs/acceptance sends back as expectedFingerprint.");
        incident.MapPut("/cargo-theft", SetCargoTheftAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Answer DE 2A Cargo Theft for the incident (null clears the answer)")
            .WithDescription("Needs incident.write. Free on a draft nobody holds; afterwards it needs your lock (409 otherwise).");
        incident.MapPut("/clearance", SetClearanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Clear the incident by exceptional means (DE 4 and DE 5), or replace its exceptional clearance, with the reason")
            .WithDescription("Needs incident.clear, not the lock: allowed on a draft, open or closed incident, refused (409 record.locked) while "
                + "another user holds its lock. code is A to E, date the agency's date of the clearance (not after today), conditionsConfirmed "
                + "must be true and reason is required. An incident whose case is still open is cleared by closing the case (422 "
                + "nibrs.clearance.case-open); one already cleared by arrest on or before the date cannot be (422).");
        incident.MapPost("/clearance/removal", RemoveClearanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove the incident's exceptional clearance (DE 4 back to N), with the reason")
            .WithDescription("Needs incident.clear. The same lock and lifecycle rules as setting it.");

        incident.MapPut("/texas/family-violence", SetTexasFamilyViolenceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Override the Texas family violence indicator (DPS T2); null returns to the value derived from the relationships")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules apply.");
        incident.MapPost("/texas/sexual-assault", AddTexasSexOffenseAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a Texas sexual assault (DPS Segment 9) line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. 201 with the line's id. One line per "
                + "victim and offender (422 nibrs.texas.duplicate-line). extended is required with codes 03, 06 or 08, and its blank fields take "
                + "the matching NIBRS victim's and offender's values.");
        incident.MapPut("/texas/sexual-assault/{lineId:guid}", UpdateTexasSexOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a Texas sexual assault line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules "
                + "apply. Every field is replaced, except that blank extended fields take the matching NIBRS victim's and offender's values, as "
                + "on adding. A line that is not on the incident is a 404.");
        incident.MapDelete("/texas/sexual-assault/{lineId:guid}", RemoveTexasSexOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a Texas sexual assault line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules "
                + "apply. A line that is not on the incident is a 404.");

        incident.MapPost("/acceptance", RecordAcceptanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the state accepted the incident's report as shown")
            .WithDescription("Needs nibrs.report and the right to open every arrest and citation the report draws on. expectedFingerprint is the "
                + "reportStatus.currentFingerprint you were shown: a report changed since is a 409 concurrency, and nothing is recorded. acceptedOn "
                + "is not after today; reference, the state's confirmation number, is optional (at most 50 characters). A report not reported now "
                + "(a draft, voided, no Group A offense) is a 422. Takes no lock. The answer carries nothing: read GET /nibrs again.");
        incident.MapPost("/deletion", RecordDeletionAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the state deleted the incident's report")
            .WithDescription("Needs nibrs.report. For a report the state accepted (422 when it never did, or deleted it already); a deleted or voided "
                + "incident's report is the usual case. deletedOn is not after today. Takes no lock.");

        api.MapGet("/nibrs/queue", QueueAsync).WithTags("NIBRS")
            .WithSummary("One page of the NIBRS work queue: accepted reports now changed (resubmit) or needing deletion, newest change first")
            .WithDescription("Needs nibrs.report. Lists, and counts, only reports whose record you may read (incident.read, arrest.read, "
                + "citation.read). status is ChangedSinceAcceptance or DeletionNeeded, or both when left out (any other is a 400). "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        return incident;
    }

    /// <summary>
    /// The NIBRS enumerations as strings over HTTP only (the API skill, "Enums"): they reach the API first here, and the
    /// audit trail and the outbox keep their numbers. <see cref="NibrsMappingKind"/> is not one: it reached the API
    /// earlier as a number (<c>ChargeDto</c>).
    /// </summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportStatus>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportSourceKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportType>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsFindingSeverity>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsArrestSourceKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsOffenseGroup>());
    }

    private static Task<IncidentNibrsDto> GetIncidentAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentNibrsQuery(id), ct);

    private static Task<IResult> SetCargoTheftAsync(
        Guid id, SetCargoTheftRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetIncidentCargoTheftCommand(id, request.CargoTheft), id, sender, users, user, ct);

    private static Task<IResult> SetClearanceAsync(
        Guid id, SetExceptionalClearanceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetExceptionalClearanceCommand(
            id, request.Code ?? string.Empty, request.Date ?? default, request.ConditionsConfirmed ?? false, request.Reason ?? string.Empty),
            id, sender, users, user, ct);

    private static Task<IResult> RemoveClearanceAsync(
        Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new RemoveExceptionalClearanceCommand(id, request.Reason ?? string.Empty), id, sender, users, user, ct);

    private static Task<IResult> SetTexasFamilyViolenceAsync(
        Guid id, SetTexasFamilyViolenceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetTexasFamilyViolenceCommand(id, request.Override), id, sender, users, user, ct);

    private static Task<IResult> AddTexasSexOffenseAsync(
        Guid id, TexasSexOffenseLine line, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            var lineId = await sender.Send(new AddTexasSexOffenseCommand(id, line), ct);
            return TypedResults.Created($"{ApiRoutes.V1}/incidents/{id}/nibrs/texas/sexual-assault/{lineId}", new CreatedItemResponse(lineId));
        }, sender, users, user, ct);

    private static Task<IResult> UpdateTexasSexOffenseAsync(
        Guid id, Guid lineId, TexasSexOffenseLine line, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new UpdateTexasSexOffenseCommand(id, lineId, line), id, sender, users, user, ct);

    private static Task<IResult> RemoveTexasSexOffenseAsync(
        Guid id, Guid lineId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new RemoveTexasSexOffenseCommand(id, lineId), id, sender, users, user, ct);

    // The source is the route's incident; the page records acceptance and deletion of the incident's own report only.
    private static async Task<IResult> RecordAcceptanceAsync(Guid id, RecordNibrsAcceptanceRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Incident, id, request.ExpectedFingerprint ?? string.Empty, request.AcceptedOn ?? default, request.Reference), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RecordDeletionAsync(Guid id, RecordNibrsDeletionRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, id, request.DeletedOn ?? default), ct);
        return TypedResults.NoContent();
    }

    private static Task<PagedResult<NibrsWorkQueueItemDto>> QueueAsync([AsParameters] NibrsQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsWorkQueueQuery(parameters.Status, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    /// <summary>A segment write that answers nothing: 204, or the refusal <see cref="LockedAsync"/> gives it.</summary>
    private static Task<IResult> WriteAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        LockedAsync(id, async () =>
        {
            await sender.Send(command, ct);
            return TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>
    /// Sends a write to the incident's NIBRS segments: a lock refusal is the 409 naming the holder
    /// (<see cref="ApiRecordWrites.LockConflictAsync"/>), as for the incident's own save, and a Segment 9 line the route
    /// names that is not on the incident a 404, as a child the route names under its parent is. Any other refusal is
    /// mapped by <see cref="ApiProblems"/>, the Texas gate included.
    /// </summary>
    private static async Task<IResult> LockedAsync(
        Guid id, Func<Task<IResult>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, IncidentApiEndpoints.Locked(id, sender), sender, users, user, ct);
        }
        catch (DomainException ex) when (ex.Code == Incident.TexasSexOffenseNotFoundCode)
        {
            return ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found", ex.Message);
        }
    }
}

/// <summary>NIBRS DE 2A Cargo Theft: true (Y), false (N), or null to clear the answer.</summary>
public sealed record SetCargoTheftRequest(bool? CargoTheft);

/// <summary>An exceptional clearance (DE 4 and DE 5), as <c>SetExceptionalClearanceCommand</c> takes it.</summary>
/// <param name="Code">DE 4: A Death of Offender, B Prosecution Declined, C In Custody of Other Jurisdiction, D Victim Refused to Cooperate, E Juvenile/No Custody.</param>
/// <param name="Date">DE 5, the agency's date the incident was cleared (<c>2026-11-20</c>), not after today.</param>
/// <param name="ConditionsConfirmed">The user confirmed the four conditions: the offender is identified, there is probable cause to arrest, charge and prosecute, the offender's location is known, and a reason outside the agency's control prevents the arrest. Must be true.</param>
/// <param name="Reason">What the conditions rest on, or why an earlier clearance is replaced; at most 500 characters.</param>
public sealed record SetExceptionalClearanceRequest(string? Code, DateOnly? Date, bool? ConditionsConfirmed, string? Reason);

/// <summary>The Texas family violence indicator (DPS T2) as the officer sets it, or null to use the value derived from the relationships.</summary>
public sealed record SetTexasFamilyViolenceRequest(bool? Override);

/// <summary>That the state accepted the incident's report as shown.</summary>
/// <param name="ExpectedFingerprint">The report's <c>currentFingerprint</c> as you were shown it.</param>
/// <param name="AcceptedOn">The date the state accepted it (<c>2026-11-20</c>), not after today.</param>
/// <param name="Reference">The state's confirmation number, optional, at most 50 characters.</param>
public sealed record RecordNibrsAcceptanceRequest(string? ExpectedFingerprint, DateOnly? AcceptedOn, string? Reference = null)
{
    /// <summary>Never prints the confirmation number, which the audit trail scrubs as typed text (#369).</summary>
    public override string ToString() =>
        $"{nameof(RecordNibrsAcceptanceRequest)} {{ AcceptedOn = {AcceptedOn:yyyy-MM-dd}, Reference = {(Reference is null ? "null" : "provided")} }}";
}

/// <summary>That the state deleted the incident's report.</summary>
/// <param name="DeletedOn">The date the state deleted it (<c>2026-11-20</c>), not after today.</param>
public sealed record RecordNibrsDeletionRequest(DateOnly? DeletedOn);

/// <summary>The NIBRS work queue's filter and page as query string values. Every one is optional.</summary>
/// <param name="Status">ChangedSinceAcceptance or DeletionNeeded; both when left out.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsQueueParameters(NibrsReportStatus? Status = null, int? Page = null, int? PageSize = null);
