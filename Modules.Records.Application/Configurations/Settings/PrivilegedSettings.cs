namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// Which settings ask for the password again before a value is set, reset or deleted (roadmap 1.5 PR 7b, D19;
/// <see cref="SettingDefinition.IsPrivileged"/>), for the commands that take any setting's key. A key the command refuses in any case
/// (no setting, the application's own, the audit trail's, which has a command of its own) is not one: it needs no password to be refused.
/// </summary>
public static class PrivilegedSettings
{
    public static bool IsForAgency(string? key) =>
        SettingsCatalog.Find(key) is { Scope: SettingScope.Agency } definition && SettingLayerRules.HeldByAgency(definition) && definition.IsPrivileged;

    public static bool IsForRegion(string? key) =>
        SettingsCatalog.Find(key) is { Scope: SettingScope.Agency } definition && SettingLayerRules.HeldByRegion(definition) && definition.IsPrivileged;
}
