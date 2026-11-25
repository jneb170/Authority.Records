namespace Modules.Records.UI.Helpers;

/// <summary>
/// Element ids for components that can appear more than once on a page, so a
/// <c>&lt;label for&gt;</c> or <c>aria-describedby</c> points at this instance's control and ids
/// stay unique (WCAG 1.3.1, 4.1.1). Create one per component instance and keep it for the
/// instance's lifetime, so the ids are stable across renders.
/// </summary>
public static class ElementIds
{
    /// <summary>Returns <paramref name="prefix"/> followed by a short random suffix, e.g. "name-search-3f9a1c2b".</summary>
    public static string New(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];
    }
}
