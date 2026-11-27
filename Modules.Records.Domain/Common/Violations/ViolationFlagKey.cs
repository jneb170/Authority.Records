using System.Text.Json.Serialization;

namespace Modules.Records.Domain.Common.Violations;

/// <summary>
/// The catalog of structured violation checkbox flags that can be set on a citation. Each value
/// is a stable, jurisdiction-neutral key — it is persisted by <em>name</em> (see
/// <c>CitationViolationFlag</c>), so the value order here may be rearranged and members renamed in
/// code is the only thing that breaks identity. To add a checkbox: add a member here and a matching
/// entry in <see cref="ViolationFlagCatalog"/> — no migration is required.
/// </summary>
/// <remarks>
/// These keys replace the legacy free-text substring inference on the printed Texas form, which
/// produced false marks (e.g. "Ice" inside "device"). They describe driving facts that are common
/// across jurisdictions; which subset a given state form renders is a presentation concern.
/// <para>Over the HTTP API a key is its name (<c>"UnreasonableForConditions"</c>), never its number, which is not
/// stable (1.25 slice C).</para>
/// </remarks>
[JsonConverter(typeof(ViolationFlagKeyJsonConverter))]
public enum ViolationFlagKey
{
    // --- Offense grid ---
    UnreasonableForConditions,
    UnableToStop,
    ImproperLeftTurn,
    ImproperRightTurn,
    ImproperPassingAndLaneUsage,
    NoSignal,
    SignalDeviceDisobeyed,
    WrongPlace,
    AtIntersection,
    Lane,
    Straddling,
    CutCorner,
    IntoWrongLane,
    MiddleOfIntersection,
    WalkSpeed,
    CutIn,
    OnRight,
    WrongLane,
    FromWrongLane,
    WrongSideOfPavement,
    Faster,
    OnHill,
    OnCurve,

    // --- Contributors to last violation ---
    Rain,
    Snow,
    Ice,
    Night,
    Fog,

    // --- Caused person to dodge ---
    DodgePedestrian,
    DodgeDriver,
    JustMissedAccident,

    // --- Type of collision ---
    CollisionPropertyDamage,
    CollisionPersonalInjury,
    CollisionFatal,
    CollisionVehicle,
    HitFixedObject,
    CollisionRightAngle,
    CollisionHeadOn,
    CollisionSideswipe,
    CollisionRearEnd
}

/// <summary>
/// Reads and writes a <see cref="ViolationFlagKey"/> by its name only: a number is refused, because the enum's order may
/// change (the key is stored by name).
/// </summary>
public sealed class ViolationFlagKeyJsonConverter() : JsonStringEnumConverter<ViolationFlagKey>(namingPolicy: null, allowIntegerValues: false);
