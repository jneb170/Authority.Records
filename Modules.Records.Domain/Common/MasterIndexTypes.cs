namespace Modules.Records.Domain.Common;

/// <summary>
/// The master indices an involvement can point at. Each index has its own involvement entity
/// and table (<see cref="Entities.NameInvolvement"/>, <see cref="Entities.LocationInvolvement"/>);
/// they share <see cref="Primitives.InvolvementLink"/> and one read model keyed by this value.
/// The vehicle, property and organization indices add their constant here when they are built
/// (phases 4 to 6 of Documents/master-indices-plan.md).
/// </summary>
public static class MasterIndexTypes
{
    public const string Name = "Name";
    public const string Location = "Location";
    public const string Property = "Property";

    public static bool IsSupported(string? indexType) =>
        indexType is Name or Location or Property;

    /// <summary>The picklist type that holds the involvement roles for an index.</summary>
    public static string RolePicklistType(string indexType) => indexType switch
    {
        Name => PicklistTypes.NameInvolvementRole,
        Location => PicklistTypes.LocationInvolvementRole,
        Property => PicklistTypes.PropertyInvolvementRole,
        _ => throw new ArgumentOutOfRangeException(nameof(indexType), indexType, "Unsupported master index type.")
    };
}
