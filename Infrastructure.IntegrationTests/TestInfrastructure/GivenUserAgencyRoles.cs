using System.Collections.Concurrent;
using System.Security.Claims;
using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// <see cref="IUserAgencyRoles"/> for a test without the accounts database: each user holds the roles the test gave them, in
/// every agency, and anybody else holds none.
/// </summary>
public sealed class GivenUserAgencyRoles : IUserAgencyRoles
{
    private readonly ConcurrentDictionary<Guid, string[]> _roles = new();
    private readonly ConcurrentDictionary<Guid, string[]> _untilADate = new();

    public void Give(Guid userId, params string[] roles) => _roles[userId] = roles;

    /// <summary>Beside those of <see cref="Give"/>, roles held today and only until a date (roadmap 1.3R PR 5b).</summary>
    public void GiveUntilADate(Guid userId, params string[] roles) => _untilADate[userId] = roles;

    /// <summary>
    /// A new user signed in, whose account and sign-in say the same: <paramref name="roles"/>, and the home agency
    /// <paramref name="home"/> (none when null).
    /// </summary>
    public ClaimsPrincipal SignIn(Guid? home, params string[] roles)
    {
        var userId = Guid.NewGuid();
        Give(userId, roles);
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test");
        identity.AddClaims(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        if (home is { } agency)
            identity.AddClaim(new Claim("agency", agency.ToString()));
        return new ClaimsPrincipal(identity);
    }

    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId) => [.. RolesForGood(agencyId, userId), .. _untilADate.GetValueOrDefault(userId) ?? []];

    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId, DateOnly on) => RolesOf(agencyId, userId);

    public IReadOnlyList<string> RolesForGood(Guid agencyId, Guid userId) => _roles.GetValueOrDefault(userId) ?? [];

    public IReadOnlyList<string> RolesNowOrLater(Guid agencyId, Guid userId) => RolesOf(agencyId, userId);

    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> RolesOf(Guid agencyId, IReadOnlyCollection<Guid> userIds)
        => userIds.Distinct().ToDictionary(id => id, id => RolesOf(agencyId, id));

    public IReadOnlyDictionary<Guid, IReadOnlyList<HeldRole>> HoldingsNowOrLater(Guid agencyId, IReadOnlyCollection<Guid> userIds)
        => userIds.Distinct().ToDictionary(id => id, id => (IReadOnlyList<HeldRole>)[.. RolesOf(agencyId, id).Select(HeldRole.Standing)]);
}
