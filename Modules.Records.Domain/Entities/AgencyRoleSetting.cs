using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An agency's value of an experience setting for the people of one of its roles (roadmap 3.11, D22): over the agency's own
/// value and under the person's. One row an agency, role and key; a value taken away soft-deletes it, as a reset does an
/// agency's. The rows of a retired role are kept and not used.
/// <para>
/// It says how the product starts for those people and nothing about what they may do: no row gives or takes a permission
/// (D24).
/// </para>
/// </summary>
public sealed class AgencyRoleSetting : AggregateRoot, IMultiTenant, IAgencyAudited
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The role's key (<see cref="AgencyRole.RoleName"/>), which never changes.</summary>
    public string RoleName { get; private set; } = string.Empty;

    /// <summary>The setting's key, as the settings catalog declares it.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    /// <summary>Whether the role's value stops a person's own, for the people whose highest-ranked role this is (D20).</summary>
    public bool Locked { get; private set; }

    private AgencyRoleSetting() { } // EF

    /// <param name="roleDisplayName">The name the agency gave the role, which its audit row shows; null where it gave none.</param>
    public AgencyRoleSetting(
        Guid jurisdictionId, Guid agencyId, string roleName, string key, string value, bool locked, string? roleDisplayName = null)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        RoleName = roleName;
        Key = key;
        Value = value;
        Locked = locked;
        Changed(null, wasLocked: false, roleDisplayName);
    }

    /// <summary>
    /// Sets the role's value and whether it is locked; saving what is there already changes nothing. After a reset the unique
    /// index still holds the deleted row, so the row is restored rather than a second one added.
    /// </summary>
    public void SetValue(string value, bool locked, Guid userId, string? roleDisplayName = null)
    {
        if (!IsDeleted && Value == value && Locked == locked)
            return;

        var (previous, wasLocked) = IsDeleted ? (null, false) : (Value, Locked);
        if (IsDeleted)
            Restore(userId);
        Value = value;
        Locked = locked;
        Changed(previous, wasLocked, roleDisplayName);
    }

    /// <summary>Takes the role's value away, and its lock with it: its people have the agency's again.</summary>
    public void Reset(Guid userId, string? roleDisplayName = null)
    {
        if (IsDeleted)
            return;

        var (previous, wasLocked) = (Value, Locked);
        base.SoftDelete(userId);
        Locked = false;
        AddDomainEvent(new AgencyRoleSettingChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, roleDisplayName, Key, Value: null, previous, Locked: false, wasLocked));
    }

    public override void SoftDelete(Guid userId) => Reset(userId);

    private void Changed(string? previous, bool wasLocked, string? roleDisplayName) =>
        AddDomainEvent(new AgencyRoleSettingChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, roleDisplayName, Key, Value, previous, Locked, wasLocked));
}
