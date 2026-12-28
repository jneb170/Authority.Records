using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Classic B0, case 12 ("One source"): the agency a request works in has one answer (<c>ActiveAgency.Resolve</c>, put on
/// the request as <c>ActiveAgencyFeature</c>), so only the files listed here may read what it is made from or carries:
/// the <c>agency</c> claim (the home agency since B0), the feature, the <c>X-Active-Agency</c> header (an assertion,
/// never a choice) and the session row's <c>ActiveAgencyId</c>. A new reader is either a second source of the agency, which
/// B0 removed, or it belongs on this list with why. Code only: comments and documentation may name them freely.
/// </summary>
public sealed partial class ActiveAgencySourceTests
{
    private static readonly string[] Products =
        ["Modules.Records.UI", "Modules.Records.Application", "Modules.Records.Domain", "Shared.Infrastructure", "Api"];

    /// <summary>Who may read or write the <c>agency</c> claim, itself or by <c>ActiveAgencyPermissions.HomeAgencyOf</c>, and why.</summary>
    private static readonly Dictionary<string, string> AgencyClaim = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/RecordsUserClaimsPrincipalFactory.cs"] = "Writes it: the account's own (home) agency; none for Super.",
        ["Shared.Infrastructure/Identity/ActiveAgency.cs"] = "The home agency, for the one permission check of the API and the pages: a jurisdiction-level permission, and whether a session in no agency holds an agency-level one (D10).",
        ["Shared.Infrastructure/Identity/SignInAuditRecorder.cs"] = "A sign-out row's attribution: the home agency (1.4 D19, B0 D9).",
        ["Shared.Infrastructure/Identity/ActiveAgencySwitcher.cs"] = "Whether the principal works in an agency at all (Super has no claim); a row's fallback attribution.",
        ["Modules.Records.UI/Api/AuthApiEndpoints.cs"] = "/auth/me's homeAgencyId and its jurisdiction-level permissions (D11).",
        ["Modules.Records.UI/Shared/MainLayout.razor"] = "Whether a session in no agency has a home agency, so its banner stands in place of a page (D10).",
        ["Modules.Records.UI/Services/BlazorTenantProvider.cs"] = "Only work the host runs as a user with no session (the demo seeder): its account's own agency (D19).",
    };

    /// <summary>Who may read or set <c>ActiveAgencyFeature</c>, and why.</summary>
    private static readonly Dictionary<string, string> Feature = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/ActiveAgency.cs"] = "Declares it.",
        ["Modules.Records.UI/Middleware/SessionStateMiddleware.cs"] = "Sets it, once the session is found open (D4).",
        ["Shared.Infrastructure/Identity/ActiveAgencySwitcher.cs"] = "Answers it (D4, D5) and takes it as the agency a switch leaves (D8).",
        ["Shared.Infrastructure/Identity/HttpTenantProvider.cs"] = "The request's agency for every handler, filter and audit row.",
        ["Shared.Infrastructure/Identity/HttpCurrentUserContext.cs"] = "The agency whose roles decide a permission (D10).",
        ["Modules.Records.UI/Api/ApiActiveAgencyFilter.cs"] = "Compares the page's stated agency with it (D12).",
        ["Modules.Records.UI/Api/AuthApiEndpoints.cs"] = "Describes it in /auth/me and hands it to the switch (D6, D11).",
        ["Modules.Records.UI/Services/ActiveAgencyContext.cs"] = "The classic header's agency: a request's answer, or the switcher's for a circuit (D19).",
        ["Modules.Records.UI/Services/BlazorTenantProvider.cs"] = "A page request's agency before the classic header's context loads (D19).",
    };

    /// <summary>Who may read the <c>X-Active-Agency</c> header, and why.</summary>
    private static readonly Dictionary<string, string> Header = new(StringComparer.Ordinal)
    {
        ["Modules.Records.UI/Api/ApiActiveAgencyFilter.cs"] = "The one check of the page's assertion (D12): it can only refuse.",
    };

    /// <summary>Who may read or write the session row's <c>ActiveAgencyId</c>, and why.</summary>
    private static readonly Dictionary<string, string> StoredChoice = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/UserSession.cs"] = "Declares it (D1).",
        ["Shared.Infrastructure/Identity/SessionStore.cs"] = "Reads it into the session's state; the conditional updates (D5, D6).",
        ["Shared.Infrastructure/Identity/ActiveAgency.cs"] = "The resolver (D4).",
        ["Shared.Infrastructure/Identity/ActiveAgencySwitcher.cs"] = "Resets a stale one (D5).",
    };

    [GeneratedRegex(@"(?:FindFirst(?:Value)?|GuidClaim|GetRequiredGuidClaim|GetOptionalGuidClaim|HasClaim)\([^;]*""agency""|Type\s*==\s*""agency""|Claim\(\s*""agency""|\bHomeAgencyOf\(")]
    private static partial Regex AgencyClaimUse();

    [GeneratedRegex(@"\bActiveAgencyFeature\b")]
    private static partial Regex FeatureUse();

    [GeneratedRegex(@"""X-Active-Agency""|ApiActiveAgencyFilter\.HeaderName|\bHeaderName\s*=\s*""X-Active-Agency""")]
    private static partial Regex HeaderUse();

    [GeneratedRegex(@"\bActiveAgencyId\b")]
    private static partial Regex StoredChoiceUse();

    [Fact]
    public void Only_the_listed_files_read_the_agency_claim()
    {
        AssertExactly(AgencyClaim, FilesMatching(AgencyClaimUse()), "read or write the agency claim");
    }

    [Fact]
    public void Only_the_listed_files_read_the_requests_resolved_agency()
    {
        AssertExactly(Feature, FilesMatching(FeatureUse()), "read or set ActiveAgencyFeature");
    }

    [Fact]
    public void Only_the_listed_files_read_the_pages_stated_agency()
    {
        AssertExactly(Header, FilesMatching(HeaderUse()), "read the X-Active-Agency header");
    }

    [Fact]
    public void Only_the_listed_files_read_the_sessions_stored_agency()
    {
        // In the accounts' code: the classic header's own ActiveAgencyId (Modules.Records.UI) is what it shows, another thing.
        var found = FilesMatching(StoredChoiceUse())
            .Where(path => path.StartsWith("Shared.Infrastructure/", StringComparison.Ordinal))
            .Where(path => !path.StartsWith("Shared.Infrastructure/Persistence/Migrations/", StringComparison.Ordinal))
            .ToList();
        AssertExactly(StoredChoice, found, "read or write the session's stored ActiveAgencyId");

        // And nothing outside them names the session's row or state together with it.
        var elsewhere = FilesMatching(StoredChoiceUse())
            .Where(path => !path.StartsWith("Shared.Infrastructure/", StringComparison.Ordinal))
            .Where(path => SessionTypes().IsMatch(CodeOf(path)))
            .ToList();
        Assert.True(elsewhere.Count == 0, "These files read a session's stored agency outside the identity code: " + string.Join(", ", elsewhere));
    }

    [GeneratedRegex(@"\b(?:UserSession|UserSessions|SessionState)\b")]
    private static partial Regex SessionTypes();

    /// <summary>Who may move or reset a session's stored agency through the store, and why.</summary>
    private static readonly Dictionary<string, string> StoredChoiceWriters = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/SessionStore.cs"] = "Declares and implements the two conditional updates.",
        ["Shared.Infrastructure/Identity/ActiveAgencySwitcher.cs"] = "The one way to move a session (D6 to D8: membership checked, rows in both agencies first) or reset it (D5).",
    };

    // The store's calls take the session, the user and an agency; the classic header's own SetActiveAgencyAsync(agencyId)
    // takes one argument and is another thing (it calls the switcher, D19).
    [GeneratedRegex(@"\bClearActiveAgencyAsync\s*\(|\bSetActiveAgencyAsync\s*\(\s*(?:string\s+)?[\w.!]+\s*,\s*(?:string\s+)?[\w.!]+\s*,")]
    private static partial Regex StoredChoiceWrite();

    [Fact]
    public void Only_the_switcher_moves_or_resets_a_sessions_stored_agency()
    {
        // A caller of the store's updates outside the switcher would move a session with no membership check and no rows.
        AssertExactly(StoredChoiceWriters, FilesMatching(StoredChoiceWrite()), "move or reset a session's stored agency through the store");
    }

    private static void AssertExactly(Dictionary<string, string> allowed, IReadOnlyCollection<string> found, string what)
    {
        var unexpected = found.Where(path => !allowed.ContainsKey(path)).ToList();
        Assert.True(unexpected.Count == 0, $"These files {what} but are not listed with why: {string.Join(", ", unexpected)}");
        // A stale entry would let a new file of the same name through unnoticed.
        var stale = allowed.Keys.Where(path => !found.Contains(path)).ToList();
        Assert.True(stale.Count == 0, $"These files are listed as places that {what}, but no longer do: {string.Join(", ", stale)}");
    }

    private static List<string> FilesMatching(Regex pattern) =>
        Products
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(Root, project), "*.*", SearchOption.AllDirectories))
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/')[..^1].Any(folder => folder is "bin" or "obj"))
            .Where(path => pattern.IsMatch(CodeOf(path)))
            .ToList();

    /// <summary>The file without its comment lines, so documentation that names a source is not a reader of it.</summary>
    private static string CodeOf(string relative) =>
        string.Join('\n', File.ReadLines(Path.Combine(Root, relative))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && !line.TrimStart().StartsWith("@*", StringComparison.Ordinal)));

    private static readonly string Root = FindSolutionRoot();

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }
}
