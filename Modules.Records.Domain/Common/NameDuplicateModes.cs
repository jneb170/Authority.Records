namespace Modules.Records.Domain.Common;

/// <summary>Values for <see cref="ConfigurationKeys.NameDuplicateIdentifierMatch"/>.</summary>
public static class NameDuplicateIdentifierModes
{
    /// <summary>The create is refused and the existing record offered instead. The default.</summary>
    public const string Block = "Block";

    /// <summary>The user may create anyway after giving a reason, which is audited.</summary>
    public const string RequireReason = "RequireReason";

    public const string Default = Block;

    public static readonly IReadOnlyList<string> All = [Block, RequireReason];

    /// <summary>True unless the setting says RequireReason: unset or unknown blocks.</summary>
    public static bool Blocks(string? value) =>
        !string.Equals(value?.Trim(), RequireReason, StringComparison.Ordinal);
}

/// <summary>Values for <see cref="ConfigurationKeys.NameDuplicateStrongMatch"/>.</summary>
public static class NameDuplicateStrongMatchModes
{
    /// <summary>The user confirms the entry is a different person; a reason is optional. The default.</summary>
    public const string Confirm = "Confirm";

    /// <summary>The user confirms and has to give a reason.</summary>
    public const string RequireReason = "RequireReason";

    public const string Default = Confirm;

    public static readonly IReadOnlyList<string> All = [Confirm, RequireReason];

    public static bool RequiresReason(string? value) =>
        string.Equals(value?.Trim(), RequireReason, StringComparison.Ordinal);
}
