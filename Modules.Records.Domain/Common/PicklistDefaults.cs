namespace Modules.Records.Domain.Common;

/// <summary>
/// System-provided default items seeded when an agency first uses a picklist type.
/// <para>
/// Where NCIC or NIBRS defines the values (ethnicity, skin tone, vehicle colour, premise type,
/// property description and so on), the Value is the code as the standard defines it and the
/// Label is the standard's text, so records can be reported without translation. For local
/// lists the Value is a stable key derived from the label (stripped of spaces and special
/// characters). Code tables the skills only sample (vehicle make, NCIC SMT, gun codes) have no
/// defaults: an agency loads them from the NCIC Code Manual rather than relying on a partial list.
/// </para>
/// </summary>
public static partial class PicklistDefaults
{
    /// <summary>
    /// Returns default (value, label) pairs for a given picklist type.
    /// Returns an empty list for types with no system defaults (e.g. Court — fully agency-defined).
    /// </summary>
    public static IReadOnlyList<(string Value, string Label)> For(string picklistType) =>
        picklistType switch
        {
            // How the arrest came about (post-MVP item 5, P9). How the person was held is the custody record's and why is the report's,
            // so "Custodial" and "Probable Cause" are no longer among them; an agency that has them keeps them.
            PicklistTypes.ArrestType =>
            [
                ("OnView",             "On view"),
                ("Warrant",            "Warrant"),
                ("WarrantOtherAgency", "Warrant from another agency"),
                ("TurnedSelfIn",       "Turned self in"),
                ("Summons",            "Summons or citation"),
                ("OtherAgency",        "Other agency"),
            ],
            // A move to another jail is not a release, since the magistrate's clock still runs: the jail is changed instead.
            PicklistTypes.CustodyReleaseMethod =>
            [
                ("SuretyBond",   "Surety bond"),
                ("CashBond",     "Cash bond"),
                ("PersonalBond", "Personal bond"),
                ("FineOrTime",   "Fine paid or time served"),
                ("NoCharges",    "No charges filed"),
                ("CourtOrder",   "Court order"),
                ("TurnedOver",   "Turned over to another agency"),
            ],
            PicklistTypes.Direction =>
            [
                ("N",  "N"),
                ("NE", "NE"),
                ("E",  "E"),
                ("SE", "SE"),
                ("S",  "S"),
                ("SW", "SW"),
                ("W",  "W"),
                ("NW", "NW"),
            ],
            PicklistTypes.StreetType =>
            [
                ("St",   "St"),
                ("Ave",  "Ave"),
                ("Blvd", "Blvd"),
                ("Dr",   "Dr"),
                ("Ct",   "Ct"),
                ("Ln",   "Ln"),
                ("Pl",   "Pl"),
                ("Rd",   "Rd"),
                ("Way",  "Way"),
                ("Hwy",  "Hwy"),
                ("Pkwy", "Pkwy"),
            ],
            PicklistTypes.Country =>
            [
                ("US", "United States"),
                ("CA", "Canada"),
                ("MX", "Mexico"),
            ],
            PicklistTypes.ViolationSourceType =>
            [
                ("state_statute", "State Statute"),
                ("local_ordinance", "Local Ordinance")
            ],
            PicklistTypes.ViolationGroup =>
            [
                ("speed", "Speed-related violation"),
                ("turn", "Turning violation"),
                ("lane_position", "Lane or roadway position violation"),
                ("parking", "Parking violation"),
                ("other", "Other violation")
            ],
            PicklistTypes.SpeedBand =>
            [
                ("over_5_to_10", "5-10 m.p.h. over limit"),
                ("over_11_to_15", "11-15 m.p.h. over limit"),
                ("over_15", "Over 15 m.p.h. over limit")
            ],
            PicklistTypes.MovementViolation =>
            [
                ("unable_to_stop_clear_distance_ahead", "Unable to stop in assured clear distance ahead"),
                ("improper_left_turn", "Improper LEFT TURN"),
                ("improper_right_turn", "Improper RIGHT TURN"),
                ("no_signal", "No Signal"),
                ("cut_corner", "Cut corner"),
                ("from_wrong_lane", "From wrong lane"),
                ("into_wrong_lane", "Into wrong lane"),
                ("from_wrong_lane_no_intersection", "From wrong lane not reached intersection"),
                ("past_middle_intersection", "Past middle intersection"),
                ("middle_of_intersection", "Middle of intersection"),
                ("wrong_place", "Wrong place"),
                ("at_intersection", "At intersection"),
                ("walk_speed", "Walk speed"),
                ("faster", "Faster"),
                ("cut_in", "Cut in"),
                ("wrong_side_of_pavement", "Wrong side of pavement"),
                ("divided_traffic", "Divided traffic"),
                ("lane", "Lane"),
                ("on_right", "On right"),
                ("on_hill", "On hill"),
                ("straddling", "Straddling"),
                ("wrong_lane", "Wrong lane"),
                ("on_curve", "On curve")
            ],
            PicklistTypes.ParkingViolation =>
            [
                ("other_parking_violation", "Other parking violation"),
                ("overtime", "Overtime"),
                ("area_parking", "Area parking"),
                ("parking_prohibited", "Parking prohibited"),
                ("double_parking", "Double parking"),
                ("expired_meter", "Expired meter")
            ],
            PicklistTypes.EnvironmentFactor =>
            [
                ("slippery_pavement_rain", "Slippery pavement - Rain"),
                ("slippery_pavement_snow", "Slippery pavement - Snow"),
                ("slippery_pavement_ice", "Slippery pavement - Ice"),
                ("night", "Night"),
                ("fog", "Fog"),
                ("cross_traffic", "Cross traffic"),
                ("oncoming_traffic", "Oncoming traffic"),
                ("pedestrian_present", "Pedestrian"),
                ("same_direction_traffic", "Same direction"),
                ("caused_pedestrian_to_dodge", "Caused person to dodge - Pedestrian"),
                ("caused_driver_to_dodge", "Caused person to dodge - Driver"),
                ("near_miss", "Just missed accident")
            ],
            PicklistTypes.CollisionConfiguration =>
            [
                ("pedestrian", "Pedestrian"),
                ("pedestrian_vehicle", "Pedestrian vehicle"),
                ("hit_fixed_object", "Hit fixed object"),
                ("right_angle", "Right angle"),
                ("head_on", "Head on"),
                ("sideswipe", "Sideswipe"),
                ("rear_end", "Rear end"),
                ("ran_off_roadway", "Ran off roadway"),
                ("intersection_related", "Intersection")
            ],
            PicklistTypes.IncidentSeverity =>
            [
                ("property_damage", "PD"),
                ("personal_injury", "PI"),
                ("fatality", "Fatal")
            ],
            PicklistTypes.AreaType =>
            [
                ("business", "Business"),
                ("industrial", "Industrial"),
                ("school", "School"),
                ("residential", "Residential"),
                ("rural", "Rural")
            ],
            PicklistTypes.HighwayType =>
            [
                ("two_lane_undivided", "2 lane undivided"),
                ("three_lane_undivided", "3 lane undivided"),
                ("four_lane_undivided", "4 lane undivided"),
                ("four_lane_divided", "4 lane divided")
            ],
            PicklistTypes.CaseActivityType =>
            [
                ("VictimContact",        "Victim contact"),
                ("WitnessInterview",     "Witness interview"),
                ("SuspectInterview",     "Suspect interview"),
                ("Canvass",              "Neighborhood canvass"),
                ("VideoReview",          "Video review"),
                ("RecordsRequest",       "Records request or subpoena"),
                ("PawnCheck",            "Pawn check"),
                ("LabSubmission",        "Lab submission"),
                ("PhotoLineup",          "Photo lineup"),
                ("SearchWarrant",        "Search warrant"),
                ("ArrestWarrant",        "Arrest warrant"),
                ("Surveillance",         "Surveillance"),
                ("ProsecutorConference", "Prosecutor conference"),
                ("Other",                "Other"),
            ],
            PicklistTypes.ProsecutorOffice =>
            [
                ("CountyAttorney",   "County Attorney"),
                ("DistrictAttorney", "District Attorney"),
            ],
            PicklistTypes.FilingChecklistItem =>
            [
                ("ProbableCauseAffidavit", "Probable cause affidavit"),
                ("Warrants",               "Arrest or search warrants, with affidavits and returns"),
                ("WrittenStatements",      "Written statements"),
                ("RecordedStatements",     "Index of recorded statements and interviews"),
                ("EvidenceList",           "Evidence list with storage location and chain of custody"),
                ("LabResults",             "Lab submissions and results"),
                ("MediaIndex",             "Media index: body-worn and in-car video, 911 audio, photos"),
                ("VictimImpact",           "Victim impact, restitution and protective order information"),
                ("OffenseForms",           "Offense-specific forms: DWI, family violence, lineup"),
            ],
            // The probable cause affidavit is not among them: it is a document with rules of its own (post-MVP item 12, PR 2).
            PicklistTypes.NarrativeKind =>
            [
                (NarrativeKinds.Report,         "Report"),
                (NarrativeKinds.ArrestNarrative, "Arrest narrative"),
                (NarrativeKinds.Statement,      "Statement"),
                (NarrativeKinds.FollowUp,       "Follow-up"),
                (NarrativeKinds.Other,          "Other"),
            ],
            _ => MasterIndexDefaults(picklistType)
        };
}
