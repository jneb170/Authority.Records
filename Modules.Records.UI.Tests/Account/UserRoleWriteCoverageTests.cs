using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.3, D27 and D37: nobody changes their own roles, and nobody gives a role whose permissions they do not hold.
/// The rule is <c>UserRoleAssignmentRule</c>, enforced for agency administrators by <c>UserRoleAssignment</c> before the role
/// writer (<c>UserRoleStore</c>, 1.3 PR 7b) writes, and by <c>UserManagementService</c> for the Super pages' role changes. This guard fails
/// when any other code adds an Identity role to a user, so a new entry point (an endpoint, an import, a page) cannot
/// quietly skip the rule: route it through the user administration service, or add it below with the reason it needs
/// no check (seeding, the demo, start-up).
/// </summary>
public sealed partial class UserRoleWriteCoverageTests
{
    /// <summary>Where roles may be added, relative to the solution root, and why.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/UserRoleStore.cs"] = "The role writer of user administration (1.3 PR 7b): UserRoleAssignment applies UserRoleAssignmentRule (D27, D37) and LastAdministratorRule before it writes.",
        ["Modules.Records.UI/Services/UserManagementService.cs"] = "User administration: roles only for a Super user (the Super pages' jurisdiction admins); an agency administrator's go through the role writer.",
        ["Modules.Records.UI/Program.cs"] = "Start-up: the platform administrator and the first agency administrator, from configuration.",
        ["Modules.Records.UI/Setup/SuperUserBootstrapper.cs"] = "Start-up: the first Super account on a fresh database, from the host's configuration, once.",
        ["Modules.Records.UI/Demo/DemoSeeder.cs"] = "Demo seeding: the demo agency's accounts, at start-up.",
        ["Modules.Records.UI/Demo/DemoCases.cs"] = "Demo seeding: the demo investigators, at start-up.",
        ["Modules.Records.UI/Demo/DemoRelease.cs"] = "Demo seeding: the demo records clerk (Records role, no password), at start-up.",
        ["Modules.Records.UI/Demo/DemoEvidence.cs"] = "Demo seeding: the demo evidence technician and witnessing officer (no password), at start-up.",
        ["Modules.Records.UI/Demo/DemoOfficers.cs"] = "Demo seeding: the demo patrol officers named on the seeded reports and arrests (Officer role, no password), at start-up.",
        ["Modules.Records.UI/Demo/DemoVisitorAccounts.cs"] = "Demo visitors: never more than the demo account they copy, never Super.",
    };

    [Fact]
    public void Only_user_administration_and_seeding_add_roles_to_users()
    {
        var offenders = RoleWritingFiles(FindSolutionRoot()).Where(path => !Allowed.ContainsKey(path)).ToList();

        Assert.True(offenders.Count == 0,
            "These files add Identity roles to users outside user administration, so they skip D27 and D37 "
            + "(UserRoleAssignmentRule): " + string.Join(", ", offenders));
    }

    [Fact]
    public void The_scan_finds_every_allowed_role_write_in_the_product()
    {
        // The scan's exclusions must never hide product code: each allowed file adds roles, so the scan must find it.
        var found = RoleWritingFiles(FindSolutionRoot());
        Assert.All(Allowed.Keys, path => Assert.Contains(path, found));
    }

    [Fact]
    public void The_scan_skips_agent_worktrees_build_output_and_tests_and_nothing_else()
    {
        // Under a folder named bin: only bin folders below the root are build output.
        var parent = Path.Combine(Path.GetTempPath(), "role-write-scan-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "bin", "Authority.Records");
        string[] scanned =
        [
            "Modules.Records.UI/Services/NewEntryPoint.cs",
            "Shared.Infrastructure/Identity/NewImport.cs",
            ".claude/skills/some-skill/Example.cs",
            ".claude/worktrees-notes/Note.cs",
            ".github/scripts/Tool.cs",
            "Modules.Records.UI/.claude/worktrees/Nested.cs",
        ];
        string[] skipped =
        [
            ".claude/worktrees/agent-1/Modules.Records.UI/Services/UserManagementService.cs",
            ".claude/worktrees/agent-1/Modules.Records.UI/Services/NewEntryPoint.cs",
            "Modules.Records.UI/bin/Release/Generated.cs",
            "Modules.Records.UI/obj/Release/Generated.cs",
            "web/node_modules/package/Tool.cs",
            "Modules.Records.UI.Tests/Account/Fixture.cs",
            "Infrastructure.IntegrationTests/Identity/Fixture.cs",
        ];
        try
        {
            foreach (var path in scanned.Concat(skipped))
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "await users.AddToRoleAsync(user, \"Administrator\");");
            }
            File.WriteAllText(Path.Combine(root, "Modules.Records.UI/Services/NoRoleWrite.cs"), "await users.UpdateAsync(user);");

            Assert.Equal(scanned.Order(StringComparer.Ordinal), RoleWritingFiles(root).Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(parent))
                Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void The_scan_fails_on_a_folder_it_cannot_read()
    {
        // A folder the scan cannot read must fail the guard, not go unchecked. Only a non-root user on Unix can be locked
        // out of a folder (CI runs as one); elsewhere the folder stays readable and this test has nothing to prove.
        if (OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(Path.GetTempPath(), "role-write-scan-" + Guid.NewGuid().ToString("N"));
        var locked = Path.Combine(root, "Modules.Records.UI", "Locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "Hidden.cs"), "await users.AddToRoleAsync(user, \"Administrator\");");
        try
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
            if (CanList(locked))
                return;

            Assert.Throws<UnauthorizedAccessException>(() => RoleWritingFiles(root));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool CanList(string directory)
    {
        try
        {
            _ = Directory.GetFileSystemEntries(directory);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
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

    /// <summary>The files under <paramref name="root"/>, relative to it, that add Identity roles to users.</summary>
    private static List<string> RoleWritingFiles(string root)
    {
        // The same walk as Directory.EnumerateFiles(root, "*.cs", AllDirectories), except that it never enters an agent's
        // worktree (its files are never listed, and a worktree removed while the scan runs cannot break it), and that it
        // also lists files ending in .CS or another casing of .cs.
        var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), EnumerationOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && entry.FileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !IsAgentWorktree(Relative(root, entry.ToFullPath()) + "/"),
        };
        return files
            .Select(path => Relative(root, path))
            .Where(path => !IsBuildOutput(path) && !IsTestProject(path))
            .Where(path => RoleWrite().IsMatch(File.ReadAllText(Path.Combine(root, path))))
            .ToList();
    }

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0, // hidden folders such as .claude and .github are scanned
        IgnoreInaccessible = false, // a folder the scan cannot read fails the test rather than going unchecked
    };

    // Judged on the path below the root, so a checkout that itself sits under a folder named bin or obj is still scanned.
    private static bool IsBuildOutput(string relative) =>
        relative.Split('/')[..^1].Any(folder => folder is "bin" or "obj" or "node_modules");

    // An agent's worktree (Claude Code's independent review) is a second copy of the repository: scanning it would report
    // that copy's allowed files as role writes outside user administration. The rest of .claude, and every other hidden
    // folder, is still scanned.
    private static bool IsAgentWorktree(string relative) => relative.StartsWith(".claude/worktrees/", StringComparison.Ordinal);

    private static bool IsTestProject(string relative) =>
        relative.Split('/')[0] is var project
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
