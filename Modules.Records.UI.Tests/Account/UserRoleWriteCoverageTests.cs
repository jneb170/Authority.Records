using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.3, D27 and D37: nobody changes their own roles, and nobody gives a role whose permissions they do not hold.
/// The rule is <c>UserRoleAssignmentRule</c>; until 1.3 PR 7 fronts user administration with a MediatR request, it is
/// enforced by <c>UserManagementService</c>, the only place a person changes another person's roles. This guard fails
/// when any other code adds an Identity role to a user, so a new entry point (an endpoint, an import, a page) cannot
/// quietly skip the rule: route it through the user administration service, or add it below with the reason it needs
/// no check (seeding, the demo, start-up).
/// </summary>
public sealed partial class UserRoleWriteCoverageTests
{
    /// <summary>Where roles may be added, relative to the solution root, and why.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Modules.Records.UI/Services/UserManagementService.cs"] = "User administration: applies UserRoleAssignmentRule (D27, D37).",
        ["Modules.Records.UI/Program.cs"] = "Start-up: the platform administrator and the first agency administrator, from configuration.",
        ["Modules.Records.UI/Setup/SuperUserBootstrapper.cs"] = "Start-up: the first Super account on a fresh database, from the host's configuration, once.",
        ["Modules.Records.UI/Demo/DemoSeeder.cs"] = "Demo seeding: the demo agency's accounts, at start-up.",
        ["Modules.Records.UI/Demo/DemoCases.cs"] = "Demo seeding: the demo investigators, at start-up.",
        ["Modules.Records.UI/Demo/DemoVisitorAccounts.cs"] = "Demo visitors: never more than the demo account they copy, never Super.",
    };

    [Fact]
    public void Only_user_administration_and_seeding_add_roles_to_users()
    {
        var root = FindSolutionRoot();
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path) && !IsTooling(root, path) && !IsTestProject(root, path))
            .Select(path => (Path: Relative(root, path), Text: File.ReadAllText(path)))
            .Where(file => RoleWrite().IsMatch(file.Text) && !Allowed.ContainsKey(file.Path))
            .Select(file => file.Path)
            .ToList();

        Assert.True(offenders.Count == 0,
            "These files add Identity roles to users outside user administration, so they skip D27 and D37 "
            + "(UserRoleAssignmentRule): " + string.Join(", ", offenders));
    }

    [Fact]
    public void The_allow_list_names_files_that_exist_and_still_add_roles()
    {
        // A stale entry would let a new file of the same name through unnoticed.
        var root = FindSolutionRoot();
        foreach (var path in Allowed.Keys)
        {
            var full = Path.Combine(root, path);
            Assert.True(File.Exists(full), $"{path} is on the allow-list but does not exist.");
            Assert.True(RoleWrite().IsMatch(File.ReadAllText(full)), $"{path} is on the allow-list but no longer adds roles.");
        }
    }

    [GeneratedRegex(@"\bAddToRoles?Async\s*\(")]
    private static partial Regex RoleWrite();

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    // A hidden folder at the root (.claude, .git, .github) holds tooling, not the product: an agent's worktree under
    // .claude/worktrees is a second copy of the code, and would read as role writes outside user administration (QA).
    private static bool IsTooling(string root, string path) => Relative(root, path).StartsWith('.');

    private static bool IsTestProject(string root, string path) =>
        Relative(root, path).Split('/')[0] is var project
        && (project.EndsWith(".Tests", StringComparison.Ordinal) || project.EndsWith("IntegrationTests", StringComparison.Ordinal));

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }
}
