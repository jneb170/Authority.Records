using System.IO.Enumeration;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// The product's source files, for the guards that scan them (<see cref="UserRoleWriteCoverageTests"/>, whose tests hold the
/// walk itself, and <see cref="RoleMembershipCoverageTests"/>).
/// </summary>
internal static class ProductSource
{
    /// <summary>
    /// The files under <paramref name="root"/> with one of <paramref name="extensions"/>, relative to it with forward slashes,
    /// without build output, test projects and agents' worktrees.
    /// </summary>
    public static IEnumerable<string> Files(string root, params string[] extensions)
    {
        // The same walk as Directory.EnumerateFiles(root, "*.cs", AllDirectories), except that it never enters an agent's
        // worktree (its files are never listed, and a worktree removed while the scan runs cannot break it), and that it
        // also lists files ending in .CS or another casing of .cs.
        var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), EnumerationOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && HasOneOf(entry.FileName, extensions),
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !IsAgentWorktree(Relative(root, entry.ToFullPath()) + "/"),
        };
        return files
            .Select(path => Relative(root, path))
            .Where(path => !IsBuildOutput(path) && !IsTestProject(path));
    }

    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0, // hidden folders such as .claude and .github are scanned
        IgnoreInaccessible = false, // a folder the scan cannot read fails the test rather than going unchecked
    };

    private static bool HasOneOf(ReadOnlySpan<char> fileName, string[] extensions)
    {
        foreach (var extension in extensions)
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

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
}
