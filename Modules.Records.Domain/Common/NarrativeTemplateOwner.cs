using System.Text.Json.Serialization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Whose a narrative template is, or who hides one (roadmap 3.11, D32), from the widest to the narrowest. A string in the
/// database and in the API.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<NarrativeTemplateLayer>))]
public enum NarrativeTemplateLayer
{
    /// <summary>The region's, for each of its agencies.</summary>
    Region,

    /// <summary>One agency's, for everyone who writes there.</summary>
    Agency,

    /// <summary>One agency's, for the people of one of its roles.</summary>
    Role,

    /// <summary>One person's, for themselves in every agency they work in.</summary>
    User,
}

/// <summary>
/// The holder of a layer: the agency, the role's key and the person it takes, each empty where the layer has none, never null,
/// so that a unique index tells two holders apart. The jurisdiction is the row's own.
/// </summary>
public sealed record NarrativeTemplateOwner
{
    private NarrativeTemplateOwner(NarrativeTemplateLayer layer, Guid agencyId = default, string roleName = "", Guid userId = default) =>
        (Layer, AgencyId, RoleName, UserId) = (layer, agencyId, roleName, userId);

    public NarrativeTemplateLayer Layer { get; }
    public Guid AgencyId { get; }
    public string RoleName { get; }
    public Guid UserId { get; }

    public static NarrativeTemplateOwner Region { get; } = new(NarrativeTemplateLayer.Region);

    public static NarrativeTemplateOwner Agency(Guid agencyId) => new(NarrativeTemplateLayer.Agency, Known(agencyId, "an agency"));

    public static NarrativeTemplateOwner Role(Guid agencyId, string roleName) =>
        new(NarrativeTemplateLayer.Role, Known(agencyId, "an agency"),
            string.IsNullOrWhiteSpace(roleName) ? throw new ArgumentException("A role's template needs its role.", nameof(roleName)) : roleName);

    public static NarrativeTemplateOwner User(Guid userId) => new(NarrativeTemplateLayer.User, userId: Known(userId, "a person"));

    private static Guid Known(Guid id, string what) =>
        id == Guid.Empty ? throw new ArgumentException($"A template of this layer belongs to {what}.") : id;
}
