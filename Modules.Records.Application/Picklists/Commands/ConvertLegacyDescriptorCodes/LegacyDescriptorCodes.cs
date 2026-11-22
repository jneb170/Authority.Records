using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;

/// <summary>The person descriptor codes the Test Data page seeded before the NCIC defaults.</summary>
public static class LegacyDescriptorCodes
{
    /// <summary>A legacy item, and the NCIC code that replaces it (null: same code, NCIC label).</summary>
    public sealed record Code(string PicklistType, string Value, string Label, string? ReplacedBy);

    public static readonly IReadOnlyList<Code> All =
    [
        new(PicklistTypes.Race, "W", "White", null),
        new(PicklistTypes.Race, "H", "Hispanic or Latino", "U"), // an ethnicity, not a race
        new(PicklistTypes.Race, "B", "Black or African American", null),
        new(PicklistTypes.Race, "A", "Asian", null),
        new(PicklistTypes.Race, "I", "American Indian or Alaska Native", null),
        new(PicklistTypes.Race, "P", "Native Hawaiian or Pacific Islander", null),
        new(PicklistTypes.Race, "M", "Multiracial", "U"),
        new(PicklistTypes.Race, "U", "Unknown", null),

        new(PicklistTypes.HairColor, "BRN", "Brown", "BRO"),
        new(PicklistTypes.HairColor, "BLK", "Black", null),
        new(PicklistTypes.HairColor, "BLD", "Blonde", "BLN"),
        new(PicklistTypes.HairColor, "GRY", "Gray", null),
        new(PicklistTypes.HairColor, "RED", "Red", null),
        new(PicklistTypes.HairColor, "WHT", "White", "WHI"),
        new(PicklistTypes.HairColor, "SND", "Sandy", "SDY"),
        new(PicklistTypes.HairColor, "BAL", "Bald", "XXX"),
        new(PicklistTypes.HairColor, "UNK", "Unknown", "XXX"),

        new(PicklistTypes.EyeColor, "BRN", "Brown", "BRO"),
        new(PicklistTypes.EyeColor, "BLU", "Blue", null),
        new(PicklistTypes.EyeColor, "GRN", "Green", null),
        new(PicklistTypes.EyeColor, "HAZ", "Hazel", null),
        new(PicklistTypes.EyeColor, "GRY", "Gray", null),
        new(PicklistTypes.EyeColor, "BLK", "Black", null),
        new(PicklistTypes.EyeColor, "OTH", "Other", "XXX"),
        new(PicklistTypes.EyeColor, "UNK", "Unknown", "XXX"),
    ];

    /// <summary>The legacy race value that was really an ethnicity.</summary>
    public const string HispanicRace = "H";
    public const string HispanicEthnicity = "H";
}
