namespace Modules.Records.Domain.Common;

public sealed class JurisdictionConfiguration
{
    public Guid Id { get; private set; }

    public Guid JurisdictionId { get; private set; }

    public bool MustCloseAllArrests { get; private set; }

    public bool MustCloseAllCitations { get; private set; }

    public bool MustCloseArrestsBeforeIncidentClose { get; private set; }

    // Keyboard shortcut overrides — null means "use the application default"
    public string? HotkeyNew { get; private set; }
    public string? HotkeyModify { get; private set; }
    public string? HotkeySave { get; private set; }
    public string? HotkeyRelease { get; private set; }

    // Google Maps integration — null means not configured
    public string? GoogleMapsApiKey { get; private set; }

    /// <summary>
    /// Whether a new name whose FBI number exactly matches one existing person is linked to that
    /// person instead of being created as a duplicate. Off by default: a person decides every
    /// link (master indices specification, section 11).
    /// </summary>
    public bool AutoLinkNamesOnDefinitiveIdentifier { get; private set; }

    private JurisdictionConfiguration() { }

    public JurisdictionConfiguration(Guid jurisdictionId, bool mustCloseAllArrests, bool mustCloseAllCitations)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        MustCloseAllArrests = mustCloseAllArrests;
        MustCloseAllCitations = mustCloseAllCitations;
    }

    public void UpdateHotkeys(string? hotkeyNew, string? hotkeyModify, string? hotkeySave, string? hotkeyRelease)
    {
        HotkeyNew     = string.IsNullOrWhiteSpace(hotkeyNew)     ? null : hotkeyNew.Trim();
        HotkeyModify  = string.IsNullOrWhiteSpace(hotkeyModify)  ? null : hotkeyModify.Trim();
        HotkeySave    = string.IsNullOrWhiteSpace(hotkeySave)    ? null : hotkeySave.Trim();
        HotkeyRelease = string.IsNullOrWhiteSpace(hotkeyRelease) ? null : hotkeyRelease.Trim();
    }

    public void SetMustCloseAllArrests(bool enabled)
    {
        MustCloseAllArrests = enabled;
    }

    public void SetNameAutoLinking(bool enabled)
    {
        AutoLinkNamesOnDefinitiveIdentifier = enabled;
    }

    public void UpdateGoogleMapsApiKey(string? apiKey)
    {
        GoogleMapsApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
    }
}