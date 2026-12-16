namespace Modules.Records.Application.Search;

/// <summary>The values of the search's choice setting (<c>SearchSoundsLike</c>, roadmap 1.14, D5 and D19).</summary>
public static class SearchSettings
{
    public const string On = "On";
    public const string Off = "Off";

    /// <summary>The value in its stored form, any case; null when it is neither.</summary>
    public static string? Parse(string? value) => value?.Trim() switch
    {
        { } v when v.Equals(On, StringComparison.OrdinalIgnoreCase) => On,
        { } v when v.Equals(Off, StringComparison.OrdinalIgnoreCase) => Off,
        _ => null,
    };
}
