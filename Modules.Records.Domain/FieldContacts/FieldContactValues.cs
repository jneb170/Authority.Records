namespace Modules.Records.Domain.FieldContacts;

// The fixed lists of roadmap 1.17 (Documents/specs/1.17-field-interviews.md). Rules hang off them (the legal basis, the
// review, the stop's data, who makes a contact juvenile), so they are not an agency's to rename or switch off.

/// <summary>
/// What sort of contact it was (D2). Numbered from 1, so a kind nobody chose is refused rather than read as an observation;
/// stored by name.
/// </summary>
public enum FieldContactKind
{
    /// <summary>Seen, not spoken to.</summary>
    Observation = 1,

    /// <summary>An encounter the person was free to leave.</summary>
    Consensual,

    /// <summary>An investigative detention on reasonable suspicion, a pedestrian stop included.</summary>
    Detention,

    /// <summary>A stop of a motor vehicle for an alleged violation of a law or ordinance.</summary>
    MotorVehicleStop,
}

/// <summary>The words for <see cref="FieldContactKind"/>, the same everywhere the server writes one.</summary>
public static class FieldContactKinds
{
    public static string Label(FieldContactKind kind) => kind switch
    {
        FieldContactKind.Observation => "Observation",
        FieldContactKind.Consensual => "Consensual encounter",
        FieldContactKind.Detention => "Detention",
        FieldContactKind.MotorVehicleStop => "Motor vehicle stop",
        _ => kind.ToString(),
    };
}

/// <summary>Where a contact stands (D10). There is no approval gate: a contact is complete when its author submits it.</summary>
public enum FieldContactStatus
{
    /// <summary>Saved, and perhaps incomplete.</summary>
    Draft,

    /// <summary>Complete under every rule for its kind.</summary>
    Submitted,
}

/// <summary>
/// What a person was to the contact (D4). The picklist <c>FieldContactPersonRole</c> holds an agency's labels for these four;
/// its items cannot be switched off, and a value it adds is not offered, because the settings and the stop's rules name them.
/// Numbered from 1 as <see cref="FieldContactKind"/> is.
/// </summary>
public enum FieldContactPersonRole
{
    /// <summary>The person the contact was with.</summary>
    Contacted = 1,

    /// <summary>The person driving a vehicle on the contact.</summary>
    Driver,

    /// <summary>Anyone else in a vehicle on the contact.</summary>
    Passenger,

    /// <summary>Someone with the person contacted.</summary>
    Companion,
}

/// <summary>The names of <see cref="FieldContactPersonRole"/>, the values of its picklist's locked items.</summary>
public static class FieldContactPersonRoles
{
    public static readonly IReadOnlySet<string> Values =
        new HashSet<string>(Enum.GetNames<FieldContactPersonRole>(), StringComparer.Ordinal);
}

/// <summary>
/// The seeded <c>FieldContactAction</c> items a rule names: a frisk or a search needs its own basis before the contact is
/// submitted (D7).
/// </summary>
public static class FieldContactActions
{
    public const string Frisk = "Frisk";
    public const string SearchPerson = "SearchPerson";
    public const string SearchVehicle = "SearchVehicle";
}
