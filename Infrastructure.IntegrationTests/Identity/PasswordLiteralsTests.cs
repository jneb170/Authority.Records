using System.Text.RegularExpressions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Every password the repository writes down for an account to have, in the seeders, <c>scripts/</c>, <c>web/e2e/</c> and the
/// test projects, passes the password rules (roadmap 1.5 PR 6a), so no default or test account stops working, a fresh demo
/// still seeds and CI still signs in. A literal refused on purpose is listed in <see cref="RefusedOnPurpose"/> with why.
/// </summary>
public sealed partial class PasswordLiteralsTests : IDisposable
{
    /// <summary>Literals the rules refuse, each kept on purpose; the test checks each is still found and still refused.</summary>
    private static readonly Dictionary<string, string> RefusedOnPurpose = new()
    {
        ["Demo@1234"] = "the shared demo account's published password, exempt only while the demo runs (D16)",
        ["DemoAdmin@1234"] = "the demo admin's legacy default, which the seeder looks for to replace; never set",
        ["short"] = "a reset that must be refused (AdminServiceAuditProxyTests)",
        ["passwordpassword"] = "a listed password the password tests refuse",
        ["ILoveMyFamily"] = "a listed password the password tests refuse",
        ["Local-Admin-1!"] = "the old local demo default, which DemoSeederPasswordTests shows the seeder refuses",
        ["Change-Me-1!"] = "the old configuration example, which DemoSeederPasswordTests shows the seeder replaces",
    };

    /// <summary>Literals the scan must find, so a pattern that stops matching fails here rather than checking nothing.</summary>
    private static readonly string[] Expected =
    [
        "Orchard-Signal-Basalt-3", "Granite-Meadow-Lantern-5", "Juniper-Canyon-Ledger-8", "Birch-Harbor-Compass-6",
        "Maple-Quarry-Beacon-9", "Amber-Harbor-Lantern-7", "Api-Test-Pass-1!", "N3w-Passw0rd!",
    ];

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _demoAgency = Guid.NewGuid();

    public PasswordLiteralsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAuditWriter>(new CapturingAuditWriter());
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Database.EnsureCreated();
        // The agency the local demo's accounts belong to, so its name is a context word as it is there.
        db.Agencies.Add(Agency.CreateWithId(_demoAgency, Guid.NewGuid(), "Demo Police Department", "DPD"));
        db.SaveChanges();
    }

    [Fact]
    public async Task Every_password_literal_passes_the_rules()
    {
        var literals = Scan();
        Assert.All(Expected, e => Assert.Contains(e, literals.Keys));

        var refused = new List<string>();
        foreach (var (literal, where) in literals)
        {
            if (RefusedOnPurpose.ContainsKey(literal))
                continue;
            // The accounts the scripts sign in as (the demo admin and the local Super, with their context words), and one with
            // no names.
            foreach (var user in new[] { DemoAdmin(), LocalSuper(), Nameless() })
            {
                var result = await ValidateAsync(user, literal);
                if (!result.Succeeded)
                    refused.Add($"\"{literal}\" ({string.Join(", ", where)}) for {user.Email}: " +
                                string.Join(", ", result.Errors.Select(e => e.Code)));
            }
        }

        Assert.True(refused.Count == 0, "Refused by the password rules:\n" + string.Join("\n", refused.Distinct()));
    }

    [Fact]
    public async Task Each_literal_refused_on_purpose_is_still_written_and_still_refused()
    {
        var literals = Scan();
        foreach (var literal in RefusedOnPurpose.Keys)
        {
            Assert.True(literals.ContainsKey(literal), $"\"{literal}\" is no longer written anywhere scanned: remove it from RefusedOnPurpose.");
            Assert.False((await ValidateAsync(DemoAdmin(), literal)).Succeeded && (await ValidateAsync(LocalSuper(), literal)).Succeeded
                         && (await ValidateAsync(Nameless(), literal)).Succeeded,
                $"\"{literal}\" is accepted now: remove it from RefusedOnPurpose.");
        }
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>Each literal found, with the files it is in (relative to the repository).</summary>
    private static Dictionary<string, SortedSet<string>> Scan()
    {
        var root = RepositoryRoot();
        var found = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        IEnumerable<string> Files(string directory, params string[] patterns) =>
            patterns.SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, directory), p, SearchOption.AllDirectories))
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "node_modules"));

        var csharp = new[] { "Infrastructure.IntegrationTests", "Modules.Records.UI.Tests", "Modules.Records.Application.Tests",
                "Modules.Records.Domain.Tests", "Api.Tests", Path.Combine("Modules.Records.UI", "Demo"), Path.Combine("Modules.Records.UI", "Setup") }
            .SelectMany(d => Files(d, "*.cs"))
            .Append(Path.Combine(root, "Modules.Records.UI", "Program.cs"));
        foreach (var file in csharp)
            Collect(file, CSharpPatterns());
        foreach (var file in Files("scripts", "*.sh", "*.js", "*.mjs", "*.ts", "*.py").Concat(Files(Path.Combine("web", "e2e"), "*.ts")))
            Collect(file, ScriptPatterns());
        return found;

        void Collect(string file, Regex[] patterns)
        {
            var text = File.ReadAllText(file);
            foreach (var pattern in patterns)
                foreach (Match match in pattern.Matches(text))
                {
                    var literal = match.Groups["password"].Value;
                    if (!found.TryGetValue(literal, out var files))
                        found[literal] = files = new SortedSet<string>(StringComparer.Ordinal);
                    files.Add(Path.GetRelativePath(root, file));
                }
        }
    }

    // A named password constant or variable (not a configuration key's name); a password given to UserManager or the user management service (the last
    // literal argument of a reset or change, the new password); a password the demo host is configured with.
    [GeneratedRegex("""string\s+(?!\w*Key\b)\w*Password\w*\s*=\s*"(?<password>[^"]*)"|\.(?:CreateAsync|AddPasswordAsync)\(\s*[\w.!]+\s*,\s*"(?<password>[^"]+)"\s*\)|(?:ResetPasswordAsync|ChangePasswordAsync)\([^;]*?,\s*"(?<password>[^"]+)"\s*\)|"(?:Demo:AdminPassword|Bootstrap:SuperUserPassword)"\s*,\s*"(?<password>[^"]+)\x22""")]
    private static partial Regex CSharpPassword();

    private static Regex[] CSharpPatterns() => [CSharpPassword()];

    // A default in a script (DEMO_*_PASSWORD:-value, or "default value" in its comment), a fallback in JavaScript or
    // TypeScript (PASSWORD ?? 'value', PASSWORD || 'value'), and a password constant or property there.
    [GeneratedRegex("""DEMO_\w*PASSWORD:-(?<password>[^}"\s]+)\}|DEMO_\w*PASSWORD[^\n]*?\(default (?<password>[^),\s]+)|DEMO_\w*PASSWORD,\s*default\s+(?://\s*)?(?<password>[^)\s]+)\)|PASSWORD\s*(?:\?\?|\|\|)\s*'(?<password>[^']+)'|const\s+password\s*=\s*'(?<password>[^']+)'|\bpassword:\s*'(?<password>[^']+)'""")]
    private static partial Regex ScriptPassword();

    private static Regex[] ScriptPatterns() => [ScriptPassword()];

    private ApplicationUser DemoAdmin() => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserName = "admin@demo.authorityrecords.dev",
        Email = "admin@demo.authorityrecords.dev",
        FirstName = "Demo",
        LastName = "Admin",
        AgencyId = _demoAgency,
    };

    /// <summary>The local demo's Super user, as <c>SuperUserBootstrapper</c> makes it: in no agency.</summary>
    private static ApplicationUser LocalSuper() => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserName = "super@demo.authorityrecords.dev",
        Email = "super@demo.authorityrecords.dev",
        FirstName = "System",
        LastName = "Super",
    };

    private static ApplicationUser Nameless() => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserName = "x@example.com",
        Email = "x@example.com",
    };

    private async Task<IdentityResult> ValidateAsync(ApplicationUser user, string password)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.PasswordValidators.Single().ValidateAsync(users, user, password);
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Authority.Records.sln not found above the test's directory.");
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
