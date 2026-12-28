namespace Modules.Records.Domain.Common;

/// <summary>
/// Which of the agency's arrest types are made on a warrant (setting <see cref="ConfigurationKeys.ArrestWarrantTypes"/>, post-MVP item
/// 5, D14), by their picklist values: a magistrate gave the warrant, so the release limits of an arrest without one do not run.
/// </summary>
public static class ArrestWarrantTypes
{
    /// <summary>
    /// The two system types made on a warrant. "Turned self in" is not among them: most who do are wanted on a warrant, but not all, and
    /// a clock shown for nothing is seen while one that is missing is not.
    /// </summary>
    public const string Default = "Warrant; WarrantOtherAgency";

    /// <summary>The system type of an arrest on view, which is one without a warrant: naming it would switch off the limits the law sets for it.</summary>
    private const string OnView = "OnView";

    public const int MaxTypes = 50;

    /// <summary>The width of <c>PicklistItems.Value</c>.</summary>
    public const int MaxValueLength = 100;

    public static readonly IReadOnlyList<string> DefaultTypes = Parse(Default);

    /// <summary>The types named, in order and once each; empty for a blank value, which says that none is made on a warrant.</summary>
    public static IReadOnlyList<string> Parse(string? value) =>
        (value ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>What is wrong with the value, or null.</summary>
    public static string? Problem(string? value)
    {
        var types = Parse(value);
        return types.Count > MaxTypes ? $"at most {MaxTypes} arrest types."
            : types.FirstOrDefault(t => t.Length > MaxValueLength) is { } tooLong ? $"\"{tooLong[..20]}...\" is longer than an arrest type's value can be."
            : types.Contains(OnView, StringComparer.OrdinalIgnoreCase) ? $"an arrest on view ({OnView}) is made without a warrant."
            : null;
    }

    /// <summary>The stored form, "Warrant; WarrantOtherAgency".</summary>
    public static string Canonical(string? value) => string.Join("; ", Parse(value));

    /// <summary>The setting's types, or the default when it is unset or invalid.</summary>
    public static IReadOnlyList<string> FromSetting(string? value) =>
        value is null || Problem(value) is not null ? DefaultTypes : Parse(value);
}
