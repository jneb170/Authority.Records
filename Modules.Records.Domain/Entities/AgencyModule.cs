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

    /// <summary>Switches the module on or off for the agency. A choice that changes nothing records nothing.</summary>
    public void SetEnabled(bool enabled)
    {
        if (IsEnabled == enabled)
            return;

        IsEnabled = enabled;
        AddDomainEvent(new AgencyModuleChangedDomainEvent(Id, JurisdictionId, AgencyId, ModuleKey, IsEnabled));
    }
}
