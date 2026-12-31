using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Roles.Queries.AccessReview;

namespace Modules.Records.UI.Api;

/// <summary>
/// Who may do what in the agency, read-only, for the periodic review of accounts (roadmap 1.3R PR 5b, question 11): every route needs
/// <c>audit.read</c> alone. The same answers for those who change them need <c>admin.roles</c> (<see cref="RoleApiEndpoints"/>) or
/// <c>admin.users</c> (<see cref="RoleAssignmentApiEndpoints"/>). The requests decide everything, and these routes add no rule of their own.
/// </summary>
public static class AccessReviewApiEndpoints
{
    private const string People = "404 for a person who is not one of this agency's (as GET /access-review/people lists them). ";

    public static RouteGroupBuilder MapAccessReviewApi(this RouteGroupBuilder api)
    {
        var review = api.MapGroup("/access-review").WithTags("Access review");

        review.MapGet("/roles", (bool? includeRetired, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReviewRolesQuery(includeRetired ?? false), ct))
            .WithSummary("The agency's roles and what each holds, for a review of access")
            .WithDescription("role is its key; grants are the permissions it holds, with their scopes. isCustomized is false for a role that "
                + "holds what the product gives it by default. Each grant has the permission's description and module in words. includeRetired adds the retired ones, last, which grant nothing. Needs audit.read.");

        review.MapGet("/roles/{role}/holders", (string role, DateOnly? on, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReviewRoleHoldersQuery(role, on), ct))
            .WithSummary("Who holds a role in the agency on a day, for a review of access")
            .WithDescription("As GET /roles/{role}/holders: on is today in the agency when left out, and never an earlier day (400); each entry "
                + "is one way somebody holds the role, for good (assignmentId null) or for dates. 404 for a key the agency does not have. "
                + "Needs audit.read.");

        review.MapGet("/people", PeopleAsync)
            .WithSummary("The agency's people and the roles they hold, a page at a time, for a review of access")
            .WithDescription("Every user of this agency's jurisdiction whose home agency is this agency or who is a member of it, active or "
                + "not, by name, then id; demo visitor accounts are left out. heldRoles are the roles they hold here today or from a later "
                + "day, each with its first and last day: startsOn null is a role held for good, endsOn null one with no last day. affiliation says "
                + "whether they are agency personnel (Agency or NonAgency), null while nobody has. "
                + "Emails are not given: somebody with no name set is \"User without a name\". Needs audit.read.");

        review.MapGet("/people/{userId:guid}/roles", (Guid userId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReviewPersonRolesQuery(userId), ct))
            .WithSummary("A person's roles in the agency and every one ever given them for dates, for a review of access")
            .WithDescription("As GET /personnel/{userId}/roles answers whoever manages them: who gave each and who took it, what is over, "
                + "revoked or cancelled included. " + People + "Needs audit.read.");

        review.MapGet("/people/{userId:guid}/access", (Guid userId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReviewPersonAccessQuery(userId), ct))
            .WithSummary("What a person may do in the agency today, permission by permission, for a review of access")
            .WithDescription("As GET /users/{id}/access. " + People + "Needs audit.read.");

        return review;
    }

    private static Task<PagedResult<ReviewPersonDto>> PeopleAsync(
        [AsParameters] ReviewPeopleParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReviewPeopleQuery(parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
}

/// <summary>A page of the agency's people under review, as query string values. Every one is optional.</summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">People per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record ReviewPeopleParameters(int? Page = null, int? PageSize = null);
