using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Abstractions;
using System.Security.Claims;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's structure (roadmap 1.3): units, shifts and who is assigned where, and modules limited to units. Reading
/// the units and shifts needs <c>config.read</c> (pickers use them); everything else needs <c>admin.org</c>, except
/// limiting a module, which is a question of who can do what and needs <c>admin.roles</c>, and moving a record to another
/// unit, which needs the record's write permission. Dates are agency-local
/// calendar dates (<c>yyyy-MM-dd</c>); an assignment's end date is its last day.
/// </summary>
public static class OrganizationApiEndpoints
{
    private const string StaleAssignments = "409, concurrency, when any assignment of the user's changed since expectedVersion: read them again. ";

    public static RouteGroupBuilder MapOrganizationApi(this RouteGroupBuilder api)
    {
        var units = api.MapGroup("/units").WithTags("Organization");
        units.MapGet("/", (bool? includeInactive, ISender sender, CancellationToken ct) =>
                sender.Send(new GetOrgUnitsQuery(includeInactive ?? false), ct))
            .WithSummary("The agency's units, parents before children");
        units.MapPost("/", async (CreateOrgUnitRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new CreateOrgUnitCommand(body.Name ?? "", body.Code, Required(body.Kind, "kind"), body.TypeLabel, body.ParentId), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(id));
            })
            .WithSummary("Add a unit, under a parent or at the top");
        units.MapPut("/{id:guid}", async (Guid id, UpdateOrgUnitRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new UpdateOrgUnitCommand(
                    id, body.Name ?? "", body.Code, Required(body.Kind, "kind"), body.TypeLabel, body.ParentId, body.ExpectedVersion,
                    body.ConfirmRestrictedAccess), ct)))
            .WithSummary("Rename, recode, re-kind or move a unit")
            .WithDescription("Replaces every field. A parentId of null moves the unit to the top. Send back the version the list returned. "
                + ApiProblems.ConfirmationNote);
        units.MapPost("/{id:guid}/deactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeactivateOrgUnitCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Deactivate a unit (refused while units beneath it are active or people are assigned to it)");
        units.MapPost("/{id:guid}/reactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ReactivateOrgUnitCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Reactivate a unit");
        units.MapPost("/defaults", async (ISender sender, CancellationToken ct) =>
                new SeededResponse(await sender.Send(new SeedDefaultOrgUnitsCommand(), ct)))
            .WithSummary("Create the default investigative units, when the agency has no units yet");
        units.MapGet("/{id:guid}/members", (Guid id, DateOnly? on, bool? includeUnitsBeneath, ISender sender, CancellationToken ct) =>
                sender.Send(new GetUnitMembersQuery(id, on, includeUnitsBeneath ?? false), ct))
            .WithSummary("Who is assigned to the unit on a date (today when left out)");

        var shifts = api.MapGroup("/shifts").WithTags("Organization");
        shifts.MapGet("/", (bool? includeInactive, ISender sender, CancellationToken ct) =>
                sender.Send(new GetShiftsQuery(includeInactive ?? false), ct))
            .WithSummary("The agency's shifts, by start time");
        shifts.MapPost("/", async (ShiftRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new CreateShiftCommand(
                    body.Name ?? "", TimeOfDay(body.StartsAt, "startsAt"), TimeOfDay(body.EndsAt, "endsAt")), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(id));
            })
            .WithSummary("Add a shift (an end before the start crosses midnight)");
        shifts.MapPut("/{id:guid}", async (Guid id, UpdateShiftRequest body, ISender sender, CancellationToken ct) =>
                new VersionResponse(await sender.Send(new UpdateShiftCommand(
                    id, body.Name ?? "", TimeOfDay(body.StartsAt, "startsAt"), TimeOfDay(body.EndsAt, "endsAt"), body.ExpectedVersion), ct)))
            .WithSummary("Rename or retime a shift");
        shifts.MapPost("/{id:guid}/deactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeactivateShiftCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Deactivate a shift (refused while people are assigned to it)");
        shifts.MapPost("/{id:guid}/reactivate", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ReactivateShiftCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Reactivate a shift");

        var personnel = api.MapGroup("/personnel").WithTags("Organization");
        personnel.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetPersonnelQuery(), ct))
            .WithSummary("The agency's users with their primary unit today, unassigned users included")
            .WithDescription("unitEndsOn is the nearest last day, today or later, of a unit assignment of theirs, and roleEndsOn that of a role "
                + "given to them for dates; null when none ends. affiliation says whether they are agency personnel (Agency or NonAgency), null while "
                + "nobody has. hasHomeAgency is false for a jurisdiction administrator, whom only Super users manage. roles, roleEndsOn, affiliation, "
                + "hasHomeAgency and email are given only to a reader who holds admin.users too.");
        personnel.MapGet("/{userId:guid}", (Guid userId, ISender sender, CancellationToken ct) => sender.Send(new GetPersonQuery(userId), ct))
            .WithSummary("One of the agency's users with their primary unit today")
            .WithDescription("As GET /personnel lists them. Needs admin.org. 404 for a user the list does not name.");
        personnel.MapGet("/{userId:guid}/assignments", (Guid userId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetUserAssignmentsQuery(userId), ct))
            .WithSummary("Every assignment of a user, cancelled ones included, newest first")
            .WithDescription("version is the same on each: that of all the user's assignments together. Send it back as expectedVersion to end or "
                + "cancel one.");
        personnel.MapPost("/{userId:guid}/assignments", async (Guid userId, AssignUserRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new AssignUserCommand(
                    userId, body.UnitId, Required(body.Position, "position"), Required(body.Kind, "kind"), body.ShiftId,
                    Required(body.StartsOn, "startsOn"), body.EndsOn, body.ConfirmRestrictedAccess), ct);
                return TypedResults.Created((string?)null, new CreatedIdResponse(id));
            })
            .WithSummary("Assign a user to a unit from a date (nobody changes their own assignments)")
            .WithDescription(ApiProblems.ConfirmationNote);
        personnel.MapPut("/{userId:guid}/badge", async (Guid userId, SetBadgeNumberRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SetBadgeNumberCommand(userId, body.BadgeNumber), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Set or clear a user's badge or ID number in the agency (nobody sets their own)")
            .WithDescription("Printed with their name on every report they are named an officer of from now; reports already written keep "
                + "the number they were named with. Letters, digits, spaces and - / . # only, at most 20 characters; null or blank clears it. "
                + "A number another person of the agency has is refused (422 personnel.badge.taken). Needs admin.org.");

        var assignments = api.MapGroup("/assignments").WithTags("Organization");
        assignments.MapPost("/{id:guid}/end", async (Guid id, EndAssignmentRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new EndAssignmentCommand(id, Required(body.EndsOn, "endsOn"), body.ExpectedVersion, body.ConfirmRestrictedAccess), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("End an assignment on a date, its last day")
            .WithDescription("A later last day than it has now gives the days between. " + StaleAssignments + ApiProblems.ConfirmationNote);
        assignments.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new CancelAssignmentCommand(id, expectedVersion), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Cancel an assignment that has not started (it stays in the history as cancelled)")
            .WithDescription(StaleAssignments);

        api.MapPut("/modules/{key}/units", async (string key, SetModuleUnitsRequest body, ISender sender, CancellationToken ct) =>
                new SetAgencyModuleResponse(key, await sender.Send(new SetAgencyModuleUnitsCommand(
                    // Limited with no unitIds is refused (400) rather than read as "no unit", which would hide the module.
                    key, Required(body.Limited, "limited"), body.Limited == true ? body.UnitIds! : body.UnitIds ?? [], body.ExpectedVersion,
                    body.ConfirmRestrictedAccess), ct)))
            .WithTags("Modules")
            .WithSummary("Limit a module to members of some units, or lift the limit")
            .WithDescription("limited true with unitIds: only members of those units (and of units beneath them) hold the module's "
                + "permissions; limited true with no units hides it from everyone; limited false lifts the limit. Core modules cannot be limited. "
                + ApiProblems.ConfirmationNote);

        api.MapPut("/records/{type}/{id:guid}/owning-unit", async Task<IResult> (string type, Guid id, SetOwningUnitRequest body, ISender sender,
                IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var recordType = OwningUnitRecordType(type);
                var move = new SetRecordOwningUnitCommand(recordType, id, body.UnitId);
                // A lock refusal is the lock routes' 409, naming who has the record open.
                return await ApiRecordWrites.SendAsync(move, LockedOwner(recordType, id, sender), sender, users, user, ct);
            })
            .WithTags("Organization")
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Move an incident, arrest, citation or field contact to another of the agency's active units")
            .WithDescription("type is incidents, arrests, citations or field-contacts. Needs records.route, at a scope that covers both the record and "
                + "the new unit, and the record type's write permission; refused (409) while another user has the record open. "
                + "Audited on the record.");

        return units;
    }

    // A value the body must carry: left out, it would bind as its default (0001-01-01, 00:00, false, the first kind) and
    // be taken as given.
    private static T Required<T>(T? value, string field) where T : struct =>
        value ?? throw new ValidationException([new ValidationFailure(field, $"Give {field}.")]);

    // H accepts one or two digits (7:00 and 07:00); the fraction is what the API itself writes for a TimeOnly, so a shift
    // read with GET can be sent back unchanged.
    private static readonly string[] TimeFormats = ["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF"];

    /// <summary>
    /// A time of day from <c>HH:mm</c> or <c>HH:mm:ss</c> (with or without a fraction, the hour in one digit or two);
    /// anything else is a 400 on its field, not a bad body.
    /// </summary>
    private static TimeOnly TimeOfDay(string? value, string field) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ValidationException([new ValidationFailure(field, $"Give {field}.")])
            : TimeOnly.TryParseExact(value.Trim(), TimeFormats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time)
                ? time
                : throw new ValidationException([new ValidationFailure(field, $"Give {field} as a time of day, such as 07:00.")]);

    private static LockedRecord LockedOwner(string recordType, Guid id, ISender sender) => recordType switch
    {
        InvolvementOwnerTypes.Arrest => new(LockableRecord.Arrest, id, async ct =>
            await sender.Send(new GetArrestByIdQuery(id), ct) is { } arrest ? new LockState(arrest.IsLocked, arrest.LockedByUserId) : null),
        InvolvementOwnerTypes.Citation => new(LockableRecord.Citation, id, async ct =>
            await sender.Send(new GetCitationByIdQuery(id), ct) is { } citation ? new LockState(citation.IsLocked, citation.LockedByUserId) : null),
        RestrictableRecordTypes.FieldContact => FieldContactApiEndpoints.Locked(id, sender),
        _ => new(LockableRecord.Incident, id, async ct =>
            await sender.Send(new GetIncidentByIdQuery(id), ct) is { } incident ? new LockState(incident.IsLocked, incident.LockedByUserId) : null),
    };

    // The route's plural record type, as the request names it; anything else is passed on for the validator to refuse.
    private static string OwningUnitRecordType(string type) => type.ToLowerInvariant() switch
    {
        "incidents" => InvolvementOwnerTypes.Incident,
        "arrests" => InvolvementOwnerTypes.Arrest,
        "citations" => InvolvementOwnerTypes.Citation,
        "field-contacts" => RestrictableRecordTypes.FieldContact,
        _ => type,
    };
}
