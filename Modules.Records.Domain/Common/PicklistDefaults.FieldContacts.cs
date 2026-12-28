using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the field contact picklists (roadmap 1.17, <c>Documents/specs/1.17-field-interviews.md</c>, Settings). The
/// same in every state: a stop's own answers are fixed code sets (amendment A3), not picklists.
/// </summary>
public static partial class PicklistDefaults
{
    private static IReadOnlyList<(string Value, string Label)> FieldContactDefaults(string picklistType) =>
        picklistType switch
        {
            PicklistTypes.FieldContactReason =>
            [
                ("SuspiciousPerson",    "Suspicious person"),
                ("SuspiciousVehicle",   "Suspicious vehicle"),
                ("AreaOrPremisesCheck", "Area or premises check"),
                ("AttemptToLocate",     "Attempt to locate"),
                ("FollowUpToCall",      "Follow-up to a call for service"),
                ("TrafficViolation",    "Traffic violation"),
                ("EquipmentViolation",  "Equipment violation"),
                ("PedestrianViolation", "Pedestrian violation"),
                ("CommunityContact",    "Community or problem-solving contact"),
                ("Other",               "Other"),
            ],
            PicklistTypes.FieldContactPersonRole =>
            [
                (nameof(FieldContactPersonRole.Contacted), "Person contacted"),
                (nameof(FieldContactPersonRole.Driver),    "Driver"),
                (nameof(FieldContactPersonRole.Passenger), "Passenger"),
                (nameof(FieldContactPersonRole.Companion), "Companion"),
            ],
            PicklistTypes.FieldContactAction =>
            [
                (FieldContactActions.Frisk,         "Frisk"),
                (FieldContactActions.SearchPerson,  "Search of person"),
                (FieldContactActions.SearchVehicle, "Search of vehicle"),
                ("Handcuffed",                      "Handcuffed"),
                ("VerbalWarning",                   "Verbal warning"),
                ("WrittenWarning",                  "Written warning"),
                ("Citation",                        "Citation"),
                ("Arrest",                          "Arrest"),
                ("Released",                        "Released"),
                ("Transported",                     "Transported"),
                ("Referred",                        "Referred"),
            ],
            _ => EvidenceDefaults(picklistType)
        };
}
