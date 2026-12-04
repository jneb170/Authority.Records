using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Api;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Services;
using Modules.Records.UI.Setup;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 1.4 PR 4c: data the UI host serves outside MediatR, whether a page, a Razor Page, a minimal endpoint or a
/// file stream, must load through an audited request, so the audit trail sees every read. So nothing in
/// <c>Modules.Records.UI</c> reads the databases itself, but the few kinds of code that must, listed here with why:
/// <list type="bullet">
/// <item>the records database (<see cref="AppDbContext"/>, <see cref="IApplicationDbContext"/>, its factory): only the
/// demo, startup (<c>Program.cs</c>) and the health checks;</item>
/// <item>the accounts database (<see cref="AuthDbContext"/>, Identity's managers, <see cref="AccountsContextLease"/>):
/// only the account pages, the sign-in endpoints, the three administration services behind their recording proxies
/// (D15; that they resolve as proxies is <c>AdminServiceRegistrationTests</c>), the setup bootstrapper, the circuit's
/// security-stamp check, the demo's visitor accounts, startup and the health checks.</item>
/// </list>
/// Checked twice: by reflection, which sees what each type takes and keeps (its constructor, fields, properties and
/// method signatures, and the locals of its async methods and lambdas, which the compiler makes fields); and in the
/// sources, which see a context taken from a service provider and used at once.
/// </summary>
public sealed partial class UiDataAccessArchitectureTests
{
    private static readonly Type[] RecordsContexts = [typeof(AppDbContext), typeof(IApplicationDbContext), typeof(IApplicationDbContextFactory)];

    private static readonly Type[] AccountsContexts =
    [
        typeof(AuthDbContext),
        typeof(AccountsContextLease),
        typeof(UserManager<>),
        typeof(RoleManager<>),
        typeof(SignInManager<>),
        typeof(IUserStore<>),
        typeof(IRoleStore<>),
    ];

    private static readonly Assembly Ui = typeof(Program).Assembly;

    /// <summary>The types that may read the records database, and why.</summary>
    private static readonly Dictionary<Type, string> RecordsReaders = new()
    {
        [typeof(Program)] = "Startup: migrations, the demo reset, and the background services' wiring.",
        [typeof(HealthEndpoints)] = "Health checks read the database's reachability and migrations, never a record.",
        [typeof(DatabaseHealthCheck)] = "Health check: can the databases be reached.",
        [typeof(PendingMigrationsHealthCheck)] = "Health check: are migrations pending.",
        [typeof(OutboxLagHealthCheck)] = "Health check: how far behind the outbox is.",
    };

    /// <summary>The types that may read the accounts database, and why.</summary>
    private static readonly Dictionary<Type, string> AccountsReaders = new()
    {
        [typeof(Program)] = "Startup: migrations, and the demo reset.",
        [typeof(AuthApiEndpoints)] = "The API's sign-in and sign-out, audited by SignInAuditRecorder.",
        [typeof(UserManagementService)] = "Behind its recording proxy (D15).",
        [typeof(AgencyManagementService)] = "Behind its recording proxy (D15).",
        [typeof(JurisdictionManagementService)] = "Behind its recording proxy (D15).",
        [typeof(AgencyMembership)] = "A helper the three administration services call with their own accounts context.",
        [typeof(SuperUserBootstrapper)] = "Creates the first Super account at startup.",
        [typeof(RevalidatingIdentityAuthenticationStateProvider)] =
            "Re-checks a circuit's security stamp, which ends a revoked session (recorded by the sign-in manager).",
        [typeof(HealthEndpoints)] = "Health checks read the database's reachability and migrations, never an account.",
        [typeof(DatabaseHealthCheck)] = "Health check: can the databases be reached.",
        [typeof(PendingMigrationsHealthCheck)] = "Health check: are migrations pending.",
    };

    /// <summary>Whole namespaces that may read both: the account pages (sign-in, second factor, sign-out) and the demo.</summary>
    private static readonly Dictionary<string, (bool Records, bool Accounts, string Why)> Namespaces = new()
    {
        ["Modules.Records.UI.Pages.Account"] = (false, true, "The account pages: sign-in and its second step, audited by the sign-in manager."),
        ["Modules.Records.UI.Demo"] = (true, true, "The demo's seeded data and visitor accounts."),
    };

    /// <summary>The source files that may name a context, matching the types above.</summary>
    private static readonly string[] RecordsSources = ["Program.cs", "Endpoints/HealthEndpoints.cs", "Demo/"];

    private static readonly string[] AccountsSources =
    [
        "Program.cs", "Endpoints/HealthEndpoints.cs", "Demo/", "Pages/Account/", "Api/AuthApiEndpoints.cs",
        "Services/UserManagementService.cs", "Services/AgencyManagementService.cs", "Services/JurisdictionManagementService.cs",
        "Services/AgencyMembership.cs", "Setup/SuperUserBootstrapper.cs", "Services/RevalidatingIdentityAuthenticationStateProvider.cs",
    ];

    [Fact]
    public void Only_the_demo_startup_and_health_checks_take_the_records_database()
    {
        var offenders = Holders(RecordsContexts)
            .Where(h => !RecordsReaders.ContainsKey(h.Owner) && !AllowedNamespace(h.Owner, records: true))
            .Select(h => $"{h.Owner.FullName} ({h.Where})")
            .Distinct()
            .ToList();

        Assert.True(offenders.Count == 0,
            "These UI types read the records database outside MediatR, so the audit trail would not see what they show. " +
            "Send an audited request instead (roadmap 1.4):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Only_the_account_code_takes_the_accounts_database()
    {
        var offenders = Holders(AccountsContexts)
            .Where(h => !AccountsReaders.ContainsKey(h.Owner) && !AllowedNamespace(h.Owner, records: false))
            .Select(h => $"{h.Owner.FullName} ({h.Where})")
            .Distinct()
            .ToList();

        Assert.True(offenders.Count == 0,
            "These UI types read or change accounts outside the audited paths. Go through IUserManagementService (D15) or a " +
            "MediatR request, or add the type to AccountsReaders with why it is audited:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void No_other_source_file_names_a_database()
    {
        var root = Path.Combine(RepositoryRoot(), "Modules.Records.UI");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)
                                 || f.EndsWith(".cshtml", StringComparison.Ordinal)))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;

            var code = string.Join('\n', File.ReadLines(file).Select(StripComment));
            if (RecordsName().IsMatch(code) && !RecordsSources.Any(relative.StartsWith))
                offenders.Add($"{relative}: the records database");
            if (AccountsName().IsMatch(code) && !AccountsSources.Any(relative.StartsWith))
                offenders.Add($"{relative}: the accounts database");
        }

        Assert.True(offenders.Count == 0,
            "These files name a database outside the audited paths (roadmap 1.4 PR 4c). Load through an audited request, " +
            "or allow the file here and its type in the reflection tests, with why:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_allow_lists_name_only_types_that_still_take_a_database()
    {
        // A stale entry would let a later change to that type through unchecked. Startup and the health endpoints'
        // registration take their contexts from a service provider, which only the source check sees.
        Type[] locators = [typeof(Program), typeof(HealthEndpoints)];
        var records = Holders(RecordsContexts).Select(h => h.Owner).ToHashSet();
        var accounts = Holders(AccountsContexts).Select(h => h.Owner).ToHashSet();
        Assert.Empty(RecordsReaders.Keys.Where(t => !records.Contains(t) && !locators.Contains(t)).Select(t => t.Name));
        Assert.Empty(AccountsReaders.Keys.Where(t => !accounts.Contains(t) && !locators.Contains(t)).Select(t => t.Name));
    }

    [Fact]
    public void The_checks_find_a_type_that_takes_a_database()
    {
        // The reflection would pass on anything if it saw nothing: it must find the services it allows.
        var accounts = Holders(AccountsContexts).Select(h => h.Owner).ToHashSet();
        Assert.Contains(typeof(UserManagementService), accounts);
        Assert.Contains(typeof(RevalidatingIdentityAuthenticationStateProvider), accounts);
        Assert.Contains(typeof(DatabaseHealthCheck), Holders(RecordsContexts).Select(h => h.Owner));
        Assert.Matches(RecordsName(), "scope.ServiceProvider.GetRequiredService<AppDbContext>()");
        Assert.Matches(AccountsName(), "[Inject] UserManager<ApplicationUser> Users { get; set; }");
        Assert.DoesNotMatch(AccountsName(), StripComment("/// Reads <c>AuthDbContext</c> without MediatR."));
    }

    private static bool AllowedNamespace(Type owner, bool records) =>
        Namespaces.Any(n => owner.Namespace is { } ns
                            && (ns == n.Key || ns.StartsWith(n.Key + ".", StringComparison.Ordinal))
                            && (records ? n.Value.Records : n.Value.Accounts));

    /// <summary>Every UI type that takes or keeps one of <paramref name="contexts"/>, by its outermost declaring type.</summary>
    private static IEnumerable<(Type Owner, string Where)> Holders(Type[] contexts)
    {
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var type in Ui.GetTypes())
        {
            var owner = Outermost(type);
            foreach (var constructor in type.GetConstructors(Declared))
                foreach (var parameter in constructor.GetParameters().Where(p => Names(p.ParameterType, contexts)))
                    yield return (owner, $"{type.Name} takes {parameter.ParameterType.Name}");
            foreach (var field in type.GetFields(Declared).Where(f => Names(f.FieldType, contexts)))
                yield return (owner, $"{type.Name}.{field.Name}");
            foreach (var property in type.GetProperties(Declared).Where(p => Names(p.PropertyType, contexts)))
                yield return (owner, $"{type.Name}.{property.Name}");
            foreach (var method in type.GetMethods(Declared))
            {
                if (Names(method.ReturnType, contexts) || method.GetParameters().Any(p => Names(p.ParameterType, contexts)))
                    yield return (owner, $"{type.Name}.{method.Name}");
            }
        }
    }

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is { } outer)
            type = outer;
        return type;
    }

    private static bool Names(Type type, Type[] contexts)
    {
        if (type.IsByRef || type.IsArray || type.IsPointer)
            return Names(type.GetElementType()!, contexts);
        if (contexts.Contains(type) || (type.IsGenericType && contexts.Contains(type.GetGenericTypeDefinition())))
            return true;
        return type.IsGenericType && !type.IsGenericTypeDefinition && type.GetGenericArguments().Any(a => Names(a, contexts));
    }

    /// <summary>A line without its comment: a doc comment may name a context, as this class's does.</summary>
    private static string StripComment(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("///", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith('*') || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith("@*", StringComparison.Ordinal))
            return string.Empty;
        var comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 && !line[..comment].Contains("http", StringComparison.Ordinal) ? line[..comment] : line;
    }

    [GeneratedRegex(@"\b(AppDbContext|IApplicationDbContext|IApplicationDbContextFactory)\b")]
    private static partial Regex RecordsName();

    [GeneratedRegex(@"\b(AuthDbContext|AccountsContextLease|IUserStore<|IRoleStore<)|\b(UserManager|RoleManager|SignInManager)<")]
    private static partial Regex AccountsName();

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
