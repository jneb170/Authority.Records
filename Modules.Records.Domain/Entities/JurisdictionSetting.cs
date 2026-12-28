using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A region's value of a setting (roadmap 3.11, D11): the jurisdiction's default for every agency of it, over the state's
/// and the product's and under the agency's own row (<see cref="AgencyConfiguration"/>). One row a jurisdiction and key; a
/// value taken away soft-deletes it, as a reset does an agency's.
/// <para>
/// It raises no event: a region's change is recorded by the command that makes it, in a change row with no agency, so that
/// every agency of the region sees it (D16).
/// </para>
/// </summary>
public sealed class JurisdictionSetting : AggregateRoot, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }

    /// <summary>The setting's key, as the settings catalog declares it.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    /// <summary>
    /// Whether the region's value stops an agency's own from being used (D7), or, on a bounded setting, a looser one (D8).
    /// </summary>
    public bool Locked { get; private set; }

    private JurisdictionSetting() { } // EF

    public JurisdictionSetting(Guid jurisdictionId, string key, string value, bool locked = false)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        Key = key;
        Value = value;
        Locked = locked;
    }

    /// <summary>
    /// Sets the region's value and whether it is locked. After a reset the unique index still holds the deleted row, so the
    /// row is restored rather than a second one added.
    /// </summary>
    public void SetValue(string value, bool locked, Guid userId)
    {
        if (IsDeleted)
            Restore(userId);
        Value = value;
        Locked = locked;
    }

    /// <summary>Takes the region's value away, and its lock with it.</summary>
    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        Locked = false;
    }
}
