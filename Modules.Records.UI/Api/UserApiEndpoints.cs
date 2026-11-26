using MediatR;
using Modules.Records.Application.Users.Queries.GetUserDisplayNames;

namespace Modules.Records.UI.Api;

/// <summary>
/// The users a record names, as the record pages show them: their names, by id. Who the caller is stays at
/// <c>GET /api/v1/auth/me</c>; managing users is not in the API (see the 1.25 specification).
/// </summary>
public static class UserApiEndpoints
{
    public static RouteGroupBuilder MapUserApi(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Users");

        users.MapGet("/display-names", GetDisplayNamesAsync)
            .WithSummary("The names of these users, as an id-to-name map, for showing who created, changed or locks a record")
            .WithDescription($"Repeat ids for each user (?ids=...&ids=...), at most {GetUserDisplayNamesQuery.MaxIds}. Only users in your "
                + "jurisdiction are named, by name only; anyone else, or a user with no name set, is left out.");

        return users;
    }

    /// <param name="ids">The user ids, repeated.</param>
    private static Task<Dictionary<Guid, string>> GetDisplayNamesAsync(Guid[]? ids, ISender sender, CancellationToken ct) =>
        sender.Send(new GetUserDisplayNamesQuery(ids ?? []), ct);
}
