namespace Modules.Records.Domain.Common;

/// <summary>
/// The master indices an involvement can point at. Each index has its own involvement entity
/// and table (<see cref="Entities.NameInvolvement"/>, <see cref="Entities.LocationInvolvement"/>,
/// <see cref="Entities.PropertyInvolvement"/>, <see cref="Entities.VehicleInvolvement"/>);
/// they share <see cref="Primitives.InvolvementLink"/> and one read model keyed by this value.
/// The organization index adds its constant here when it is built (phase 6 of
/// Documents/master-indices-plan.md).
/// </summary>
public static class MasterIndexTypes
{
    public const string Name = "Name";
    public const string Location = "Location";
    public const string Property = "Property";
    public const string Vehicle = "Vehicle";

    public static bool IsSupported(string? indexType) =>
        indexType is Name or Location or Property or Vehicle;

    /// <summary>The picklist type that holds the involvement roles for an index.</summary>
    public static string RolePicklistType(string indexType) => indexType switch
    {
        Name => PicklistTypes.NameInvolvementRole,
        Location => PicklistTypes.LocationInvolvementRole,
        Property => PicklistTypes.PropertyInvolvementRole,
        Vehicle => PicklistTypes.VehicleInvolvementRole,
        _ => throw new ArgumentOutOfRangeException(nameof(indexType), indexType, "Unsupported master index type.")
    };
}
