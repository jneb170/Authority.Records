using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A region's value of a setting (roadmap 3.11, D11): the jurisdiction's default for every agency of it, over the state's
/// and the product's and under the agency's own row (<see cref="AgencyConfiguration"/>). One row a jurisdiction and key; a
/// value taken away soft-deletes it, as a reset does an agency's.
/// <para>
/// It raises no event: a region's change is recorded by the command that makes it. The keyboard shortcuts' change row has no
/// agency, so every agency of the region sees it (D16); name auto-linking's is filed under the agency of the person who
/// made the change, as before, until PR 5.
/// </para>
/// </summary>
public sealed class JurisdictionSetting : AggregateRoot, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }

    /// <summary>The setting's key, as the settings catalog declares it.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    /// <summary>
    /// Whether the region's value stops an agency's own from being used (D7). Nothing places a lock before the region's
    /// commands (PR 5).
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
    /// Sets the region's value. After a reset the unique index still holds the deleted row, so the row is restored rather
    /// than a second one added; a lock it had does not come back with it.
    /// </summary>
    public void SetValue(string value, Guid userId)
    {
        if (IsDeleted)
        {
            Restore(userId);
            Locked = false;
        }
        Value = value;
    }
}
