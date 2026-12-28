using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Roles.Commands.AddPermissionConflict;
using Modules.Records.Application.Roles.Commands.RemovePermissionConflict;
using Modules.Records.Application.Roles.Commands.SetSeparationRule;
using Modules.Records.Application.Roles.Queries.GetSeparationRules;
using Modules.Records.Application.Roles.Queries.GetSeparationRuleUsers;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's separation-of-duties rules and its own pairs of permissions kept apart (roadmap 1.3 PR 7c, D27). Every route
/// needs <c>admin.roles</c>, which belongs to a core module that cannot be switched off; the requests decide everything,
/// and these routes add no rule of their own.
/// </summary>
public static class SeparationApiEndpoints
{
    public static RouteGroupBuilder MapSeparationApi(this RouteGroupBuilder api)
    {
        var rules = api.MapGroup("/separation-rules").WithTags("Separation of duties");

        rules.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetSeparationRulesQuery(), ct))
            .WithSummary("The agency's separation-of-duties rules, with the roles and how many users are in conflict")
            .WithDescription("The catalogue's rules in order, then the agency's own pairs. kind is fixed (always applies), on-off (a "
                + "setting holds it: settingKey), mode (Off, Warn or Enforce) or agency-pair (id is the pair's, which DELETE "
                + "/permission-conflicts/{id} removes). sideA and sideB are the permissions a rule keeps apart; rolesInConflict are "
                + "the agency's roles that hold both, and usersInConflict how many of its active users do, or will by a role given to them from a later day (GET "
                + "/separation-rules/{id}/users lists them). Both are empty and 0 while a rule is Off. Warn lists a conflict; "
                + "Enforce refuses a role or user save that adds to one (403, separation-of-duties). Under user-admin-restricted, "
                + "Enforce also refuses giving restricted access the administrator does not hold: a role, a reactivation, or a "
                + "reset of the user's password, authenticator app or email.");

        rules.MapGet("/{id}/users", UsersAsync)
            .WithSummary("A page of the agency's active users in conflict under a rule that keeps permissions apart")
            .WithDescription("id is user-admin-restricted or the id of one of the agency's pairs. By name, then id, each with their "
                + "roles and what they hold of each side. from is the later day on which the conflict begins, by a role given for dates, with "
                + "the roles of that day; null for one they are in now. Empty while the rule is Off. 400 for any other rule; 404 for a pair the "
                + "agency does not have.");

        rules.MapPut("/{id}", (string id, SetSeparationRuleRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new SetSeparationRuleCommand(id, body.Mode ?? ""), ct))
            .WithSummary("Set the mode of a separation rule")
            .WithDescription("author-approver and closure-requester-approver are On or Off, and change the setting that holds them "
                + "(ReportApprovalMode, CaseClosureApproval), which needs admin.config as well; user-admin-restricted and the "
                + "agency's pairs are Off, Warn or Enforce. no-self-assignment always applies (400). Switching to Enforce changes "
                + "no role or user: those in conflict stay listed, and a save that adds to a conflict is refused from then on. 404 "
                + "for a pair the agency does not have.");

        var conflicts = api.MapGroup("/permission-conflicts").WithTags("Separation of duties");

        conflicts.MapPost("/", async (AddPermissionConflictRequest body, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null,
                    await sender.Send(new AddPermissionConflictCommand(body.First ?? "", body.Second ?? "", body.Mode), ct)))
            .WithSummary("Keep two permissions apart in the agency")
            .WithDescription("Two of the permissions an agency's roles hold (GET /api/v1/permissions), in either order, and the mode "
                + "(Warn when left out). Whoever holds both is in conflict; under Enforce a role or user save that adds to a conflict "
                + "is refused. 400 for a permission that is not an agency permission, the same one twice, or a pair the agency "
                + "already has. Answers the pair, with the id its rule has under /separation-rules.");

        conflicts.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new RemovePermissionConflictCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Stop keeping one of the agency's pairs apart")
            .WithDescription("404 for a pair the agency does not have.");

        return rules;
    }

    private static Task<PagedResult<SeparationUserConflictDto>> UsersAsync(
        string id, [AsParameters] SeparationRuleUsersParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetSeparationRuleUsersQuery(id, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
}

/// <summary>Body of <c>PUT /api/v1/separation-rules/{id}</c>.</summary>
/// <param name="Mode">On or Off for an on-off rule; Off, Warn or Enforce for the others.</param>
public sealed record SetSeparationRuleRequest(string? Mode);

/// <summary>Body of <c>POST /api/v1/permission-conflicts</c>.</summary>
/// <param name="Mode">Off, Warn or Enforce; Warn when left out.</param>
public sealed record AddPermissionConflictRequest(string? First, string? Second, string? Mode = null);

/// <summary>A page of a rule's users, as query string values. Every one is optional.</summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Users per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record SeparationRuleUsersParameters(int? Page = null, int? PageSize = null);
