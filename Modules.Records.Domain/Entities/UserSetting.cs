using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One value a person chose for themselves (roadmap 3.11, D25): how the product looks and starts for them, never a rule. One
/// row a person and setting, the same in every agency they work in; no row means what the layers above give applies, so
/// going back to it deletes the row. The values come from closed sets (D18), so a row holds nothing about anybody else.
/// </summary>
public sealed class UserSetting : IMultiTenant
{
    public Guid Id { get; private set; }

    /// <summary>The person's jurisdiction; <see cref="Guid.Empty"/> for a Super user, who has none.</summary>
    public Guid JurisdictionId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>The setting's key, as the settings catalog declares it.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; private set; }

    private UserSetting() { } // EF

    public UserSetting(Guid jurisdictionId, Guid userId, string key, string value, DateTime nowUtc)
    {
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        UserId         = userId;
        Key            = key;
        Value          = value;
        UpdatedAtUtc   = nowUtc;
    }

    public void Change(string value, DateTime nowUtc)
    {
        Value = value;
        UpdatedAtUtc = nowUtc;
    }
}
