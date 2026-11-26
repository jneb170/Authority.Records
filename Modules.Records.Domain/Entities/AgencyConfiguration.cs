using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public sealed class AgencyConfiguration : AggregateRoot, IMultiTenant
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

    public override void SoftDelete(Guid userId)
    {
        if (IsDeleted)
            return;

        base.SoftDelete(userId);
        AddDomainEvent(new AgencyConfigurationDeletedDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, userId));
    }
}
