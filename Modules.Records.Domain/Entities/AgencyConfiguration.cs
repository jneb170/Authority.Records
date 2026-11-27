using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public sealed class AgencyConfiguration : AggregateRoot, IMultiTenant, IAgencyAudited
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string Value { get; private set; } = string.Empty;

    private AgencyConfiguration() { } // EF

    public AgencyConfiguration(Guid jurisdictionId, Guid agencyId, string key, string value)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        Key = key;
        Value = value;

        AddDomainEvent(new AgencyConfigurationSetDomainEvent(Id, JurisdictionId, AgencyId, Key, Value));
    }

    public void Update(string newValue)
    {
        var previous = Value;
        Value = newValue;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, previous));
    }

    /// <summary>
    /// Sets a setting again after it was reset to its default (soft deleted). The unique index on
    /// (JurisdictionId, AgencyId, Key) still holds the deleted row, so the row is restored rather than
    /// a second one added (roadmap 1.26).
    /// </summary>
    public void RestoreWith(string newValue, Guid userId)
    {
        if (!IsDeleted)
        {
            Update(newValue);
            return;
        }

        Restore(userId);
        Value = newValue;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, Restored: true));
    }

    public override void SoftDelete(Guid userId) => Reset(userId, imported: false);

    /// <summary>
    /// Records on this setting, the agency's state, that setup applied the agency's defaults (roadmap 1.26):
    /// <see cref="AgencySetUpDomainEvent"/>, listing what was written.
    /// </summary>
    public void RecordSetUp(
        string timeZoneId, IReadOnlyList<string> settingsWritten, IReadOnlyList<string> picklistsSeeded, bool newAgency,
        string? agencyName = null, string? agencyCode = null)
        => AddDomainEvent(new AgencySetUpDomainEvent(
            Id, JurisdictionId, AgencyId, Value, timeZoneId, settingsWritten, picklistsSeeded, newAgency, agencyName, agencyCode));

    /// <summary>
    /// Applies a value from an imported configuration file (roadmap 1.26): set, restored after a reset, or reset to the
    /// default when <paramref name="value"/> is null. Audited as an import.
    /// </summary>
    public void ApplyImported(string? value, Guid userId)
    {
        if (value is null)
        {
            Reset(userId, imported: true);
            return;
        }

        var previous = Value;
        var restored = IsDeleted;
        if (restored)
            Restore(userId);
        Value = value;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(
            Id, JurisdictionId, AgencyId, Key, Value, restored ? null : previous, Restored: restored, Imported: true));
    }

    /// <summary>A new setting from an imported configuration file (roadmap 1.26). Audited as an import.</summary>
    public static AgencyConfiguration Imported(Guid jurisdictionId, Guid agencyId, string key, string value)
    {
        var config = new AgencyConfiguration
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Key = key,
            Value = value,
        };
        config.AddDomainEvent(new AgencyConfigurationSetDomainEvent(config.Id, jurisdictionId, agencyId, key, value, Imported: true));
        return config;
    }

    private void Reset(Guid userId, bool imported)
    {
        if (IsDeleted)
            return;

        base.SoftDelete(userId);
        AddDomainEvent(new AgencyConfigurationDeletedDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, userId, imported));
    }
}
