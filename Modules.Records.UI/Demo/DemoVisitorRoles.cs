using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Modules.Records.UI.Demo;

/// <summary>One of the roles a visitor may take in the public demo.</summary>
/// <param name="Key">What the sign-in form and <c>PUT /api/v1/auth/demo-role</c> send.</param>
/// <param name="Name">What people read.</param>
/// <param name="Description">
/// One line on what the role does, for somebody who has never worked in a police department, and whether the guided tour comes with it:
/// only who may open every stop is offered the tour (<c>mayTakeTour</c>, web/src/features/tour/stops.ts), and an officer has no Incoming
/// review.
/// </param>
/// <param name="ProductRole">
/// The one role of the product its account holds, and so everything it may do. Null for the supervisor, whose account copies the
/// demo account's roles.
/// </param>
/// <param name="LastNamePrefix">The visitor's account is named "Demo", this and a number.</param>
public sealed record DemoVisitorRole(string Key, string Name, string Description, string? ProductRole, string LastNamePrefix);

/// <summary>
/// The roles a visitor chooses from when entering the public demo, and may change to later. The list is closed: a request names a
/// <see cref="DemoVisitorRole.Key"/> of it, never a role of the product, and anything else is refused, so nobody reaches an
/// administrator's screens by changing the request.
/// </summary>
public static class DemoVisitorRoles
{
    public static readonly DemoVisitorRole Supervisor = new("supervisor", "Supervisor",
        "Reviews and approves reports, assigns cases and sees the whole agency's work. Includes the guided tour.",
        ProductRole: null, DemoUserDefaults.VisitorLastNamePrefix);

    public static readonly DemoVisitorRole Patrol = new("patrol", "Patrol officer",
        "Starts reports from calls, writes arrests and citations, and follows their own cases.",
        RoleNames.Officer, "Officer");

    public static readonly DemoVisitorRole Records = new("records", "Records clerk",
        "Checks what comes in, prepares the state's crime reports and answers records requests. Includes the guided tour.",
        RoleNames.Records, "Clerk");

    /// <summary>In the order they are offered; the first is chosen unless the visitor picks another.</summary>
    public static readonly IReadOnlyList<DemoVisitorRole> All = [Supervisor, Patrol, Records];

    /// <summary>The role of a visitor who names none: the demo button before there was a choice, and scripts that press it.</summary>
    public static DemoVisitorRole Default => Supervisor;

    /// <summary>The role <paramref name="key"/> names exactly, the default one for none, or null for anything else.</summary>
    public static DemoVisitorRole? Find(string? key) =>
        string.IsNullOrEmpty(key) ? Default : All.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// One visitor's stay in the demo: the number and token their accounts share, one account for each role they have taken. Read from
/// the address of an account the server made (<see cref="DemoVisitorAccounts"/>), never from a request.
/// </summary>
/// <remarks>
/// The supervisor's address is the one visitors had before there was a choice, so accounts made then can change role too. An
/// address is a user name, which only one account can have, so one stay never gets two accounts for a role.
/// </remarks>
public readonly partial record struct DemoVisit(string Number, string Token)
{
    public string EmailFor(DemoVisitorRole role) =>
        $"visitor-{Number}-{Token}{(role == DemoVisitorRoles.Default ? "" : "-" + role.Key)}@{DemoUserDefaults.VisitorEmailDomain}";

    /// <summary>The stay and the role of a visitor's address; null for any other.</summary>
    public static (DemoVisit Visit, DemoVisitorRole Role)? Parse(string? email)
    {
        var match = Address().Match(email ?? "");
        if (!match.Success || !string.Equals(match.Groups["domain"].Value, DemoUserDefaults.VisitorEmailDomain, StringComparison.OrdinalIgnoreCase))
            return null;
        var visit = new DemoVisit(match.Groups["number"].Value, match.Groups["token"].Value);
        var role = match.Groups["role"] is { Success: true } named ? DemoVisitorRoles.Find(named.Value) : DemoVisitorRoles.Default;
        return role is null ? null : (visit, role);
    }

    [GeneratedRegex(@"\Avisitor-(?<number>[0-9]{4})-(?<token>[0-9a-f]{12})(?:-(?<role>[a-z]+))?@(?<domain>[^@]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}

/// <summary>Whether this server offers the choice of role, and which one a signed-in visitor has.</summary>
public sealed class DemoRoleChoice(IConfiguration configuration, IOptions<DemoVisitorOptions> visitors)
{
    private string DemoEmail => DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    /// <summary>
    /// Where the demo is on, each visitor gets an account of their own, and the button signs in to the seeded demo account. Visitors
    /// who share one account can have only its roles, and an account somebody else chose for the button (<c>Demo:LoginEmail</c>) is
    /// what they meant visitors to be.
    /// </summary>
    public bool IsOffered =>
        DemoSignIn.IsOffered(configuration) && visitors.Value.Enabled && DemoUserMatching.IsDemoEmail(DemoEmail, DemoUserDefaults.Email);

    /// <summary>The roles to choose from; none where the choice is not offered.</summary>
    public IReadOnlyList<DemoVisitorRole> Roles => IsOffered ? DemoVisitorRoles.All : [];

    /// <summary>
    /// The role <paramref name="user"/> has in the demo: null for anybody but a demo visitor and where the choice is not offered. The
    /// shared demo account, which visitors past the hourly limit use, is the supervisor.
    /// </summary>
    public DemoVisitorRole? CurrentOf(ClaimsPrincipal? user)
    {
        if (!IsOffered || !DemoUserMatching.IsDemoPrincipal(user, DemoEmail))
            return null;
        return DemoUserMatching.IsSharedDemoPrincipal(user, DemoEmail)
            ? DemoVisitorRoles.Supervisor
            : DemoVisit.Parse(user!.FindFirstValue(ClaimTypes.Email) ?? user!.FindFirstValue(ClaimTypes.Name))?.Role;
    }
}
