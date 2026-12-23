namespace Modules.Records.Domain.Common;

/// <summary>
/// What a region keeps that is not a setting: its Google Maps key, a credential (roadmap 3.11, D13). Its shortcuts, name
/// auto-linking and close rules were columns here and are rows of <c>JurisdictionSettings</c> now (D12).
/// </summary>
public sealed class JurisdictionConfiguration
{
    public Guid Id { get; private set; }

    public Guid JurisdictionId { get; private set; }

    // Google Maps integration — null means not configured
    public string? GoogleMapsApiKey { get; private set; }

    private JurisdictionConfiguration() { }

    public JurisdictionConfiguration(Guid jurisdictionId)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
    }

    public void UpdateGoogleMapsApiKey(string? apiKey)
    {
        GoogleMapsApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
    }
}
