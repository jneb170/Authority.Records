using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Roles.Commands.SetUserRoles;
using Modules.Records.Application.Roles.Queries.GetAgencyUsers;
using Modules.Records.Application.Roles.Queries.GetEffectiveAccess;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Application.Users.Commands.DeleteUserAccount;
using Modules.Records.Application.Users.Commands.ResetUserAuthenticator;
using Modules.Records.Application.Users.Commands.ResetUserPassword;
using Modules.Records.Application.Users.Commands.UnlockUserAccount;
using Modules.Records.Application.Users.Commands.UpdateUserAccount;
using Modules.Records.Application.Users.Queries.GetManageableUsers;
using Modules.Records.Application.Users.Queries.GetManagedUser;
using Modules.Records.Application.Users.Queries.GetUserAdministrationOptions;
using Modules.Records.Application.Users.Queries.GetUserDisplayNames;

namespace Modules.Records.UI.Api;

/// <summary>
/// Users: the names a record shows (<c>display-names</c>, for anyone who reads records), and user administration (classic
/// B1a): the accounts an administrator manages, with <c>admin.users</c>. The administration routes send the requests under
/// <c>Modules.Records.Application/Users</c>, which reach the user service the classic Users page called, so every rule (the
/// agency boundary, own roles, giving only what one holds, Super-only users, account takeover, the demo accounts) is the
/// service's and the requests', and these routes add none. A user's roles are written by roadmap 1.3 PR 7b's role writer
/// (<c>PUT {id}/roles</c>, <c>SetUserRolesCommand</c>, and the create and update requests through it), with the
/// last-administrator rule. Who the caller is stays at <c>GET /api/v1/auth/me</c>. The
/// agency's users for pickers and the account review (<c>directory</c>, <c>admin.users</c>) and a user's effective access
/// (<c>{id}/access</c>, <c>admin.roles</c>) are roadmap 1.3 PR 7a's, over the requests under <c>Roles/Queries</c>.
/// </summary>
public static class UserApiEndpoints
{
    public static RouteGroupBuilder MapUserApi(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Users");

        users.MapGet("/display-names", GetDisplayNamesAsync)
            .WithSummary("The names of these users, as an id-to-name map, for showing who created, changed or locks a record")
            .WithDescription($"Repeat ids for each user (?ids=...&ids=...), at most {GetUserDisplayNamesQuery.MaxIds}. Only users in your "
                + "jurisdiction are named, by name only; anyone else, or a user with no name set or an email for a name, is left out.");

        users.MapGet("/", ListAsync)
            .WithSummary("The users you manage, a page at a time")
            .WithDescription("Every user who shares one of your agencies where you hold admin.users, in your jurisdiction, by last name, first name, then id; "
                + "not a jurisdiction admin (no home agency), whom Super users manage. agencyIds are a user's agencies besides "
                + "primaryAgencyId, their home agency, including any outside yours. Needs admin.users.");

        users.MapGet("/directory", DirectoryAsync)
            .WithSummary("The users of the agency you work in, a page at a time, with their roles and primary unit")
            .WithDescription("For user pickers and the account review: every user of this agency's jurisdiction whose home agency is "
                + "this agency or who is a member of it, active or not, by name then id. Unlike GET /users, the users you manage, it lists only this agency's users, "
                + "and includes a jurisdiction admin who is a member of it (hasHomeAgency false), whom only Super users manage. "
                + "roles are the keys of the roles they hold here today, and heldRoles every one they hold here today or from a later day, with "
                + "its first and last day (startsOn null: held for good, in every agency of theirs); primaryUnitId is the "
                + "unit of their primary assignment today. Demo visitor accounts are left out. Needs admin.users.");

        users.MapGet("/{id:guid}/access", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetEffectiveAccessQuery(id), ct))
            .WithSummary("What a user of the agency may do here today, permission by permission, for the account review")
            .WithDescription("heldRoles are the roles they hold here today or from a later day, with the first and last day of one given for "
                + "dates. Each permission the user's roles hold in this agency, with its scope and the roles it comes from; inEffect "
                + "is what the server's own check answers for them today by their roles, the modules and their units (a deactivated "
                + "account, isActive false, signs in to nothing), effectiveScope the scope as it applies (unit and division "
                + "reach the whole agency until the agency's OrganizationScope is Units), and notInEffect why not when it is not: "
                + "requirement-missing (a permission it needs, D34, or incident.read for a case permission: a case is read only with "
                + "its incident), module-switched-off, module-limited-to-units (its module, or one it needs, is limited to units the "
                + "user is not in today; throughUnits names the units that cover them when they are), not-started (only a role given to them "
                + "from a later day holds it: laterRoles), or refused (the agency's roles or modules changed during the read). units are "
                + "their assignments today; jurisdictionPowers the jurisdiction-level permissions their own roles give them; affiliation "
                + "whether they are agency personnel (Agency or NonAgency, null while nobody has said), which gives no access. Needs "
                + "admin.roles. 404 for a user who is not one of this agency's users (as GET /users/directory lists them: home agency "
                + "or member, of this agency's jurisdiction).");

        users.MapGet("/options", (ISender sender, CancellationToken ct) => sender.Send(new GetUserAdministrationOptionsQuery(), ct))
            .WithSummary("What the user form offers: the roles, and the jurisdiction's agencies with those you may grant")
            .WithDescription("roles is every role a user can be given (all but Super); giving one whose permissions you do not hold in "
                + "each of the user's agencies is refused at save (403). agencies is every agency of your jurisdiction, canGrant on "
                + "those you belong to and hold admin.users in: only they can be given or taken away. custodianNotice says what stops while "
                + "nobody in your agency holds the Custodian of records role and it holds a record a court sealed; null otherwise. agencyRoles is the "
                + "active roles of the agency you work in, its own included and under its own names: those POST /personnel/{userId}/roles gives, "
                + "refused there (403) when one grants a permission you do not hold on every day you give it for.");

        users.MapGet("/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetManagedUserQuery(id), ct))
            .WithSummary("One user you manage")
            .WithDescription("404 for a user who is not there, shares none of the agencies where you hold admin.users, or has no "
                + "home agency (a jurisdiction admin, managed by Super users only), alike.");

        users.MapPost("/", CreateAsync)
            .Produces<CreatedUserAccount>(StatusCodes.Status201Created)
            .WithSummary("Open an account, with a temporary password shown once")
            .WithDescription("In your jurisdiction, with a primaryAgencyId and agencyIds of your own agencies and at least one role. "
                + "The application generates the password: temporaryPassword is in this answer only, never in a later read, so show "
                + "it to the administrator now. The user replaces it at the first sign-in, within 7 days. 403 forbidden for an agency "
                + "that is not yours, or a role whose permissions you do not hold for good, not until a date, in each of the user's "
                + "agencies (the message says which); 400 for a missing field, an unknown role (roles) or an e-mail address already in use (email); 503 "
                + "audit-unavailable when restricted access given could not be recorded first.");

        users.MapPut("/{id:guid}", UpdateAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save a user: names, e-mail, active, home agency, agencies and roles")
            .WithDescription("Every field is replaced, as the Users screen's Save does: send back what you read, changed. Agencies that are "
                + "not yours are kept as they are (sent back or left out alike), and so is a home agency outside them. 403 forbidden (the message says which) for "
                + "a change of your own roles, a role or agency you cannot give, an e-mail change of a user whose roles grant more "
                + "than you hold, or 403 DemoAccount for deactivating a demo account or changing its e-mail address or its roles while "
                + "the demo runs. Deactivating is refused (403 forbidden) for your own account and for a user whose roles grant more "
                + "than you hold in their agencies, and so is reactivating such a user; reactivating somebody whose roles hold admin.users or "
                + "admin.roles, or changing their e-mail, also needs what they grant held for good, not until a date. Taking an agency away is refused "
                + "(403 forbidden) when the user's roles there, one that starts on a later day included, grant more than you hold there; "
                + "the roles given to them there for dates end with it, and joining again gives none back. The roles are given and taken away as "
                + "PUT /users/{id}/roles does, checked with the rest before anything "
                + "is saved: 409 last-administrator when taking a role or an agency away or deactivating would leave one of the "
                + "user's agencies with no administrator on a day, today or later, on which it has one; date is the first such day. "
                + "A change of roles, agencies or active ends the user's sessions. 404 as for GET.");

        users.MapPut("/{id:guid}/roles", SetRolesAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set a user's roles")
            .WithDescription("Every role replaced: send the whole list (at least one). A role is global to the user while what it "
                + "grants is each agency's, so a role added is a grant in each of the user's agencies: refused (403 forbidden, the "
                + "message says which) unless you hold admin.users and, for good and not until a date, every permission it grants, "
                + "at a scope as wide, in each of them; and for your own roles. Restricted access you do not hold may be given: it is recorded first, as a warning "
                + "(503 audit-unavailable when it could not be, and nothing changes). Taking a role away is refused (403 forbidden) "
                + "from a user whose roles grant, in any of their agencies, a permission you do not hold there or who belongs to an "
                + "agency where you do not hold admin.users (restricted access aside), and when it would leave one of the user's "
                + "agencies with no administrator (an active user with a home agency who holds admin.users and admin.roles there) on a "
                + "day, today or later, on which it has one: 409 last-administrator, with date, the first such day. 403 DemoAccount for any change of a demo account's roles while the demo runs. 400 for an "
                + "empty list or a role that is not one of the agency roles, spelled exactly (roles). A change ends the user's "
                + "sessions. 404 as for GET.");

        users.MapPost("/{id:guid}/password-reset", ResetPasswordAsync)
            .WithSummary("Replace a user's password with a temporary one, shown once")
            .WithDescription("The user is signed out everywhere and sets their own password at the next sign-in, within 7 days. "
                + "temporaryPassword is in this answer only. 403 own-password-reset for your own account (change it on "
                + "setPasswordPath, /account/set-password, which checks your current password); 403 DemoAccount for a demo account "
                + "while the demo runs; 403 forbidden for a user whose roles grant more than you hold (for good, not until a date, when "
                + "they hold admin.users or admin.roles). 404 as for GET.");

        users.MapPost("/{id:guid}/unlock", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new UnlockUserAccountCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("End a user's lockout and clear their failed sign-in attempts")
            .WithDescription("404 as for GET.");

        users.MapPost("/{id:guid}/mfa-reset", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ResetUserAuthenticatorCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Turn off a user's authenticator app, for a lost or replaced phone")
            .WithDescription("Its key and recovery codes stop working and the user's sessions end; at the next sign-in they choose a "
                + "new password and set up a new app. 403 own-authenticator-reset for your own account (reset it on mfaPath, "
                + "/account/mfa, which checks your second factor); 403 forbidden for a user whose roles grant more than you hold (as "
                + "for the password), or "
                + "403 DemoAccount for a demo account while the demo runs. 404 as for GET.");

        users.MapGet("/{id:guid}/narrative-templates", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetUserNarrativeTemplatesQuery(id), ct))
            .WithSummary("How many narrative templates of their own somebody who has left still has")
            .WithDescription("count is null while the person still writes reports: their account is active and a role of theirs grants records.write in one of their "
                + "agencies, so the templates are theirs to keep. No name or text is ever part of it. Needs admin.users. 404 as for GET.");

        users.MapDelete("/{id:guid}/narrative-templates", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteUserNarrativeTemplatesCommand(id), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete, unread and for good, the narrative templates somebody who has left kept for themselves")
            .WithDescription("Needs admin.users. 422 narrative-template.still-writes while the person still writes reports (as for the GET); 403 forbidden for a user whose roles "
                + "grant more than you hold in their agencies, 403 DemoAccount for a demo account while the demo runs; 409 concurrency when one changes at the same moment: then none "
                + "is deleted. Narratives already written from them are not changed. 404 as for GET.");

        users.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteUserAccountCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Delete a user's account")
            .WithDescription("403 DemoAccount for a demo account while the demo runs; 403 forbidden for your own account and for a "
                + "user whose roles grant more than you hold in their agencies; 409 last-administrator, with date, for the last "
                + "administrator of one of their agencies on a day, today or later. The narrative templates the person kept for themselves are deleted with it. 404 as for GET.");

        return users;
    }

    /// <param name="ids">The user ids, repeated.</param>
    private static Task<Dictionary<Guid, string>> GetDisplayNamesAsync(Guid[]? ids, ISender sender, CancellationToken ct) =>
        sender.Send(new GetUserDisplayNamesQuery(ids ?? []), ct);

    private static Task<PagedResult<AgencyDirectoryUserDto>> DirectoryAsync([AsParameters] UserListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetAgencyUsersQuery(parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<PagedResult<ManagedUserDto>> ListAsync([AsParameters] UserListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetManageableUsersQuery(parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> CreateAsync(CreateUserAccountRequest request, ISender sender, CancellationToken ct)
    {
        var created = await sender.Send(request.ToCommand(), ct);
        return TypedResults.Created($"{ApiRoutes.V1}/users/{created.Id}", created);
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateUserAccountRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(request.ToCommand(id), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SetRolesAsync(Guid id, SetUserRolesRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new SetUserRolesCommand(id, request.Roles ?? []), ct);
        return TypedResults.NoContent();
    }

    private static Task<TemporaryPasswordIssued> ResetPasswordAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new ResetUserPasswordCommand(id), ct);
}

/// <summary>A page of a list of users (those you manage, or the agency's directory), as query string values. Every one is optional.</summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record UserListParameters(int? Page = null, int? PageSize = null);

/// <summary>
/// Body of <c>POST /api/v1/users</c>: the new account's names, e-mail address, home agency, further agencies and roles. The
/// jurisdiction is yours, never the body's; the account opens active.
/// </summary>
public sealed record CreateUserAccountRequest(
    string? FirstName,
    string? LastName,
    string? Email,
    Guid? PrimaryAgencyId,
    IReadOnlyList<string>? Roles,
    IReadOnlyList<Guid>? AgencyIds)
{
    public CreateUserAccountCommand ToCommand() =>
        new(FirstName ?? "", LastName ?? "", Email ?? "", PrimaryAgencyId ?? Guid.Empty, Roles ?? [], AgencyIds ?? []);
}

/// <summary>
/// Body of <c>PUT /api/v1/users/{id}</c>: every field the user form saves, each replaced (a list left out is cleared). The
/// user comes from the route. <paramref name="IsActive"/> is required: left out, the body is a 400 and nothing is saved,
/// rather than the account being deactivated.
/// </summary>
public sealed record UpdateUserAccountRequest(
    string? FirstName,
    string? LastName,
    string? Email,
    [property: JsonRequired] bool IsActive,
    Guid? PrimaryAgencyId,
    IReadOnlyList<string>? Roles,
    IReadOnlyList<Guid>? AgencyIds)
{
    public UpdateUserAccountCommand ToCommand(Guid userId) =>
        new(userId, FirstName ?? "", LastName ?? "", Email ?? "", IsActive, PrimaryAgencyId ?? Guid.Empty, Roles ?? [], AgencyIds ?? []);
}

/// <summary>Body of <c>PUT /api/v1/users/{id}/roles</c>: every role the user is to hold (a list left out is empty, a 400).</summary>
public sealed record SetUserRolesRequest(IReadOnlyList<string>? Roles);
