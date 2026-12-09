namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The property segment's code tables (DE 14, 15, 20 and 22), from the same source as the rest of
/// <see cref="NibrsCodes"/>. The values are the system defaults of the matching picklists
/// (<see cref="PicklistDefaults"/>), so the screen's lists and these checks cannot drift apart.
/// The property index (roadmap 1.10) checks entries against them; the property segment's rules are
/// 1.10N's.
/// </summary>
public static partial class NibrsCodes
{
    /// <summary>DE 14 Type Property Loss/Etc.</summary>
    public static readonly NibrsCodeList PropertyLossType = FromDefaults(
        "DE 14", "Type Property Loss/Etc.", PicklistTypes.PropertyLossType);

    /// <summary>DE 15 Property Description.</summary>
    public static readonly NibrsCodeList PropertyDescription = FromDefaults(
        "DE 15", "Property Description", PicklistTypes.PropertyDescription);

    /// <summary>DE 20 Suspected Drug Type.</summary>
    public static readonly NibrsCodeList DrugType = FromDefaults(
        "DE 20", "Suspected Drug Type", PicklistTypes.DrugType);

    /// <summary>DE 22 Type Drug Measurement.</summary>
    public static readonly NibrsCodeList DrugMeasurement = FromDefaults(
        "DE 22", "Type Drug Measurement", PicklistTypes.DrugMeasurement);

    // DE 14 codes the property index uses by number.
    public const string LossNone = "1";
    public const string LossBurned = "2";
    public const string LossCounterfeited = "3";
    public const string LossDamaged = "4";
    public const string LossRecovered = "5";
    public const string LossSeized = "6";
    public const string LossStolen = "7";
    public const string LossUnknown = "8";

    // DE 15 codes with rules of their own in the index.
    public const string PropertyDrugs = "10";
    public const string PropertyFirearms = "13";
    public const string PropertyMoney = "20";

    /// <summary>DE 15 motor vehicle codes, counted in DE 18 and DE 19.</summary>
    public static readonly IReadOnlySet<string> MotorVehicleDescriptions =
        new HashSet<string>(["03", "05", "24", "28", "37"], StringComparer.Ordinal);

    // DE 20 and DE 22 codes with rules of their own.
    public const string DrugMarijuana = "E";
    public const string DrugUnknown = "U";
    public const string DrugOverThreeTypes = "X";
    public const string MeasurementNotReported = "XX";
    public const string MeasurementPlants = "NP";

    /// <summary>Drug types that may be measured in plants (error 367, Texas T-824).</summary>
    public static readonly IReadOnlySet<string> PlantDrugTypes =
        new HashSet<string>(["E", "G", "K"], StringComparer.Ordinal);

    /// <summary>
    /// The DE 22 measurement category of a code: weight, capacity or units, or null for XX
    /// (not reported). Error 306 and Texas T-825 allow a drug type twice only in different categories.
    /// </summary>
    public static string? MeasurementCategory(string? code) => code switch
    {
        "GM" or "KG" or "LB" or "OZ" => "Weight",
        "FO" or "GL" or "LT" or "ML" => "Capacity",
        "DU" or "NP" => "Units",
        _ => null
    };

    private static NibrsCodeList FromDefaults(string dataElement, string name, string picklistType) =>
        new(dataElement, name, PicklistDefaults.For(picklistType).Select(d => C(d.Value, d.Label)).ToList());
}
