using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The people on an incident over HTTP (1.25 slice F, first part): who is on the report in which role, with the
/// report's copy of each, and the arrestees and cited people of its linked arrests and citations. Each route sends the
/// request the classic incident page's persons section sent (removed in classic retirement B4), so the report's status rules
/// (a voided or archived incident takes no change, and a closed one keeps its copies), the agency's roles and the audit
/// are the commands'.
/// </summary>
/// <remarks>
/// <para>The commands take no lock: the report's links are records of their own. The page offers them only while the
/// user edits the incident (and so holds its lock); over HTTP a person may be changed while another user edits it, as
/// the incident's property may. The review freeze still holds an approved or pending report, and the report's status
/// rules are the commands'. Linking a name, and refreshing the report's copy from it, need <c>name.read</c>: both copy
/// the name record's details into the report, which the page's name picker and Refresh button read.</para>
/// <para>The routes name the incident, and the commands are keyed by the entry alone, so an entry that is not on that
/// incident is a 404. A record the body names that is not there (the name, the role) is a 422.</para>
/// </remarks>
internal static class ReportPersonApiEndpoints
{
    public static RouteGroupBuilder MapReportPersonApi(this RouteGroupBuilder api)
    {
        var persons = api.MapGroup("/incidents/{id:guid}/persons").WithTags("Incidents");

        persons.MapGet("/", ListAsync).Produces<ReportPersonsDto>()
            .WithSummary("The people on the incident, by role then number, with the report's copy of each, and its linked arrests' and citations' people")
            .WithDescription("people are linked to the report in a role (roles of the agency's NameInvolvementRole picklist); snapshot is "
                + "the report's copy of the person, and nameRecordDiffers says the name record has changed since. arrestees are read from "
                + "the incident's linked arrests and citations of your agency that you may read.");
        persons.MapPost("/", LinkAsync).Produces<LinkPersonResponse>(StatusCodes.Status201Created).Produces<LinkPersonResponse>()
            .WithSummary("Put a person from the name index on the incident in a role; 201 with the entry's id")
            .WithDescription("Needs name.read: the report copies the name record's details. The same name in the same role again is a 200 "
                + "with the existing entry's id and linkedToExisting. The person's age is reckoned on the report's own date, as on the "
                + "page. A name or role in the body that is not there is a 422. Refused on a voided or archived incident.");
        persons.MapPut("/{involvementId:guid}", UpdateAsync).Produces<InvolvementIdResponse>()
            .WithSummary("Save the person's row: role, statement taken, estimated age and the description at the time; 200 with the entry's id")
            .WithDescription("Replaces every field, as the page's row does. A role change moves the person, with the rest, to a new entry "
                + "in the new role with the next number (a new id); otherwise the id is kept. expectedVersion is the incidentVersion "
                + "the row was read with: a save over a newer version of the incident (one a victim's pseudonym was withdrawn from "
                + "since, say) is a 409 concurrency. Left out, it is not checked.");
        persons.MapPost("/{involvementId:guid}/refresh", RefreshAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace the report's copy of the person with the name record as it is now")
            .WithDescription("Needs name.read. Refused once the incident is closed or archived (it keeps what it said), and when the name "
                + "record was deleted.");
        persons.MapDelete("/{involvementId:guid}", RemoveAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the person off the incident (kept as history); the number is not reused");

        return api;
    }

    /// <summary>
    /// The incident first: the persons query answers an empty list for a report the caller cannot see, which would
    /// read as a report with nobody on it. A deleted incident still reads, and the persons query still lists its people,
    /// but it has no persons section (the page hides it), so it is a 404 on every route.
    /// </summary>
    private static async Task<bool> IncidentThereAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetIncidentByIdQuery(id), ct) is { IsDeleted: false };

    private static async Task<IResult> ListAsync(Guid id, ISender sender, CancellationToken ct) =>
        await IncidentThereAsync(id, sender, ct)
            ? TypedResults.Ok(await sender.Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, id), ct))
            : ApiProblems.NotFound("incident");

    private static async Task<IResult> LinkAsync(Guid id, LinkPersonRequest request, ISender sender, CancellationToken ct)
    {
        // Read first, so that a missing incident is the route's 404 and the entries already there are known. The command
        // is always sent, so its permissions, the report's status rules and the audit apply to a repeat as to a new link.
        if (!await IncidentThereAsync(id, sender, ct))
            return ApiProblems.NotFound("incident");
        var before = await sender.Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, id), ct);

        return await ReferencingAsync(async () =>
        {
            // No date of involvement: the page sends none, so the person's age follows the report's own date when it is
            // corrected (1.25 slice F review).
            var involvementId = await sender.Send(new LinkNameInvolvementCommand(
                InvolvementOwnerTypes.Incident, id, request.NameId ?? Guid.Empty, request.RoleId ?? Guid.Empty, InvolvedOn: null), ct);
            // No route reads one entry: it is on the incident's persons list, which has no Location to give.
            return before.People.Any(p => p.InvolvementId == involvementId)
                ? TypedResults.Ok(new LinkPersonResponse(involvementId, LinkedToExisting: true))
                : TypedResults.Created((string?)null, new LinkPersonResponse(involvementId, LinkedToExisting: false));
        });
    }

    private static async Task<IResult> UpdateAsync(Guid id, Guid involvementId, UpdateReportPersonRequest request, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        return await ReferencingAsync(async () => TypedResults.Ok(new InvolvementIdResponse(await sender.Send(new UpdateReportPersonCommand(
            involvementId, request.RoleId ?? Guid.Empty, request.StatementTaken, request.EstimatedAgeLow, request.EstimatedAgeHigh,
            request.DescriptionAtTime, request.ExpectedVersion), ct))));
    }

    private static async Task<IResult> RefreshAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        await sender.Send(new RefreshReportPersonCommand(involvementId), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemoveAsync(Guid id, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (await NotOnIncidentAsync(id, involvementId, sender, ct) is { } missing)
            return missing;

        // The index type is the page's: a person, never a location or property entry through this route.
        await sender.Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, involvementId), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The commands are keyed by the entry alone. The route names the incident too, so an entry that is not a person on
    /// that incident (another report's, another agency's, a property or location entry, or one already taken off) is a
    /// 404 rather than a change to a record the route does not name. The reads are the incident's (deleted or not there:
    /// 404) and the page's own persons query.
    /// </summary>
    private static async Task<IResult?> NotOnIncidentAsync(Guid incidentId, Guid involvementId, ISender sender, CancellationToken ct)
    {
        if (!await IncidentThereAsync(incidentId, sender, ct))
            return ApiProblems.NotFound("incident");

        var persons = await sender.Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId), ct);
        return persons.People.Any(p => p.InvolvementId == involvementId)
            ? null
            : ApiProblems.NotFound("person on this incident");
    }

    /// <summary>
    /// Sends a command whose route's records are known to be there: a "not found" it throws is about an id the body
    /// names (the name to link, the role), a 422 rather than the route's 404.
    /// </summary>
    private static async Task<IResult> ReferencingAsync(Func<Task<IResult>> send)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (ApiProblems.ForReferencedRecord(ex) is not null)
        {
            return ApiProblems.ForReferencedRecord(ex)!;
        }
    }
}

/// <summary>A person from the name index, put on the report in a role (an item of the agency's NameInvolvementRole picklist).</summary>
public sealed record LinkPersonRequest(Guid? NameId, Guid? RoleId);

/// <summary>
/// The entry a link ended on. <see cref="LinkedToExisting"/> is true (and the answer a 200, not a 201) when the name was
/// already on the report in that role: the existing entry is answered unchanged.
/// </summary>
public sealed record LinkPersonResponse(Guid InvolvementId, bool LinkedToExisting);

/// <summary>A person's row on the report, every field replaced, as the page's row saves it.</summary>
/// <param name="ExpectedVersion">
/// The <c>incidentVersion</c> the row was read with (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>, as after a victim's pseudonym is withdrawn: reload the row and make the change again.
/// </param>
public sealed record UpdateReportPersonRequest(
    Guid? RoleId,
    bool? StatementTaken,
    int? EstimatedAgeLow,
    int? EstimatedAgeHigh,
    string? DescriptionAtTime,
    Guid? ExpectedVersion = null)
{
    // The description is free text about a person: it stays out of logs.
    public override string ToString() =>
        $"{nameof(UpdateReportPersonRequest)} {{ RoleId = {RoleId}, StatementTaken = {StatementTaken}, EstimatedAgeLow = {EstimatedAgeLow}, EstimatedAgeHigh = {EstimatedAgeHigh} }}";
}
