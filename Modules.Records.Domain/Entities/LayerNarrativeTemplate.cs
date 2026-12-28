using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A narrative template of a region, of one of an agency's roles or of a person (roadmap 3.11, D32). An agency's own stay
/// <see cref="NarrativeTemplate"/> rows: the version before this one filters those by agency alone, and would have offered
/// one person's template to everybody in it. A region's and a role's are switched off, never deleted, as an agency's are; a
/// person may delete theirs, and nothing of it stays.
/// <para>
/// It raises no event: the request that changes it writes the change row, since a region's belongs in every agency's trail
/// and a person's is about their own preferences (D16, D28).
/// </para>
/// </summary>
public sealed class LayerNarrativeTemplate : IMultiTenant
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>Whose it is: <see cref="NarrativeTemplateLayer.Region"/>, <see cref="NarrativeTemplateLayer.Role"/> or <see cref="NarrativeTemplateLayer.User"/>.</summary>
    public NarrativeTemplateLayer Layer { get; private set; }

    /// <summary>The agency whose role it is for; empty for a region's and a person's.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>The role's key, which never changes; empty for a region's and a person's.</summary>
    public string RoleName { get; private set; } = string.Empty;

    /// <summary>The person whose it is; empty for a region's and a role's.</summary>
    public Guid UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The offense codes, as <see cref="NarrativeTemplate.Codes"/> holds them.</summary>
    public string Codes { get; private set; } = string.Empty;

    public string Text { get; private set; } = string.Empty;

    /// <summary>The kind of narrative it starts, as <see cref="NarrativeTemplate.KindValue"/> holds it; null for none.</summary>
    public string? KindValue { get; private set; }

    public bool IsActive { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Counts its changes: a change names the one it was made from, and is refused when another came first.</summary>
    public int Edition { get; private set; }

    private LayerNarrativeTemplate() { } // EF

    public LayerNarrativeTemplate(Guid jurisdictionId, NarrativeTemplateOwner owner, NarrativeTemplateContent content, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (jurisdictionId == Guid.Empty || owner.Layer == NarrativeTemplateLayer.Agency)
            throw new ArgumentException("A template of this table belongs to a region, a role or a person of a jurisdiction.", nameof(owner));
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        (Layer, AgencyId, RoleName, UserId) = (owner.Layer, owner.AgencyId, owner.RoleName, owner.UserId);
        (Name, Codes, Text, KindValue) = content;
        IsActive = true;
        Changed(nowUtc);
    }

    public IReadOnlyList<string> CodeList => NarrativeTemplateContent.CodesOf(Codes);

    /// <summary>Changes the name, codes, text and kind, and says whether anything changed.</summary>
    public bool Update(NarrativeTemplateContent content, DateTime nowUtc)
    {
        if (content == new NarrativeTemplateContent(Name, Codes, Text, KindValue))
            return false;
        (Name, Codes, Text, KindValue) = content;
        Changed(nowUtc);
        return true;
    }

    /// <summary>Offers it, or stops offering it, and says whether that changed anything. A person deletes theirs instead.</summary>
    public bool SetActive(bool isActive, DateTime nowUtc)
    {
        if (IsActive == isActive)
            return false;
        IsActive = isActive;
        Changed(nowUtc);
        return true;
    }

    private void Changed(DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        Edition++;
    }
}
