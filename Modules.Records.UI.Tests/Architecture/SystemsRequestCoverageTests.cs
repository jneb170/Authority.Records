using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// The systems routes (<c>/api/v1/systems</c>, roadmap 1G.0 PR 3, D25) are API requests made by nobody: whatever asks "is this
/// an API request?" decides something about them too, and would as a rule have a signed-in person in mind. This lists every
/// place that asks, and every other place that reads the path under <c>/api</c>, with what a systems request gets there. A
/// new one fails until it is listed with its answer.
/// </summary>
public sealed partial class SystemsRequestCoverageTests
{
    /// <summary>By file under <c>Modules.Records.UI</c>: how often it asks, and what that means for a call with a key.</summary>
    private static readonly Dictionary<string, (int Asks, string ForASystem)> AskWhetherItIsTheApi = new(StringComparer.Ordinal)
    {
        ["Api/ApiRoutes.cs"] = (1, "The question itself."),
        ["Api/RecordsApi.cs"] = (4,
            "The tenant and the user: asked after 'is it a systems request?', which answers first. The cookie's two redirects: never reached, "
            + "since the cookie hands a systems request to the key's scheme. Problem details for every error, and no-store: the same."),
        ["Authorization/PageRefusalResultHandler.cs"] = (1,
            "A refusal of somebody signed in who may not: never one of a systems request, whose policy asks only for a key and so challenges."),
        ["Middleware/MfaEnforcementMiddleware.cs"] = (1, "Not run: Program.cs keeps a person's session checks off the systems routes."),
        ["Middleware/MustChangePasswordMiddleware.cs"] = (1, "Not run: Program.cs keeps a person's session checks off the systems routes."),
        ["Middleware/SessionStateMiddleware.cs"] = (3, "Not run: Program.cs keeps a person's session checks off the systems routes."),
        ["Services/UiAuditOrigin.cs"] = (1, "Asked after 'is it a systems request?': the row's source is Interface."),
        ["Services/UserAdministrationCaller.cs"] = (1,
            "The person administering users: no request marked for outside systems uses it, and the call's principal names nobody."),
    };

    /// <summary>Where the question is asked of the systems routes themselves.</summary>
    private static readonly string[] AskWhetherItIsASystem =
    [
        "Api/ApiRoutes.cs", "Api/RecordsApi.cs", "Api/Systems/SystemsApi.cs", "Api/Systems/SystemsCaller.cs", "Program.cs", "Services/UiAuditOrigin.cs",
    ];

    [Fact]
    public void Every_place_that_asks_whether_a_request_is_the_apis_has_an_answer_for_a_system()
    {
        var found = Sources().Select(f => (f.Path, Asks: ApiQuestion().Count(f.Code))).Where(f => f.Asks > 0)
            .ToDictionary(f => f.Path, f => f.Asks, StringComparer.Ordinal);

        Assert.Equal(AskWhetherItIsTheApi.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key} asks {a.Value.Asks} time(s)"),
            found.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key} asks {f.Value} time(s)"));
    }

    [Fact]
    public void The_systems_routes_are_told_apart_only_where_listed()
    {
        var found = Sources().Where(f => SystemsQuestion().IsMatch(f.Code)).Select(f => f.Path).Order(StringComparer.Ordinal);

        Assert.Equal(AskWhetherItIsASystem.Order(StringComparer.Ordinal), found);
    }

    [Fact]
    public void Nothing_else_reads_the_api_from_the_path()
    {
        // Another way to ask the same question would not be in the list above.
        var others = Sources().Where(f => f.Path != "Api/ApiRoutes.cs" && ApiPath().IsMatch(f.Code)).Select(f => f.Path).ToList();

        Assert.True(others.Count == 0, "Ask ApiRoutes instead of comparing the path here: " + string.Join(", ", others));
    }

    /// <summary>The host's sources without their comments, by path.</summary>
    private static IEnumerable<(string Path, string Code)> Sources()
    {
        var root = System.IO.Path.Combine(RepositoryRoot(), "Modules.Records.UI");
        return Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cshtml", StringComparison.Ordinal))
            .Select(f => (Full: f, Path: System.IO.Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Path.StartsWith("bin/", StringComparison.Ordinal) && !f.Path.StartsWith("obj/", StringComparison.Ordinal))
            .Select(f => (f.Path, Comments().Replace(File.ReadAllText(f.Full), string.Empty)));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"\bIsApiRequest\b")]
    private static partial Regex ApiQuestion();

    [GeneratedRegex(@"\bIsSystemsRequest\b|\bIsSystemsPath\b")]
    private static partial Regex SystemsQuestion();

    [GeneratedRegex(@"StartsWith(Segments)?\(\s*(""/api|ApiRoutes\.(Root|V1)\b(?!\.))")]
    private static partial Regex ApiPath();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex Comments();
}
