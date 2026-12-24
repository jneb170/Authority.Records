using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The OpenAPI document matches the committed <c>web/openapi/v1.json</c>, from which the React front end generates
/// its TypeScript types (Documents/specs/frontend-shell.md). A changed contract therefore fails here first; once the
/// snapshot is regenerated, it fails the front end's typecheck wherever a screen relied on the old shape.
/// </summary>
/// <remarks>
/// To update the snapshot after changing the API, run this test with <c>UPDATE_OPENAPI_SNAPSHOT=1</c>:
/// <c>UPDATE_OPENAPI_SNAPSHOT=1 dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --filter "FullyQualifiedName~OpenApiSnapshotTests"</c>.
/// Never hand-merge the file: after merging master, regenerate it. It is written normalised (keys sorted, two-space
/// indent, LF line endings) so a diff shows only what changed.
/// </remarks>
public sealed class OpenApiSnapshotTests : IClassFixture<OpenApiSnapshotTests.Host>
{
    public const string UpdateVariable = "UPDATE_OPENAPI_SNAPSHOT";

    /// <summary>The test host with the document readable anonymously, as in local development.</summary>
    public sealed class Host : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Api:OpenApiAnonymous", "true");
        }
    }

    private readonly Host _host;

    public OpenApiSnapshotTests(Host host) => _host = host;

    [Fact]
    public async Task TheOpenApiDocument_MatchesTheCommittedSnapshot()
    {
        using var client = _host.NewClient();
        var response = await client.GetAsync("/api/v1/openapi.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var current = Normalise(await response.Content.ReadAsStringAsync());
        var path = SnapshotPath();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(path, current);
            return;
        }

        var committed = File.Exists(path) ? (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n") : "";
        Assert.True(committed == current,
            $"The API's OpenAPI document differs from {path}. If the API change is intended, regenerate the snapshot with " +
            $"{UpdateVariable}=1 dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --filter \"FullyQualifiedName~OpenApiSnapshotTests\" " +
            "and commit web/openapi/v1.json; then run `npm run typecheck` in web/ to see which screens the change affects. Never hand-merge the file.");
    }

    /// <summary>
    /// Keys sorted at every level, two-space indent, LF line endings, a final newline. The <c>servers</c> list is
    /// dropped: it names the host the document was read from, not the contract.
    /// </summary>
    internal static string Normalise(string json)
    {
        var document = JsonNode.Parse(json)!.AsObject();
        document.Remove("servers");
        var sorted = Sort(document);
        return sorted!.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .Replace("\r\n", "\n") + "\n";
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Sort).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    internal static string SnapshotPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "web", "openapi", "v1.json");
    }
}
