using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A pair of permissions an agency keeps apart (roadmap 1.3 PR 7c, D27's agency-added separation rules): a role or a user
/// holding both is in conflict, which the agency's <see cref="Mode"/> lists (<see cref="SeparationModes.Warn"/>) or refuses
/// (<see cref="SeparationModes.Enforce"/>), as the <c>user-admin-restricted</c> rule does. The domain stores the permission
/// names as data, in ordinal order; the application checks them against the catalogue. Removed by its command, which deletes
/// the row; the change rows keep its history.
/// </summary>
public sealed class PermissionConflict : AggregateRoot, IMultiTenant, IAgencyAudited
{
    /// <summary>The longest permission name stored.</summary>
    public const int PermissionMaxLength = 64;

    /// <summary>The longest mode stored.</summary>
    public const int ModeMaxLength = 16;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The first permission of the pair, the earlier of the two in ordinal order.</summary>
    public string First { get; private set; } = string.Empty;

    /// <summary>The second permission of the pair.</summary>
    public string Second { get; private set; } = string.Empty;

    /// <summary>One of <see cref="SeparationModes"/>.</summary>
    public string Mode { get; private set; } = SeparationModes.Default;

    private PermissionConflict() { } // EF

    private PermissionConflict(Guid jurisdictionId, Guid agencyId, string first, string second, string mode)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        First = first;
        Second = second;
        Mode = mode;
    }

    /// <summary>Adds the pair <paramref name="one"/> and <paramref name="other"/>, in either order, with <paramref name="mode"/>.</summary>
    public static PermissionConflict Create(Guid jurisdictionId, Guid agencyId, string one, string other, string mode)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("A permission conflict belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("A permission conflict belongs to an agency.", nameof(agencyId));
        var (first, second) = Ordered(one, other);
        var conflict = new PermissionConflict(jurisdictionId, agencyId, first, second, CheckedMode(mode));
        conflict.AddDomainEvent(new PermissionConflictAddedDomainEvent(
            conflict.Id, jurisdictionId, agencyId, conflict.First, conflict.Second, conflict.Mode));
        return conflict;
    }

    /// <summary>The pair's names, trimmed and in ordinal order; refused when either is empty or too long, or both are one.</summary>
    public static (string First, string Second) Ordered(string one, string other)
    {
        var a = Checked(one, nameof(one));
        var b = Checked(other, nameof(other));
        if (string.Equals(a, b, StringComparison.Ordinal))
            throw new ArgumentException("A permission does not conflict with itself.", nameof(other));
        return string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
    }

    /// <summary>Changes the mode. A choice that changes nothing records nothing.</summary>
    public void SetMode(string mode)
    {
        var checkedMode = CheckedMode(mode);
        if (checkedMode == Mode)
            return;
        var previous = Mode;
        Mode = checkedMode;
        AddDomainEvent(new PermissionConflictModeChangedDomainEvent(Id, JurisdictionId, AgencyId, First, Second, previous, Mode));
    }

    /// <summary>Records the pair's removal; the caller then deletes the row.</summary>
    public void MarkRemoved() =>
        AddDomainEvent(new PermissionConflictRemovedDomainEvent(Id, JurisdictionId, AgencyId, First, Second, Mode));

    private static string Checked(string permission, string parameter)
    {
        var trimmed = permission?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > PermissionMaxLength)
            throw new ArgumentException("A permission conflict names two permissions.", parameter);
        return trimmed;
    }

    private static string CheckedMode(string mode)
    {
        var trimmed = mode?.Trim();
        if (trimmed is null || !SeparationModes.All.Contains(trimmed))
            throw new ArgumentException($"A permission conflict's mode is one of {string.Join(", ", SeparationModes.All)}.", nameof(mode));
        return trimmed;
    }
}
