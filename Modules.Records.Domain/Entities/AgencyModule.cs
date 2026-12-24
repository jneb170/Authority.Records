using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One agency's choice for one module (roadmap 1.3, "Modules switched off"). A module the agency never changed has
/// no row and is on. The domain stores the module key as data; the application layer checks it against the catalogue
/// and refuses to switch off a core module.
/// </summary>
public sealed class AgencyModule : AggregateRoot, IMultiTenant
{
    /// <summary>The longest module key.</summary>
    public const int ModuleKeyMaxLength = 64;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The module's key in the catalogue (<c>arrests</c>).</summary>
    public string ModuleKey { get; private set; } = string.Empty;

    /// <summary>False when the agency switched the module off.</summary>
    public bool IsEnabled { get; private set; } = true;

    /// <summary>The longest stored unit list: ample for any agency's structure.</summary>
    public const int LimitedToUnitsMaxLength = 33 * 100;

    /// <summary>
    /// When set, only members of these units (and of units beneath them) hold the module's permissions: unit ids in
    /// <c>N</c> format, sorted and space-separated. Null when the module is not limited; empty when it is limited to
    /// nobody, which fails closed.
    /// </summary>
    public string? LimitedToUnits { get; private set; }

    /// <summary>The units the module is limited to; null when it is not limited.</summary>
    public IReadOnlySet<Guid>? LimitedToUnitIds
        => LimitedToUnits is null
            ? null
            : LimitedToUnits.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();

    private AgencyModule() { } // EF

    private AgencyModule(Guid jurisdictionId, Guid agencyId, string moduleKey)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ModuleKey = moduleKey;
    }

    /// <summary>The agency's first change to <paramref name="moduleKey"/>; until then the module is on.</summary>
    public static AgencyModule Create(Guid jurisdictionId, Guid agencyId, string moduleKey)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("A module setting belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("A module setting belongs to an agency.", nameof(agencyId));
        if (string.IsNullOrWhiteSpace(moduleKey) || moduleKey.Trim().Length > ModuleKeyMaxLength)
            throw new ArgumentException("A module has a key.", nameof(moduleKey));

        return new AgencyModule(jurisdictionId, agencyId, moduleKey.Trim());
    }

    /// <summary>
    /// Limits the module to members of <paramref name="unitIds"/> and the units beneath them, or (null) lifts the
    /// limit. A limit to no unit hides the module from everyone. A choice that changes nothing records nothing.
    /// </summary>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public void LimitToUnits(IReadOnlyCollection<Guid>? unitIds, IReadOnlyCollection<string>? confirmed = null)
    {
        var stored = unitIds is null
            ? null
            : string.Join(' ', unitIds.Where(id => id != Guid.Empty).Distinct().Select(id => id.ToString("N")).Order(StringComparer.Ordinal));
        if (stored is { Length: > LimitedToUnitsMaxLength })
            throw new ArgumentException("Too many units for one module.", nameof(unitIds));
        if (stored == LimitedToUnits)
            return;

        LimitedToUnits = stored;
        AddDomainEvent(new AgencyModuleUnitsChangedDomainEvent(
            Id, JurisdictionId, AgencyId, ModuleKey, LimitedToUnitIds?.ToArray(), confirmed is { Count: > 0 } ? [.. confirmed] : null));
    }

    /// <summary>Switches the module on or off for the agency. A choice that changes nothing records nothing.</summary>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public void SetEnabled(bool enabled, IReadOnlyCollection<string>? confirmed = null)
    {
        if (IsEnabled == enabled)
            return;

        IsEnabled = enabled;
        AddDomainEvent(new AgencyModuleChangedDomainEvent(
            Id, JurisdictionId, AgencyId, ModuleKey, IsEnabled, confirmed is { Count: > 0 } ? [.. confirmed] : null));
    }
}
