namespace Modules.Records.UI.Services;

public interface IHotkeyConfigService
{
    /// <summary>Returns the bindings that apply to the signed-in user: the agency's, its region's or the product's, with their own in place of any they set (roadmap 5.3).</summary>
    Task<HotkeyBindings> GetBindingsAsync();

    /// <summary>Clears the cached bindings so the next call re-reads from the database.</summary>
    void InvalidateCache();
}
