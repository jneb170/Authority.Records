namespace Modules.Records.Domain.Common;

/// <summary>Well-known picklist type keys used throughout the system.</summary>
public static class PicklistTypes
{
    public const string ArrestType = "ArrestType";
    public const string Court      = "Court";

    /// <summary>Investigative unit a case is routed to: burglary, crimes against persons, juvenile and so on.</summary>
    public const string InvestigativeUnit = "InvestigativeUnit";

    /// <summary>Kind of work logged on a case: victim contact, canvass, lab submission and so on.</summary>
    public const string CaseActivityType = "CaseActivityType";

    // Master Name Index (MNI) picklist types
    public const string Race      = "Race";
    public const string Sex       = "Sex";
    public const string Suffix    = "Suffix";    // Name suffix: JR, SR, II, III, MD, etc.
    public const string State     = "State";     // Reusable: DL state, Address state, etc.
    public const string HairColor = "HairColor";
    public const string EyeColor  = "EyeColor";

    // Master Location Index (MLI) picklist types
    public const string Direction  = "Direction";   // Street pre/post direction: N, NE, E, SE, S, SW, W, NW
    public const string StreetType = "StreetType";  // St, Ave, Blvd, Dr, Ct, Ln, Pl, Rd, Way, Hwy, Pkwy
    public const string Country    = "Country";     // US, CA, MX, etc.

    // Texas citation mapping picklist types
    public const string ViolationSourceType = "ViolationSourceType";
    public const string ViolationGroup = "ViolationGroup";
    public const string SpeedBand = "SpeedBand";
    public const string MovementViolation = "MovementViolation";
    public const string ParkingViolation = "ParkingViolation";
    public const string EnvironmentFactor = "EnvironmentFactor";
    public const string CollisionConfiguration = "CollisionConfiguration";
    public const string IncidentSeverity = "IncidentSeverity";
    public const string AreaType = "AreaType";
    public const string HighwayType = "HighwayType";

    /// <summary>All known picklist types in a consistent order for admin UIs.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        ArrestType,
        Court,
        Race,
        Sex,
        Suffix,
        State,
        HairColor,
        EyeColor,
        Direction,
        StreetType,
        Country,
        ViolationSourceType,
        ViolationGroup,
        SpeedBand,
        MovementViolation,
        ParkingViolation,
        EnvironmentFactor,
        CollisionConfiguration,
        IncidentSeverity,
        AreaType,
        HighwayType,
        InvestigativeUnit,
        CaseActivityType
    ];
}
