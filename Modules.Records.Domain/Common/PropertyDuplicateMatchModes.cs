namespace Modules.Records.Domain.Common;

/// <summary>Values for <see cref="ConfigurationKeys.PropertyDuplicateMatch"/> (roadmap 1.10, D9).</summary>
public static class PropertyDuplicateMatchModes
{
    /// <summary>Create the item and return the candidates.</summary>
    public const string Advise = "Advise";

    /// <summary>Create only once the user has reviewed the candidates shown. The default.</summary>
    public const string Confirm = "Confirm";

    /// <summary>As <see cref="Confirm"/>, and the user has to give a reason.</summary>
    public const string RequireReason = "RequireReason";

    public const string Default = Confirm;

    public static readonly IReadOnlyList<string> All = [Advise, Confirm, RequireReason];

    /// <summary>The mode an agency's stored value means; unset or unknown is the default.</summary>
    public static string Resolve(string? value) =>
        All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}
