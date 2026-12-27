using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 1.6D: a Blazor circuit, and a page's prerender, are each one DI scope, and the requests in them run at once.
/// EF refuses a second operation on a context while one is running ("A second operation was started on this context
/// instance"). SQLite mostly hid it, because its async calls finish synchronously; on PostgreSQL the home page broke.
/// So nothing the app registers may keep a context that requests share:
/// <list type="bullet">
/// <item>the accounts context, <see cref="UserManager{TUser}"/> and the other Identity services built on it are one per
/// scope, so no service of any lifetime holds them;</item>
/// <item>the records context is transient, so only a service that lives as long as its scope (a scoped service, or a
/// transient one it holds) shares it;</item>
/// <item>a component lives as long as it is shown, so none injects either.</item>
/// </list>
/// Take a context per call instead: <see cref="AccountsContextLease"/> or <see cref="IApplicationDbContextFactory"/>.
/// Checked from the host's own registrations, on SQLite, so it needs no PostgreSQL. A service registered through a
/// factory (<c>AddScoped&lt;IFoo&gt;(sp =&gt; ...)</c>) cannot be inspected this way: keep contexts out of factories.
/// </summary>
public sealed class ScopedContextHolderTests
{
    /// <summary>One per scope: whoever holds one shares it with every other request in the scope.</summary>
    private static readonly Type[] ScopeAccounts =
    [
        typeof(AuthDbContext),
        typeof(UserManager<ApplicationUser>),
        typeof(RoleManager<IdentityRole>),
        typeof(SignInManager<ApplicationUser>),
        typeof(IUserStore<ApplicationUser>),
        typeof(IRoleStore<IdentityRole>),
    ];

    /// <summary>Transient: shared only by what lives as long as its scope.</summary>
    private static readonly Type[] RecordsContexts = [typeof(AppDbContext), typeof(IApplicationDbContext)];

    /// <summary>Holders that run one request at a time, so never share their context with another, and why.</summary>
    private static readonly Dictionary<Type, string> Allowed = new()
    {
        [typeof(AuditingSignInManager)] =
            "Identity's sign-in manager: the sign-in pages and the sign-in endpoint, one request per sign-in.",
        [typeof(AuditingUserManager)] =
            "Is the scope's UserManager<ApplicationUser> (roadmap 1.4, recording refused password changes): holding the "
            + "scope's user store is what UserManager does, and every service that holds a UserManager is checked here.",
        [typeof(RecordsAuthenticatorTokenProvider)] =
            "Checks an authenticator code for the UserManager that made it (roadmap 1.5 PR 5a), which reads the key through the "
            + "same context: at sign-in, enrolment and an unlock, each inside one request; never from a circuit.",
        [typeof(PasswordRecheck)] =
            "Looks again at the password of a sign-in for the sign-in manager (roadmap 1.5 PR 6b, D14) and saves what it found "
            + "on that account, inside the sign-in's one request; never from a circuit.",
        [typeof(RecordsUserClaimsPrincipalFactory)] =
            "Builds the principal at sign-in and on the cookie's revalidation, each inside one request.",
        [typeof(ActiveUserSecurityStampValidator)] =
            "Validates the cookie once per request, before the request's own work starts.",
        [typeof(SessionReauthenticator)] =
            "Reads the session's status and unlocks or re-authenticates it for the unlock page and the reauthenticate "
            + "endpoint (roadmap 1.5 PR 3a), each inside one request; never from a circuit.",
        [typeof(OwnPasswordChange)] =
            "A user's own password change for the set-password page (roadmap 1.5 PR 6b-1, D15): reads the account and "
            + "changes it inside that page's one request, and issues its cookie again; never from a circuit.",
        [typeof(Modules.Records.UI.Demo.DemoVisitorAccounts)] =
            "Creates a demo visitor's account for the sign-in page or a change of role, in that one request.",
        [typeof(Modules.Records.UI.Demo.DemoEntry)] =
            "Signs a demo visitor in for the sign-in page, or in to their account for another role for the demo-role endpoint, each "
            + "inside one request; never from a circuit.",
        [typeof(global::Shared.Infrastructure.Outbox.OutboxCleanupProcessor)] =
            "Resolved by OutboxCleanupService in a scope of its own for each pass, and called once in it.",
    };

    [Fact]
    public async Task No_registered_service_keeps_a_context_that_requests_share()
    {
        var host = new RegistrationCapturingHost();
        List<ServiceDescriptor> registrations;
        try
        {
            _ = host.Services;
            registrations = host.Registrations!;
        }
        finally
        {
            await ((IAsyncLifetime)host).DisposeAsync(); // closes the in-memory databases too
        }

        var byService = registrations
            .GroupBy(d => d.ServiceType)
            .ToDictionary(g => g.Key, g => g.Last());

        var offenders = new List<string>();
        foreach (var descriptor in registrations)
        {
            if (descriptor.IsKeyedService
                || descriptor.Lifetime == ServiceLifetime.Singleton
                || descriptor.ImplementationType is not { } implementation
                || !IsOurs(implementation)
                || Allowed.ContainsKey(implementation))
                continue;

            var held = Held(implementation, byService, []);
            held.AddRange(Constructors(implementation).SelectMany(c => c.GetParameters())
                .Where(p => IsOneRequestHolder(p.ParameterType, byService))
                .Select(p => (typeof(UserManager<ApplicationUser>), $" through {Name(p.ParameterType)}, allowed only for one request")));
            var accounts = held.Where(h => ScopeAccounts.Contains(h.Type)).ToList();
            var records = descriptor.Lifetime == ServiceLifetime.Scoped
                ? held.Where(h => RecordsContexts.Contains(h.Type)).ToList()
                : [];
            foreach (var (type, path) in accounts.Concat(records))
                offenders.Add($"{implementation.FullName} ({descriptor.Lifetime}) holds {Name(type)}{path}");
        }

        Assert.True(offenders.Count == 0,
            "These services keep a context that the scope's concurrent requests would share. Take one per call "
            + "(AccountsContextLease, IApplicationDbContextFactory), or add the holder to Allowed with why it never "
            + "runs two requests at once. A lease's Users is raw Identity: a change to another user's account, roles or "
            + "agencies goes through IUserManagementService, which applies D27, D37 and the agency boundary:\n"
            + string.Join("\n", offenders.Distinct()));
    }

    [Fact]
    public void No_component_injects_a_context()
    {
        var offenders = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ComponentBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null
                            && (ScopeAccounts.Contains(p.PropertyType) || RecordsContexts.Contains(p.PropertyType)
                                || Allowed.ContainsKey(p.PropertyType)))
                .Select(p => $"{t.FullName}.{p.Name} ({Name(p.PropertyType)})"))
            .ToList();

        Assert.True(offenders.Count == 0,
            "These components inject a context, which lives as long as the component and is shared by its handlers: "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void The_allow_list_names_services_that_still_hold_a_shared_context()
    {
        // A stale entry would let a later change to that type through unchecked.
        foreach (var type in Allowed.Keys)
            Assert.True(Constructors(type).SelectMany(c => c.GetParameters()).Any(p => ScopeAccounts.Contains(p.ParameterType) || RecordsContexts.Contains(p.ParameterType)),
                $"{type.FullName} is on the allow-list but no longer holds a context.");
    }

    // What an instance of the type keeps for its lifetime: its constructor parameters, and through a transient one
    // (built for it alone, and kept), what that keeps in turn. A scoped or singleton dependency is checked on its own.
    private static List<(Type Type, string Path)> Held(
        Type implementation, IReadOnlyDictionary<Type, ServiceDescriptor> byService, HashSet<Type> visiting)
    {
        if (!visiting.Add(implementation))
            return [];

        var held = new List<(Type, string)>();
        foreach (var parameter in Constructors(implementation).SelectMany(c => c.GetParameters()))
        {
            var type = parameter.ParameterType;
            if (ScopeAccounts.Contains(type) || RecordsContexts.Contains(type))
            {
                held.Add((type, ""));
                continue;
            }

            if (byService.TryGetValue(type, out var dependency)
                && dependency is { Lifetime: ServiceLifetime.Transient, IsKeyedService: false, ImplementationType: { } inner }
                && IsOurs(inner)
                && !Allowed.ContainsKey(inner))
                held.AddRange(Held(inner, byService, visiting).Select(h => (h.Type, $" through {inner.Name}{h.Path}")));
        }

        visiting.Remove(implementation);
        return held;
    }

    // An allowed holder (or a service it is registered as) is fine in its one request, but whoever keeps it shares its
    // context: a circuit-scoped service that took the sign-in audit recorder would share the scope's user manager.
    private static bool IsOneRequestHolder(Type type, IReadOnlyDictionary<Type, ServiceDescriptor> byService) =>
        Allowed.ContainsKey(type)
        || (byService.TryGetValue(type, out var registered) && !registered.IsKeyedService
            && registered.ImplementationType is { } implementation
            && Allowed.ContainsKey(implementation));

    private static ConstructorInfo[] Constructors(Type type) =>
        type.GetConstructors(BindingFlags.Instance | BindingFlags.Public);

    private static bool IsOurs(Type type) =>
        type.Namespace is { } ns && (ns.StartsWith("Modules.Records.", StringComparison.Ordinal)
                                     || ns.StartsWith("Shared.Infrastructure", StringComparison.Ordinal));

    private static string Name(Type type) =>
        type.IsGenericType ? $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().Select(a => a.Name))}>" : type.Name;

    /// <summary>The API tests' host, keeping the service registrations as the app made them.</summary>
    private sealed class RegistrationCapturingHost : ApiTestHost
    {
        public List<ServiceDescriptor>? Registrations { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => Registrations = [.. services]);
        }
    }
}
