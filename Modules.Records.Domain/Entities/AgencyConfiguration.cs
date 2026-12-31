using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public sealed partial class AgencyConfiguration : AggregateRoot, IMultiTenant, IAgencyAudited
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string Value { get; private set; } = string.Empty;

    /// <summary>
    /// Whether the agency's value stops the layers below it, a role's and a person's own (roadmap 3.11, D11 and D20): only an
    /// experience setting has them. A reset takes the lock away with the value.
    /// </summary>
    public bool Locked { get; private set; }

    private AgencyConfiguration() { } // EF

    public AgencyConfiguration(Guid jurisdictionId, Guid agencyId, string key, string value, bool locked = false)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        Key = key;
        Value = value;
        Locked = locked;

        AddDomainEvent(new AgencyConfigurationSetDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, LockChangedTo: LockChange(false)));
    }

    /// <summary>Changes the value and, where <paramref name="locked"/> says so, the lock; null leaves the lock as it is.</summary>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public void Update(string newValue, bool? locked = null, IReadOnlyCollection<string>? confirmed = null)
    {
        EnsureOnePersonMayChangeTo(newValue);
        var (previous, wasLocked) = (Value, Locked);
        Value = newValue;
        ClearEndProposal();
        Locked = locked ?? Locked;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(
            Id, JurisdictionId, AgencyId, Key, Value, previous, LockChangedTo: LockChange(wasLocked), Confirmed: Named(confirmed)));
    }

    /// <summary>The lock as it is now where a change moved it, for the change's audit row; null where it did not.</summary>
    private bool? LockChange(bool wasLocked) => Locked == wasLocked ? null : Locked;

    /// <summary>
    /// Sets a setting again after it was reset to its default (soft deleted). The unique index on
    /// (JurisdictionId, AgencyId, Key) still holds the deleted row, so the row is restored rather than
    /// a second one added (roadmap 1.26).
    /// </summary>
    public void RestoreWith(string newValue, Guid userId, bool? locked = null)
    {
        if (!IsDeleted)
        {
            Update(newValue, locked);
            return;
        }

        Restore(userId);
        Value = newValue;
        Locked = locked ?? false;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(
            Id, JurisdictionId, AgencyId, Key, Value, Restored: true, LockChangedTo: LockChange(false)));
    }

    public override void SoftDelete(Guid userId) => Reset(userId, imported: false);

    /// <summary>Resets the setting to its default, as <see cref="SoftDelete"/> does, naming the access the request confirmed (roadmap 1.3R, R10).</summary>
    public void Reset(Guid userId, IReadOnlyCollection<string>? confirmed) => Reset(userId, imported: false, confirmed);

    private static string[]? Named(IReadOnlyCollection<string>? confirmed) => confirmed is { Count: > 0 } ? [.. confirmed] : null;

    /// <summary>
    /// Records on this setting, the agency's state, that setup applied the agency's defaults (roadmap 1.26):
    /// <see cref="AgencySetUpDomainEvent"/>, listing what was written.
    /// </summary>
    public void RecordSetUp(
        string timeZoneId, IReadOnlyList<string> settingsWritten, IReadOnlyList<string> picklistsSeeded, bool newAgency,
        string? agencyName = null, string? agencyCode = null,
        IReadOnlyList<string>? rolesRenamed = null, IReadOnlyList<string>? rolesRetired = null, int unitsCreated = 0)
        => AddDomainEvent(new AgencySetUpDomainEvent(
            Id, JurisdictionId, AgencyId, Value, timeZoneId, settingsWritten, picklistsSeeded, newAgency, agencyName, agencyCode,
            rolesRenamed is { Count: > 0 } ? rolesRenamed : null, rolesRetired is { Count: > 0 } ? rolesRetired : null, unitsCreated));

    /// <summary>
    /// Applies a value from an imported configuration file (roadmap 1.26): set, restored after a reset, or reset to the
    /// default when <paramref name="value"/> is null. <paramref name="locked"/> null leaves the lock as it is: a file made
    /// before settings had one says nothing of it. Audited as an import.
    /// </summary>
    public void ApplyImported(string? value, Guid userId, bool? locked = null, IReadOnlyCollection<string>? confirmed = null)
    {
        if (value is null)
        {
            Reset(userId, imported: true, confirmed);
            return;
        }

        EnsureOnePersonMayChangeTo(value);
        var (previous, restored) = (Value, IsDeleted);
        var wasLocked = Locked && !restored;
        if (restored)
            Restore(userId);
        Value = value;
        Locked = locked ?? wasLocked;
        AddDomainEvent(new AgencyConfigurationSetDomainEvent(
            Id, JurisdictionId, AgencyId, Key, Value, restored ? null : previous, Restored: restored, Imported: true, LockChange(wasLocked), Named(confirmed)));
    }

    /// <summary>A new setting from an imported configuration file (roadmap 1.26). Audited as an import.</summary>
    public static AgencyConfiguration Imported(Guid jurisdictionId, Guid agencyId, string key, string value, bool locked = false)
    {
        var config = new AgencyConfiguration
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Key = key,
            Value = value,
            Locked = locked,
        };
        config.AddDomainEvent(new AgencyConfigurationSetDomainEvent(
            config.Id, jurisdictionId, agencyId, key, value, Imported: true, LockChangedTo: config.LockChange(false)));
        return config;
    }

    private void Reset(Guid userId, bool imported, IReadOnlyCollection<string>? confirmed = null)
    {
        if (IsDeleted)
            return;

        EnsureOnePersonMayChangeTo(null);
        ClearEndProposal();
        var wasLocked = Locked;
        base.SoftDelete(userId);
        Locked = false;
        AddDomainEvent(new AgencyConfigurationDeletedDomainEvent(Id, JurisdictionId, AgencyId, Key, Value, userId, imported, wasLocked, Named(confirmed)));
    }
}
