using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Components;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Accessibility;

/// <summary>
/// Renders the shared form components to HTML and checks the accessible names and ids they give every page that uses
/// them (issue #132). The field components went with the classic record pages (classic retirement B11b).
/// </summary>
public sealed class SharedFormComponentAccessibilityTests
{
    [Fact]
    public async Task SortableColumnHeader_NameContainsTheVisibleShortLabel()
    {
        var html = await RenderAsync<SortableColumnHeader>(new()
        {
            [nameof(SortableColumnHeader.ColumnKey)] = "num",
            [nameof(SortableColumnHeader.Label)] = "Arrest #",
            [nameof(SortableColumnHeader.MobileLabel)] = "#",
        });

        var button = Tag(html, "button");
        Assert.Null(Attr(button, "aria-label"));
        Assert.Contains(@"<span class=""sortable-column-header-full"">Arrest #</span>", html, StringComparison.Ordinal);
        Assert.Contains(@"<span class=""sortable-column-header-short"" aria-hidden=""true"">#</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ElementIds_KeepThePrefix_AndDiffer()
    {
        var a = ElementIds.New("name-search");
        var b = ElementIds.New("name-search");

        Assert.Matches("^name-search-[0-9a-f]{8}$", a);
        Assert.NotEqual(a, b);
        Assert.Throws<ArgumentException>(() => ElementIds.New(" "));
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters) where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return output.ToHtmlString();
        });
    }

    private static string Tag(string html, string name) =>
        Regex.Match(html, $@"<{name}\b[^>]*>").Value is { Length: > 0 } tag ? tag : throw new Xunit.Sdk.XunitException($"No <{name}> in: {html}");

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\s{Regex.Escape(name)}=""(?<v>[^""]*)""");
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups["v"].Value) : null;
    }
}
