namespace Modules.Records.Domain.Common;

/// <summary>
/// How a person is linked to a shared vehicle (roadmap 1.9, D5). A fixed list, because the link is on a
/// record every agency in the jurisdiction reads: a local value would mean nothing to the others. The
/// agency's <c>VehiclePersonRole</c> picklist only labels these values. A driver or passenger on one report
/// is that report's fact, never a link on the vehicle.
/// </summary>
public static class VehiclePersonRoles
{
    public const string RegisteredOwner = "RegisteredOwner";
    public const string Lienholder = "Lienholder";
    public const string Lessee = "Lessee";
    public const string KnownUser = "KnownUser";

    public static readonly IReadOnlyList<string> All = [RegisteredOwner, Lienholder, Lessee, KnownUser];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a role.</summary>
    public static string? Find(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : All.FirstOrDefault(r => string.Equals(r, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The label when the reader's agency has none for the value.</summary>
    public static string Label(string role) => role switch
    {
        RegisteredOwner => "Registered Owner",
        Lienholder => "Lienholder",
        Lessee => "Lessee",
        KnownUser => "Known User",
        _ => role,
    };
}

/// <summary>
/// What a person link on a vehicle rests on (roadmap 1.9, D5), so a records release (1.19) can find what
/// came from motor vehicle records, which the Driver's Privacy Protection Act and state law (Transportation
/// Code ch. 730 in Texas) protect.
/// </summary>
public static class VehiclePersonBases
{
    /// <summary>A state registration or title record.</summary>
    public const string Registration = "Registration";

    /// <summary>What a report recorded.</summary>
    public const string Report = "Report";

    /// <summary>What the person said.</summary>
    public const string OwnerStatement = "OwnerStatement";

    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = [Registration, Report, OwnerStatement, Other];

    public static string? Find(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : All.FirstOrDefault(b => string.Equals(b, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string basis) => basis switch
    {
        Registration => "Registration or title record",
        Report => "Report",
        OwnerStatement => "Owner's statement",
        Other => "Other",
        _ => basis,
    };
}
