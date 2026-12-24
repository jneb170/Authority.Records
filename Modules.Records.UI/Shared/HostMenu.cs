using System.Text.Json;

namespace Modules.Records.UI.Shared;

/// <summary>
/// The menu the pages the host still serves show: the React app's own, from <c>Shared/menu.json</c>, which
/// <c>web/src/layout/hostFrame.test.tsx</c> writes from <c>web/src/layout/navigation.tsx</c> (<c>npm run menu</c> in <c>web/</c>)
/// and fails on when the two differ. So moving between a React screen and one of these pages changes the page, not the menu.
/// </summary>
public static class HostMenu
{
    public static IReadOnlyList<HostMenuSection> Sections { get; } = Read();

    private static IReadOnlyList<HostMenuSection> Read()
    {
        using var stream = typeof(HostMenu).Assembly.GetManifestResourceStream("Modules.Records.UI.Shared.menu.json")
            ?? throw new InvalidOperationException("Shared/menu.json is not embedded.");
        return JsonSerializer.Deserialize<IReadOnlyList<HostMenuSection>>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Shared/menu.json is empty.");
    }
}

public sealed record HostMenuSection(string Title, IReadOnlyList<HostMenuEntry> Entries);

/// <param name="AnyOf">Shown to a holder of any of these permissions.</param>
/// <param name="AndAnyOf">When given, any one of these must be held too.</param>
/// <param name="Everyone">Shown to anybody signed in, whatever they hold.</param>
/// <param name="DemoOnly">Shown only where the public demo is offered.</param>
/// <param name="Count">Which count stands beside the label: <c>incoming</c> or <c>interfaces</c>.</param>
/// <param name="Icon">The icon's SVG, as the React app draws it. Written at build time, never from anyone's input.</param>
public sealed record HostMenuEntry(
    string Label, string Address, IReadOnlyList<string> AnyOf, string Icon,
    IReadOnlyList<string>? AndAnyOf = null, bool Everyone = false, bool DemoOnly = false, string? Count = null)
{
    /// <summary>A screen of the React app: a full page load from here. Any other address is a page of this host.</summary>
    public bool IsAppScreen => Address.StartsWith("/app/", StringComparison.Ordinal);
}
