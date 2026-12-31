using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Commands.AssignRole;
using Modules.Records.Application.Roles.Commands.CancelRoleAssignment;
using Modules.Records.Application.Roles.Commands.EndRoleAssignment;
using Modules.Records.Application.Roles.Commands.RevokeRoleAssignment;
using Modules.Records.Application.Roles.Queries.GetUserRoleAssignments;
using Modules.Records.Application.Users.Commands.SetUserAffiliation;

namespace Modules.Records.UI.Api;

/// <summary>
/// The roles given to the agency's people for dates (roadmap 1.3R PR 5b): a person's roles in the agency, giving one from a day to a
/// day, and ending, revoking or cancelling it; and whether the person is agency personnel (PR 5c). Every route needs <c>admin.users</c>;
/// the requests decide everything, and these routes add no rule of their own. Who holds a role is <c>GET /roles/{role}/holders</c> (<see cref="RoleApiEndpoints"/>).
/// </summary>
public static class RoleAssignmentApiEndpoints
{
    private const string Dates = "Days are the agency's own: a role starts and ends at its midnight, and counts from then on at the next "
        + "check of an open session. One given from today counts at once, and the person signs in again. ";

    private const string WhoMayTake = "Refused for a role of your own, for somebody whose roles in the agency grant what you don't hold, and "
        + "for a demo account while the demo is on (403). 409, concurrency, when the assignment changed since expectedVersion: read it again; "
        + "409, last-administrator, when it would leave the agency with no administrator on a day, today or later, on which it has one: date "
        + "is the first such day. "
        + "404 for an assignment that is not of this agency, or of a person you don't manage.";

    public static RouteGroupBuilder MapRoleAssignmentApi(this RouteGroupBuilder api)
    {
        var personnel = api.MapGroup("/personnel").WithTags("Role assignments");

        personnel.MapGet("/{userId:guid}/roles", (Guid userId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetUserRoleAssignmentsQuery(userId), ct))
            .WithSummary("A person's roles in the agency, with the dates of those given for a time")
            .WithDescription("standingRoles are held for good in every agency of theirs (PUT /users/{id}/roles changes them); assignments are "
                + "the roles given in this agency for dates, latest start first, what is over, revoked or cancelled included. state is "
                + "Upcoming, Current, Ended, Revoked or Cancelled by today's date in the agency (today). endsOn is the last day, null for "
                + "good. isRetired and isInactive mark a role that grants nothing now. Send version back as expectedVersion to change an "
                + "assignment. affiliation is Agency or NonAgency, null while nobody has said (PUT /personnel/{userId}/affiliation). "
                + "isProtectedDemoAccount: a demo account while the demo is on, whose roles and affiliation nobody changes. The roles that can "
                + "be given are agencyRoles in GET /users/options. 404 for a "
                + "person you don't manage or who is not of this agency.");

        personnel.MapPost("/{userId:guid}/roles", async (Guid userId, AssignRoleRequest body, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(
                    new AssignRoleCommand(userId, body.Role ?? "", body.StartsOn ?? default, body.EndsOn, body.ConfirmRestrictedAccess), ct)))
            .WithSummary("Give a person one of the agency's roles from a day, until a day or for good")
            .WithDescription(Dates + "role is a role's key, one of the agency's own included; startsOn is today or later; endsOn, its last "
                + "day, is startsOn or later, or left out for good. The role is held in this agency alone, beside whatever they hold already. "
                + "Refused (403) for yourself, for a demo account while the demo is on, and when it grants a permission you don't hold on "
                + "every one of those days, at a scope as wide: a role you hold until a date can't be given for longer. A conflict of duties "
                + "the agency enforces on any of the days is refused too (403, separation-of-duties). " + ApiProblems.ConfirmationNote
                + " 400 for a key that is not one of the agency's roles; 422, role-retired, for a retired one; 422 for days that can't be "
                + "given (role-assignment.past-start) or on which they already have the role by an assignment (role-assignment.overlap). "
                + "404 for a person you don't manage or who is not of this agency.");

        personnel.MapPut("/{userId:guid}/affiliation", async (Guid userId, SetUserAffiliationRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SetUserAffiliationCommand(userId, body.Affiliation), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Say whether a person is agency personnel")
            .WithDescription("Agency, NonAgency (a contractor, a vendor's technician, another agency's officer), or null to take back what was "
                + "said. In this agency alone, and read with GET /personnel/{userId}/roles, a person's access, GET /personnel (with admin.org "
                + "as well) and GET /access-review/people. It gives and takes no access. Refused (403) for yourself, and for a demo account while the demo is on. 400 for another value, or a body without "
                + "one. 404 for a person you don't manage or who is not of this agency. Of two changes at once the later one stands; 422, refused, "
                + "when other changes to the agency's people or roles kept it waiting too long.");

        var assignments = api.MapGroup("/role-assignments").WithTags("Role assignments");

        assignments.MapPost("/{id:guid}/end", async (Guid id, EndRoleAssignmentRequest body, ISender sender, CancellationToken ct) =>
                new RoleAssignmentVersion(id, await sender.Send(new EndRoleAssignmentCommand(id, body.EndsOn ?? default, body.ExpectedVersion), ct)))
            .WithSummary("Set a nearer last day for a role given to somebody")
            .WithDescription("endsOn is today or later and no later than its last day now: to give a role for longer, give it again from the "
                + "day after, which is checked again. 422 for a day it can't end on, and for a role that is over. " + WhoMayTake);

        assignments.MapPost("/{id:guid}/revoke", async (Guid id, RevokeRoleAssignmentRequest body, ISender sender, CancellationToken ct) =>
                new RoleAssignmentVersion(id, await sender.Send(new RevokeRoleAssignmentCommand(id, body.ExpectedVersion), ct)))
            .WithSummary("Stop a role given to somebody at once")
            .WithDescription("It grants nothing from then on, and the person signs in again. 422 for a role that has not started (cancel it) or "
                + "is over. " + WhoMayTake);

        assignments.MapDelete("/{id:guid}", async (Guid id, long expectedVersion, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new CancelRoleAssignmentCommand(id, expectedVersion), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Call off a role given to somebody, before it starts or on the day it does")
            .WithDescription("It stays in the history as cancelled. Cancelled on the day it starts, the person signs in again. 422 for a role that started before today (revoke it or end it) or is over. "
                + WhoMayTake);

        return assignments;
    }
}

/// <summary>Body of <c>POST /api/v1/personnel/{userId}/roles</c>: the role's key and its days; <c>endsOn</c>, the last one, left out for good.</summary>
/// <param name="ConfirmRestrictedAccess">Confirms the restricted access the role holds (roadmap 1.3R, R10).</param>
public sealed record AssignRoleRequest(string? Role, DateOnly? StartsOn, DateOnly? EndsOn = null, bool ConfirmRestrictedAccess = false);

/// <summary>
/// Body of <c>PUT /api/v1/personnel/{userId}/affiliation</c>: null takes back what was said, so an empty body, which would read as null,
/// is refused.
/// </summary>
public sealed record SetUserAffiliationRequest([property: JsonRequired] UserAffiliation? Affiliation);

/// <summary>Body of <c>POST /api/v1/role-assignments/{id}/end</c>: the last day, and the version the list returned.</summary>
public sealed record EndRoleAssignmentRequest(DateOnly? EndsOn, long ExpectedVersion);

/// <summary>Body of <c>POST /api/v1/role-assignments/{id}/revoke</c>: the version the list returned.</summary>
public sealed record RevokeRoleAssignmentRequest(long ExpectedVersion);
