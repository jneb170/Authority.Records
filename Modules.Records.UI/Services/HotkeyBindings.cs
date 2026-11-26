namespace Modules.Records.UI.Services;

/// <summary>Effective keyboard shortcut bindings for the current jurisdiction (with defaults applied).</summary>
public sealed record HotkeyBindings(
    string New,
    string Modify,
    string Save,
    string Release)
{
    // One set of defaults for the pages and the API (GET /api/v1/agency/settings).
    public static readonly HotkeyBindings Default = new(
        Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientHotkeysDto.Default.New,
        Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientHotkeysDto.Default.Modify,
        Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientHotkeysDto.Default.Save,
        Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientHotkeysDto.Default.Release);

    public string ForAction(string action) => action switch
    {
        "new"     => New,
        "modify"  => Modify,
        "save"    => Save,
        "release" => Release,
        _         => string.Empty
    };
}
