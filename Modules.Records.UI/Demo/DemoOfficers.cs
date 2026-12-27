using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The patrol officers the demo's reports speak of (post-MVP item 1, PR 2; the Records Administrator review's L5): Ofc. J.
/// Ramirez #214, Ofc. M. Chen #231 and Sgt. L. Thompson #108, whose words the seeded narratives already are. Each is an
/// account in the Officer role that cannot sign in (it has no password, as the demo investigators have none), with their
/// badge in the demo agency, writes the reports and arrests that are theirs, and is named the reporting, arresting, transporting or assisting officer of the seeded
/// reports and arrests, so the demo's officers of record are people of the agency rather than the demo admin who seeded
/// them.
/// <para>
/// The sergeant is a supervisor too, and approves the officers' reports; a lieutenant, who writes none, approves the sergeant's own and
/// the ones the sergeant helped with, so no seeded report is approved by its author (<see cref="ApproverOf"/>).
/// </para>
/// </summary>
internal static class DemoOfficers
{
    internal sealed record Officer(string Key, string Email, string FirstName, string LastName, string Badge, bool Supervises = false);

    internal static readonly Officer Ramirez = new("ramirez", "officer.ramirez@demo.authorityrecords.dev", "Jordan", "Ramirez", "214");
    internal static readonly Officer Chen = new("chen", "officer.chen@demo.authorityrecords.dev", "Morgan", "Chen", "231");
    internal static readonly Officer Thompson = new("thompson", "sergeant.thompson@demo.authorityrecords.dev", "Leslie", "Thompson", "108", Supervises: true);
    internal static readonly Officer Castellano = new("castellano", "lieutenant.castellano@demo.authorityrecords.dev", "Robin", "Castellano", "52", Supervises: true);

    internal static readonly IReadOnlyList<Officer> All = [Ramirez, Chen, Thompson, Castellano];

    /// <summary>Each seeded report's reporting officer and assisting officers, by the report's seed key (as its narrative tells it).</summary>
    internal static readonly IReadOnlyDictionary<string, (string Reporting, string[] Assisting)> ForIncidents = WithHistory(
        new Dictionary<string, (string, string[])>
        {
            ["burglary"] = ("ramirez", []),
            ["collision"] = ("chen", []),
            ["trespass"] = ("ramirez", []),
            ["welfare"] = ("thompson", []),
            ["robbery"] = ("chen", ["ramirez"]),
            ["taproom"] = ("chen", ["ramirez", "thompson"]),
            ["shoplift"] = ("chen", []),
            ["vehicle-theft"] = ("ramirez", []),
            ["harassment"] = ("chen", []),
            ["park"] = ("ramirez", []),
            ["car-break-in"] = ("thompson", []),
            ["porch"] = ("chen", []),
            ["graffiti"] = ("chen", []),
            ["lost-wallet"] = ("ramirez", []),
        },
        (d, h) => d[h.Key] = (h.Reporting, h.Assisting is null ? [] : [h.Assisting]));

    /// <summary>Each seeded arrest's arresting officer and the officer who took the arrestee in, by the arrest's seed key.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Arresting, string? Transporting)> ForArrests = WithHistory(
        new Dictionary<string, (string, string?)>
        {
            ["carter-warrant"] = ("ramirez", "chen"),
            ["reyes-robbery"] = ("chen", "ramirez"),
            ["doyle-assault"] = ("ramirez", null),
            ["simmons-park"] = ("ramirez", null),
        },
        (d, h) =>
        {
            if (h.Arrest is { } arrest)
                d[DemoHistory.ArrestKeyOf(h.Key)] = (h.Reporting, arrest.Transporting);
        });

    /// <summary>Who approves a seeded report: the sergeant, or the lieutenant when the sergeant wrote it or helped with it.</summary>
    internal static Officer ApproverOf(string incidentKey) =>
        ForIncidents.TryGetValue(incidentKey, out var named) && (named.Reporting == Thompson.Key || named.Assisting.Contains(Thompson.Key))
            ? Castellano
            : Thompson;

    /// <summary>The seeded weeks' officers of record, and the year of history's (<see cref="DemoHistory"/>), by seed key.</summary>
    private static IReadOnlyDictionary<string, TValue> WithHistory<TValue>(
        Dictionary<string, TValue> weeks, Action<Dictionary<string, TValue>, DemoHistory.HistoryIncident> add)
    {
        foreach (var incident in DemoHistory.Plan)
            add(weeks, incident);
        return weeks;
    }

    /// <summary>How the served warrant names who served it: the arresting officer of the arrest it was served with.</summary>
    internal const string WarrantServedBy = "Ofc. J. Ramirez #214";

    /// <summary>
    /// Creates the officers' accounts once, in the Officer role and the demo agency; the two who approve reports are in the Supervisor
    /// role too. The accounts database outlives the nightly reset, so an existing account is kept as it is, but for that role, which an
    /// account made before the sergeant approved reports does not have.
    /// </summary>
    public static async Task EnsureAccountsAsync(
        UserManager<ApplicationUser> userMgr,
        RoleManager<IdentityRole> roleMgr,
        AuthDbContext authDb,
        Guid jurisdictionId,
        Guid agencyId)
    {
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Supervisor })
            if (!await roleMgr.RoleExistsAsync(role))
                await roleMgr.CreateAsync(new IdentityRole(role));

        foreach (var officer in All)
        {
            var user = await userMgr.FindByEmailAsync(officer.Email);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = officer.Email,
                    Email = officer.Email,
                    EmailConfirmed = true,
                    FirstName = officer.FirstName,
                    LastName = officer.LastName,
                    IsActive = true,
                    JurisdictionId = jurisdictionId,
                    AgencyId = agencyId,
                };
                var created = await userMgr.CreateAsync(user); // no password: named on reports, never signed in to
                if (!created.Succeeded)
                    throw new InvalidOperationException(
                        $"Could not create demo officer '{officer.Email}': " +
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                user = (await userMgr.FindByEmailAsync(officer.Email))!;
                await userMgr.AddToRoleAsync(user, RoleNames.Officer);
            }

            if (officer.Supervises && !await userMgr.IsInRoleAsync(user, RoleNames.Supervisor))
                await userMgr.AddToRoleAsync(user, RoleNames.Supervisor);

            if (!await authDb.UserAgencies.AnyAsync(ua => ua.UserId == user.Id && ua.AgencyId == agencyId))
            {
                authDb.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agencyId));
                await authDb.SaveChangesAsync();
            }
        }
    }

    /// <summary>The officers' accounts that exist, by key: one whose account could not be made is left off the reports.</summary>
    public static async Task<IReadOnlyDictionary<string, Guid>> FindAsync(UserManager<ApplicationUser> userMgr)
    {
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var officer in All)
            if (await userMgr.FindByEmailAsync(officer.Email) is { } user)
                found[officer.Key] = Guid.Parse(user.Id);
        return found;
    }

    /// <summary>Who the seeded records may have been created by: the demo admin who seeds, and the officers, whom nobody signs in as.</summary>
    public static async Task<Guid[]> AuthorsAsync(IServiceProvider sp, Guid adminId) =>
        [adminId, .. (await FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>())).Values];

    /// <summary>A scope signed in as the seeded account <paramref name="email"/>, as the demo admin's scope is signed in.</summary>
    public static async Task<AsyncServiceScope> SignedInAsync(IServiceProvider sp, string email)
    {
        var user = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email)
            ?? throw new InvalidOperationException($"The demo account {email} is missing.");
        var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        try
        {
            var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user);
            if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is not IHostEnvironmentAuthenticationStateProvider hostAuth)
                throw new InvalidOperationException("The authentication state provider does not accept a host-set user.");
            hostAuth.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
            return scope;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    /// <summary>The choices a save names the officers with: the answering officer first, then the others in their parts.</summary>
    public static IReadOnlyList<OfficerChoice>? Choices(IReadOnlyDictionary<string, Guid> accounts, params (string Role, string? Key)[] parts)
    {
        var choices = parts
            .Where(p => p.Key is not null && accounts.ContainsKey(p.Key))
            .Select(p => new OfficerChoice(p.Role, accounts[p.Key!]))
            .ToList();
        // Without its answering officer the save would take the creator off, which the rules refuse: leave the record as is.
        return choices.Count > 0 && choices[0].Role == parts[0].Role ? choices : null;
    }
}
