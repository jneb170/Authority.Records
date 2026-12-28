namespace Modules.Records.Domain.Entities;

/// <summary>The four actions that have a shortcut, as the pages and the React app name them.</summary>
public static class HotkeyActions
{
    public const string New = "new";
    public const string Modify = "modify";
    public const string Save = "save";
    public const string Release = "release";

    public static readonly IReadOnlyList<string> All = [New, Modify, Save, Release];
}
