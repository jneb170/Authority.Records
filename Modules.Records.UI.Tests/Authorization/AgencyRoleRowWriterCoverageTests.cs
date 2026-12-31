using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Agency role rows (<c>AgencyRole</c>: a role's stored permissions or legacy basis, one row per changed role) are written
/// by <c>AgencyRoleWriter</c> (the role commands: version check, D37, save, cache dropped) and by a few other places
/// that cannot go through it: the configuration import, start-up data steps and the demo seed. Each of those must hold
/// "nobody grants what they do not hold" and drop the role cache by its own means, so a new writer is a decision, not an
/// accident. This guard fails when product code adds, changes or removes a role row anywhere not listed below: route the
/// new code through <c>AgencyRoleWriter</c>, or list it with the reason it cannot (and the review pack in
/// <c>Documents/area-maps/roles-assignments.md</c> applies to it).
/// </summary>
public sealed partial class AgencyRoleRowWriterCoverageTests
{
    /// <summary>Where role rows are written, relative to the solution root, and why that place may.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Roles/Commands/AgencyRoleWriter.cs"] = "The writer of the role commands: version check, D37 (nobody grants what they do not hold), save, cache dropped.",
        ["Modules.Records.Application/Configurations/Transfer/ImportAgencyConfigurationCommand.cs"] = "The configuration import: applies the planned roles under the importer's own holdings (PlanRoles) and drops the cache itself.",
        ["Modules.Records.Application/Configurations/Setup/AgencySetupStructure.cs"] = "Agency setup (1.3R PR 9): names and retires default roles of an agency not made yet, never a grant (the request cannot carry one); SetUpAgencyHandler drops the cache.",
        ["Shared.Infrastructure/Persistence/LegacyRoleBasis.cs"] = "Start-up step: keeps an agency's earlier role sets as legacy-basis rows so a release changes nobody's access.",
        ["Shared.Infrastructure/Persistence/EditedRoleDefaultsGrant.cs"] = "Start-up step: adds a new default grant to roles an agency already edited (shared by the evidence and NIBRS-submit steps), as the system.",
        ["Shared.Infrastructure/Persistence/EditedAdminAuditManageGrant.cs"] = "Start-up step: adds the audit-management grant to an edited Admin role, as the system.",
        ["Shared.Infrastructure/Persistence/RetiredPermissionCleanup.cs"] = "Start-up step (classic A3b): takes a retired permission off the roles an agency edited, as the system, its change rows through the application; OneTimeDataStep drops the cache.",
        ["Shared.Infrastructure/Persistence/Migrations/EditedRoleGrant.cs"] = "Migration data step (raw SQL): grants a new permission to roles an agency already edited, with its change rows.",
        ["Shared.Infrastructure/Persistence/Migrations/RestrictedJuvenileGrant.cs"] = "Migration data step (raw SQL): grants the restricted-juvenile permissions to edited roles, with its change rows.",
        ["Shared.Infrastructure/Persistence/Migrations/ArrestReviewData.cs"] = "Migration data step (raw SQL): grants the arrest-review permissions to edited roles, with its change rows.",
        ["Modules.Records.UI/Demo/DemoRelease.cs"] = "Demo seed: gives the demo Supervisor role the release permissions, at start-up.",
        ["Modules.Records.UI/Demo/DemoPublicOutputs.cs"] = "Demo seed: gives the demo Supervisor role the public-output permissions, at start-up.",
        ["Modules.Records.UI/Demo/DemoRoles.cs"] = "Demo seed: makes the demo agency's own reserve officer role (1.3R PR 3a), a copy of Officer held by nobody, at start-up.",
    };

    // The list is per file, not per call: a second writer added inside a listed file is not flagged, so review a diff that
    // touches a listed file as a role writer.
    [Fact]
    public void Only_the_listed_places_write_agency_role_rows()
    {
        var offenders = RoleRowWritingFiles(FindSolutionRoot()).Where(path => !Allowed.ContainsKey(path)).ToList();

        Assert.True(offenders.Count == 0,
            "These files add, change or remove agency role rows outside AgencyRoleWriter and the listed writers, so they may "
            + "skip D37 and the cache drop: " + string.Join(", ", offenders));
    }

    [Fact]
    public void The_allow_list_names_files_that_exist_and_still_write_role_rows()
    {
        // A stale entry would let a new file of the same name through unnoticed.
        var root = FindSolutionRoot();
        var found = RoleRowWritingFiles(root);
        foreach (var (path, reason) in Allowed)
        {
            Assert.True(File.Exists(Path.Combine(root, path)), $"{path} is on the allow-list but does not exist.");
            Assert.Contains(path, found);
            Assert.False(string.IsNullOrWhiteSpace(reason), $"{path} is on the allow-list without a reason.");
        }
    }

    [Theory]
    [InlineData("db.AgencyRoles.Add(row);")]
    [InlineData("_dbContext.AgencyRoles.AddRange(rows);")]
    [InlineData("db.AgencyRoles.Remove(row);")]
    [InlineData("db.AgencyRoles\n    .Where(r => r.AgencyId == id)\n    .ExecuteDeleteAsync(ct);")]
    [InlineData("db.AgencyRoles.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(r => r.Permissions, null), ct);")]
    [InlineData("var row = AgencyRole.Create(jurisdictionId, agencyId, name);")]
    [InlineData("db.Add(AgencyRole.CreateCustom(jurisdictionId, agencyId, key, name, null, null, grants, null));")]
    [InlineData("role.SetPermissions(grants, defaults);")]
    [InlineData("role.AcceptDefaults(accepted, defaults, stillPending);")]
    [InlineData("if (row.KeepOnLegacyBasis(kept)) { }")]
    [InlineData("db.Set<AgencyRole>().Add(row);")]
    [InlineData("db.Set<AgencyRole>().Where(r => r.Open).ExecuteDeleteAsync(ct);")]
    [InlineData("migrationBuilder.UpdateData(table: \"AgencyRoles\", keyColumn: \"Id\", keyValue: id, column: \"Permissions\", value: null);")]
    [InlineData("var sql = \"update \\\"AgencyRoles\\\" set x = 1\";")]
    [InlineData("var sql = \"UPDATE public.\\\"AgencyRoles\\\" SET x = 1\";")]
    [InlineData("public const string Grant = \"UPDATE \\\"AgencyRoles\\\" SET \\\"Permissions\\\" = NULL\";")]
    [InlineData("await db.Database.ExecuteSqlRawAsync(\"UPDATE \\\"AgencyRoles\\\" SET \\\"Permissions\\\" = NULL\");")]
    public void The_scan_recognises_each_way_of_writing_a_role_row(string code) =>
        Assert.True(WritesRoleRows(code), code);

    [Theory]
    [InlineData("var rows = await db.AgencyRoles.AsNoTracking().Where(r => r.AgencyId == id).ToListAsync(ct);")]
    [InlineData("await db.Invoices.Where(i => i.Open).ExecuteDeleteAsync(ct);")]
    [InlineData("// role.SetPermissions(grants, defaults); is the writer's call")]
    [InlineData("var granted = row.EffectiveGrants(defaults);")]
    [InlineData("if (await db.AgencyRoles.AnyAsync(ct)) { await db.Invoices.ExecuteDeleteAsync(ct); }")]
    public void The_scan_ignores_reads_comments_and_other_tables(string code) =>
        Assert.False(WritesRoleRows(code), code);

    [Fact]
    public void The_scan_skips_agent_worktrees_build_output_and_tests_and_nothing_else()
    {
        var parent = Path.Combine(Path.GetTempPath(), "role-row-scan-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "bin", "Authority.Records");
        string[] scanned =
        [
            "Modules.Records.UI/Services/NewEntryPoint.cs",
            "Shared.Infrastructure/Persistence/NewStep.cs",
            ".claude/skills/some-skill/Example.cs",
            "Modules.Records.UI/.claude/worktrees/Nested.cs",
        ];
        string[] skipped =
        [
            ".claude/worktrees/agent-1/Modules.Records.UI/Services/NewEntryPoint.cs",
            "Modules.Records.UI/bin/Release/Generated.cs",
            "Modules.Records.UI/obj/Release/Generated.cs",
            "web/node_modules/package/Tool.cs",
            "Modules.Records.UI.Tests/Authorization/Fixture.cs",
            "Infrastructure.IntegrationTests/Identity/Fixture.cs",
        ];
        try
        {
            foreach (var path in scanned.Concat(skipped))
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "db.AgencyRoles.Add(row);");
            }
            File.WriteAllText(Path.Combine(root, "Modules.Records.UI/Services/NoRoleWrite.cs"), "var rows = db.AgencyRoles.ToList();");

            Assert.Equal(scanned.Order(StringComparer.Ordinal), RoleRowWritingFiles(root).Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(parent))
                Directory.Delete(parent, recursive: true);
        }
    }

    // A write is: a call that adds, removes or attaches a role row on the set; a bulk update or delete on the set (a chain
    // that may span lines, ended by the statement's semicolon); a new row by its factory; either mutator of the entity;
    // or raw SQL that names the table.
    [GeneratedRegex(
        @"\b(AgencyRoles|Set\s*<\s*AgencyRole\s*>\s*\(\s*\))\s*\.\s*(Add|AddAsync|AddRange|AddRangeAsync|Remove|RemoveRange|Attach|AttachRange|Update|UpdateRange)\s*\("
        + @"|\b(AgencyRoles|Set\s*<\s*AgencyRole\s*>\s*\(\s*\))[^;{}]*?\.\s*Execute(Update|Delete)(Async)?\s*\("
        + @"|\bAgencyRole\s*\.\s*Create(Custom)?\s*\("
        + @"|\.\s*(SetPermissions|AcceptDefaults)\s*\("
        + @"|\.\s*KeepOnLegacyBasis\s*\("
        + @"|\bExecuteSql\w*\s*\([^;]*\bAgencyRoles\b"
        + @"|\b(Insert|Update|Delete)Data\s*\([^;]*""AgencyRoles"""
        + @"|\b(UPDATE|INSERT\s+INTO|DELETE\s+FROM)\s+(\w+\s*\.\s*)?(\\?""|\\\\"")?AgencyRoles\b",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RoleRowWrite();

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex LineComment();

    private static bool WritesRoleRows(string source) => RoleRowWrite().IsMatch(LineComment().Replace(source, string.Empty));

    /// <summary>The product files under <paramref name="root"/>, relative to it, that write agency role rows.</summary>
    private static List<string> RoleRowWritingFiles(string root)
    {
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
            .Where(path => WritesRoleRows(File.ReadAllText(Path.Combine(root, path))))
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

    // An agent's worktree is a second copy of the repository: scanning it would report that copy's allowed files twice.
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
