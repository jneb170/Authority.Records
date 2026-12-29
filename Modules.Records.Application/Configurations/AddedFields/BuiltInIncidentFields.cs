using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.AddedFields;

/// <summary>A field every incident report has: what the screen calls it, the section it is in, and what else people call it.</summary>
public sealed record BuiltInField(string Label, string Section, params string[] AlsoCalled)
{
    /// <summary>It is asked only where the law on file for the agency's state asks it (<see cref="StateProfile.FamilyViolenceLawOn"/>).</summary>
    public bool IsAskedByStateLaw { get; init; }
}

/// <summary>
/// The incident report's own fields, so that an administrator about to add one of them again is pointed to it (roadmap 4.11, D2).
/// The labels are the incident screens', which a test holds this list to (<c>AddedFieldRequestTests</c>): a field added to those
/// screens is added here, or said there to be none an agency would add again.
/// </summary>
public static class BuiltInIncidentFields
{
    private const string Numbers = "Report numbers";
    private const string When = "When and where";
    private const string Officers = "Officers";
    private const string People = "People";
    private const string Property = "Property";
    private const string Vehicles = "Vehicles";
    private const string FamilyViolence = "Family violence";
    private const string Nibrs = "NIBRS";

    public static IReadOnlyList<BuiltInField> All { get; } =
    [
        new("Incident number", Numbers, "Case number", "Report number", "Case #", "Incident #"),
        new("CFS number", Numbers, "Call number", "Call for service number", "CAD number"),
        new("Local number", Numbers),
        new("Occurred from", When, "Date occurred", "Occurred", "Occurred on", "Incident date"),
        new("Occurred to", When),
        new("Reported on", When, "Date reported", "Report date"),
        new("Location", When, "Address of the incident", "Incident location", "Incident address"),
        new("Offenses", "Offenses", "Offense"),
        new("Description", "Description", "Synopsis", "Summary"),
        new("Status", "Record"),

        new("Reporting officer", Officers),
        new("Assisting officers", Officers, "Assisting officer"),
        new("Transporting officer", Officers),
        new("Badge or ID number", Officers, "Badge number"),

        new("Name", People, "First name", "Middle name", "Last name", "Full name"),
        new("Role", People),
        new("Statement taken", People),
        new("Address", People, "Home address"),
        new("Phone", People, "Phone number"),
        new("Sex", People),
        new("Race", People),
        new("Ethnicity", People),
        new("Height", People),
        new("Weight (lb)", People, "Weight"),
        new("Hair", People, "Hair color"),
        new("Eyes", People, "Eye color"),
        new("Date of birth (age)", People, "Date of birth", "DOB", "Age"),
        new("Estimated age, from", People, "Estimated age"),
        new("Estimated age, to", People),
        new("Description and clothing at the time", People, "Clothing"),

        new("Serial number", Property),
        new("Owner", Property),
        new("Owner-applied number", Property),
        new("Quantity", Property),
        new("Total value", Property, "Value"),
        new("Whose estimate", Property),
        new("Where recovered, found or seized", Property),
        new("Drugs", Property),
        new("Remarks", Property),

        new("Role on this report", Vehicles),
        new("Driver", Vehicles),
        new("Damage", Vehicles),
        new("Plate seen", Vehicles, "Plate", "License plate", "Plate number"),
        new("VIN", Vehicles),
        new("Style", Vehicles),
        new("Color", Vehicles),
        new("Commercial vehicle", Vehicles),
        new("Carrying hazardous material", Vehicles, "Hazardous material"),
        new("Features", Vehicles, "Vehicle features"),
        new("Flags", Vehicles, "Vehicle flags"),
        new("Stolen or recovered", Vehicles, "Stolen vehicle", "Recovered vehicle"),

        // The NIBRS card's own "Family violence", which only a Texas report has, leads here too: this one is on every report.
        new("Is this family violence?", FamilyViolence, "Family violence", "Family violence?", "Domestic violence"),
        new("Children present", FamilyViolence, "Child present"),
        new("Deadly weapon used or shown", FamilyViolence, "Deadly weapon"),
        new("Earlier family violence between them", FamilyViolence, "Prior family violence", "Prior domestic violence"),
        new("Emergency protective order asked for by", FamilyViolence, "Emergency protective order", "EPO"),
        new("The address is a foster home, or somebody involved lives at one", FamilyViolence, "Foster home") { IsAskedByStateLaw = true },
        new("Told Family and Protective Services", FamilyViolence) { IsAskedByStateLaw = true },
        new("The suspect is in the military", FamilyViolence, "Suspect in the military") { IsAskedByStateLaw = true },
        new("Notice sent to the military", FamilyViolence, "Notice to the military") { IsAskedByStateLaw = true },
        new("Written notice given to the victim?", FamilyViolence, "Written notice given", "Written notice"),
        new("Why the notice was not given", FamilyViolence),
        new("Breathing or circulation impeded", FamilyViolence, "Breathing impeded", "Strangulation"),
        new("Injuries photographed", FamilyViolence),

        new("Attempted or completed", Nibrs),
        new("Bias motivation", Nibrs, "Hate crime", "Bias"),
        new("Cargo theft", Nibrs),
        new("Circumstances", Nibrs),
        new("Cleared", Nibrs, "Clearance"),
        new("Cleared on", Nibrs, "Clearance date"),
        new("Criminal activity", Nibrs, "Gang", "Gang related"),
        new("Injury", Nibrs, "Injuries"),
        new("Justifiable homicide circumstance", Nibrs),
        new("Location type", Nibrs, "Premise type", "Kind of place"),
        new("Method of entry", Nibrs),
        new("Offender suspected of using", Nibrs, "Alcohol involved", "Drugs involved"),
        new("ORI", Nibrs),
        new("Officer activity", Nibrs),
        new("Officer assignment", Nibrs),
        new("Property involved", Nibrs),
        new("Relationship", Nibrs, "Victim to offender relationship"),
        new("Resident status", Nibrs),
        new("Rooms or units entered", Nibrs),
        new("Type of victim", Nibrs, "Victim type"),
        new("Weapon or force", Nibrs, "Weapon", "Weapon used"),
    ];

    private static readonly Dictionary<string, BuiltInField> ByName = All
        .SelectMany(f => f.AlsoCalled.Prepend(f.Label).Select(name => (Name: AddedFieldLimits.Fold(name), Field: f)))
        .GroupBy(f => f.Name, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Field, StringComparer.Ordinal);

    /// <summary>The field of that name, case and spacing ignored, that a report has in <paramref name="state"/>, or null.</summary>
    public static BuiltInField? Find(string name, StateProfile state) =>
        ByName.GetValueOrDefault(AddedFieldLimits.Fold(name)) is { } field && (!field.IsAskedByStateLaw || state.FamilyViolenceLawOn(DateOnly.MaxValue) is not null) ? field : null;
}
