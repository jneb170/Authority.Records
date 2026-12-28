namespace Modules.Records.Domain.Common;

/// <summary>
/// The roles a vehicle may not take on a report (roadmap 1.9, D24). A stolen, recovered or damaged vehicle is recorded
/// once: its NIBRS property facts (loss type, value, recovery date) are a property involvement of an item naming the
/// vehicle, so a vehicle involvement in a Stolen or Recovered role would record the same loss twice. The role picklist
/// (<see cref="PicklistTypes.VehicleInvolvementRole"/>) is the agency's own; an item with one of these values, left from
/// the defaults before D24 or added by hand, is refused.
/// </summary>
public static class VehicleInvolvementRoles
{
    public const string Stolen = "Stolen";
    public const string Recovered = "Recovered";

    /// <summary>The default role of a victim's own vehicle: what a report says of whose it is when it names no driver or owner.</summary>
    public const string VictimVehicle = "VictimVehicle";

    /// <summary>The role values that are property losses, compared without regard to case.</summary>
    public static readonly IReadOnlySet<string> PropertyLossRoles =
        new HashSet<string>([Stolen, Recovered], StringComparer.OrdinalIgnoreCase);

    public static bool IsPropertyLoss(string? roleValue) => roleValue is not null && PropertyLossRoles.Contains(roleValue.Trim());
}
