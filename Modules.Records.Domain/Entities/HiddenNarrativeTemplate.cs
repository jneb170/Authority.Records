using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A narrative template an agency, a role or a person has from a layer above and does not want offered (roadmap 3.11, D32).
/// The template is untouched and everybody else is still offered it; showing it again deletes the row.
/// </summary>
public sealed class HiddenNarrativeTemplate : IMultiTenant
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The template hidden: a <see cref="LayerNarrativeTemplate"/> or an agency's <see cref="NarrativeTemplate"/>. Neither kind that can be hidden is ever deleted.</summary>
    public Guid TemplateId { get; private set; }

    /// <summary>Who hides it: <see cref="NarrativeTemplateLayer.Agency"/>, <see cref="NarrativeTemplateLayer.Role"/> or <see cref="NarrativeTemplateLayer.User"/>.</summary>
    public NarrativeTemplateLayer Layer { get; private set; }

    /// <summary>The agency that hides it, or whose role does; empty for a person.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>The role's key; empty for an agency and a person.</summary>
    public string RoleName { get; private set; } = string.Empty;

    /// <summary>The person who hides it for themselves; empty for an agency and a role.</summary>
    public Guid UserId { get; private set; }

    public DateTime HiddenAtUtc { get; private set; }

    private HiddenNarrativeTemplate() { } // EF

    public HiddenNarrativeTemplate(Guid jurisdictionId, Guid templateId, NarrativeTemplateOwner by, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (jurisdictionId == Guid.Empty || templateId == Guid.Empty || by.Layer == NarrativeTemplateLayer.Region)
            throw new ArgumentException("A template is hidden by an agency, a role or a person of a jurisdiction: a region has nothing above it.", nameof(by));
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        TemplateId = templateId;
        (Layer, AgencyId, RoleName, UserId) = (by.Layer, by.AgencyId, by.RoleName, by.UserId);
        HiddenAtUtc = nowUtc;
    }
}
