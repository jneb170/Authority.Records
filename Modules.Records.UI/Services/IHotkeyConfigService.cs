namespace Modules.Records.UI.Services;

public interface IHotkeyConfigService
{
    /// <summary>Returns the bindings that apply to the signed-in user: the jurisdiction's, with their own in place of any they set (roadmap 5.3).</summary>
    Task<HotkeyBindings> GetBindingsAsync();

    /// <summary>Returns the jurisdiction's bindings alone (null DB values replaced by defaults), for the page that sets them.</summary>
    Task<HotkeyBindings> GetAgencyBindingsAsync();

    /// <summary>Clears the cached bindings so the next call re-reads from the database.</summary>
    void InvalidateCache();
}
