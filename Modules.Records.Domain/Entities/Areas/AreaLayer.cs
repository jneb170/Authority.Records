using System.Text;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>
/// One way an agency divides its city: its beats, its districts, its reporting areas (roadmap 1.12, D14). It belongs to the agency,
/// never to the jurisdiction, since two agencies that share their locations have beats of their own. The boundaries are in its
/// <see cref="AreaLayerVersion"/>s, each with the date it takes effect.
/// </summary>
public sealed class AreaLayer : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 100;

    /// <summary>Longer than a name: composing Unicode text can lengthen it.</summary>
    public const int FoldedNameMaxLength = NameMaxLength * 3;

    /// <summary>The most layers an agency keeps. None is ever deleted, and no agency divides its city in fifty ways.</summary>
    public const int MaxPerAgency = 50;

    public const string KindCode = "area-layer.kind";
    public const string NameCode = "area-layer.name";
    public const string ParentCode = "area-layer.parent";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="AreaLayerKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>What the agency calls it ("Patrol beats"): no two of its layers alike.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The name as "no two alike" compares it (<see cref="Fold"/>).</summary>
    public string FoldedName { get; private set; } = string.Empty;

    /// <summary>The layer whose areas hold this one's, as districts hold beats.</summary>
    public Guid? ParentLayerId { get; private set; }

    /// <summary>
    /// The agency says that an area of this layer is large enough to be printed in what it publishes, in place of the ZIP code (D24).
    /// </summary>
    public bool UsableInPublicOutputs { get; private set; }

    private AreaLayer() { } // EF

    private AreaLayer(Guid id, Guid jurisdictionId, Guid agencyId)
    {
        Id = id;
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
    }

    /// <param name="layers">Every layer of the agency, for the rules between layers.</param>
    public static AreaLayer Create(
        Guid jurisdictionId, Guid agencyId, string? kind, string? name, Guid? parentLayerId, bool usableInPublicOutputs,
        IReadOnlyCollection<AreaLayer> layers)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new DomainException("area-layer.agency", "An area layer belongs to an agency.");

        var layer = new AreaLayer(Guid.NewGuid(), jurisdictionId, agencyId);
        layer.Set(kind, name, parentLayerId, usableInPublicOutputs, layers);
        layer.AddDomainEvent(new AreaLayerSavedDomainEvent(
            layer.Id, agencyId, layer.Name, PreviousLayerName: null, layer.Kind, layer.ParentName(layers), usableInPublicOutputs, ChangedFields: null, Created: true));
        return layer;
    }

    /// <summary>Replaces what the layer says of itself. A save that changes nothing records nothing.</summary>
    /// <param name="layers">Every layer of the agency, this one among them or not.</param>
    public void Update(string? kind, string? name, Guid? parentLayerId, bool usableInPublicOutputs, IReadOnlyCollection<AreaLayer> layers)
    {
        var before = (Kind, Name, ParentLayerId, UsableInPublicOutputs);
        Set(kind, name, parentLayerId, usableInPublicOutputs, layers);
        var changed = new List<string>();
        if (before.Kind != Kind) changed.Add("kind");
        if (before.Name != Name) changed.Add("name");
        if (before.ParentLayerId != ParentLayerId) changed.Add("parent");
        if (before.UsableInPublicOutputs != UsableInPublicOutputs) changed.Add("public outputs");
        if (changed.Count == 0)
            return;

        AddDomainEvent(new AreaLayerSavedDomainEvent(
            Id, AgencyId, Name, before.Name == Name ? null : before.Name, Kind, ParentName(layers), UsableInPublicOutputs, string.Join(",", changed),
            Created: false));
    }

    private string? ParentName(IEnumerable<AreaLayer> layers) => layers.FirstOrDefault(l => l.Id == ParentLayerId)?.Name;

    private void Set(string? kind, string? name, Guid? parentLayerId, bool usableInPublicOutputs, IReadOnlyCollection<AreaLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        var known = AreaLayerKinds.Find(kind) ?? throw new DomainException(KindCode, "Choose what kind of area the layer holds.");
        if (NameRefusal(name) is { } refusal)
            throw new DomainException(NameCode, refusal);
        if (ParentRefusal(parentLayerId, layers) is { } parentRefusal)
            throw new DomainException(ParentCode, parentRefusal);

        Kind = known;
        Name = name!.Trim();
        FoldedName = Fold(Name);
        ParentLayerId = parentLayerId;
        UsableInPublicOutputs = usableInPublicOutputs;
    }

    /// <summary>Why the text cannot be a layer's name, or null.</summary>
    public static string? NameRefusal(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return "Give the layer a name.";
        if (trimmed.Length > NameMaxLength)
            return $"A layer's name is at most {NameMaxLength} characters.";
        return AgencyRole.UnsafeCharacter(trimmed) is { } unsafeCharacter ? $"A layer's name cannot hold {unsafeCharacter}." : null;
    }

    /// <summary>The name in one case with single spaces.</summary>
    public static string Fold(string name) =>
        string.Join(' ', name.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>A layer stands in another of its agency, and never, however many lie between, in itself.</summary>
    private string? ParentRefusal(Guid? parentLayerId, IReadOnlyCollection<AreaLayer> layers)
    {
        var above = layers.Where(l => l.AgencyId == AgencyId && l.Id != Id).ToDictionary(l => l.Id);
        var seen = new HashSet<Guid>();
        for (var next = parentLayerId; next is { } id; next = above[id].ParentLayerId)
        {
            if (id == Id)
                return "A layer cannot be placed within itself or within one that is within it.";
            if (!above.ContainsKey(id))
                return "Choose one of the agency's layers for this one to be within.";
            if (!seen.Add(id))
                break; // Two moves at one moment that made a loop above this layer: not this layer's to refuse.
        }
        return null;
    }
}
