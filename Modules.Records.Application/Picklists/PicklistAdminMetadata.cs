using System.Text;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists;

/// <summary>
/// How the Picklists screen names and groups each picklist type (<see cref="PicklistTypes.All"/>): its display name and
/// description, and the group it is listed under. Served by <c>GetPicklistListsQuery</c> (<c>GET /api/v1/admin/picklists</c>).
/// </summary>
public static class PicklistAdminMetadata
{
    public static string GetDisplayName(string type) => type switch
    {
        PicklistTypes.HairColor => "Hair Color",
        PicklistTypes.EyeColor  => "Eye Color",
        PicklistTypes.StreetType => "Street Type",
        PicklistTypes.ViolationSourceType => "Violation Source Type",
        PicklistTypes.ViolationGroup => "Violation Group",
        PicklistTypes.SpeedBand => "Speed Band",
        PicklistTypes.MovementViolation => "Movement Violation",
        PicklistTypes.ParkingViolation => "Parking Violation",
        PicklistTypes.EnvironmentFactor => "Environment Factor",
        PicklistTypes.CollisionConfiguration => "Collision Configuration",
        PicklistTypes.IncidentSeverity => "Incident Severity",
        PicklistTypes.AreaType => "Area Type",
        PicklistTypes.HighwayType => "Highway Type",
        PicklistTypes.NameIdentifierType => "Identifier Type",
        PicklistTypes.NameAddressType => "Address Type",
        PicklistTypes.ScarMarkTattooType => "Scar, Mark or Tattoo Type",
        PicklistTypes.ScarMarkTattooLocation => "Scar, Mark or Tattoo Location",
        PicklistTypes.VehiclePersonRole => "Vehicle Person Role",
        PicklistTypes.CaseActivityType => "Case Activity Type",
        PicklistTypes.ProsecutorOffice => "Prosecutor Office",
        PicklistTypes.FilingChecklistItem => "Filing Checklist Item",
        PicklistTypes.NarrativeKind => "Narrative Kind",
        _ => SplitPascalCase(type)
    };

    public static string GetDescription(string type) => type switch
    {
        PicklistTypes.ArrestType => "How an arrest came about, used on arrest records.",
        PicklistTypes.BookingFacility => "The jails the agency books people into, used on an arrest's custody record.",
        PicklistTypes.CustodyReleaseMethod => "How a person left custody, such as on bond, used on an arrest's custody record.",
        PicklistTypes.JuvenileProcessingOffice =>
            "The offices and rooms designated for processing a juvenile taken into custody, used on a juvenile's arrest.",
        PicklistTypes.JuvenileFacility => "The juvenile detention and intake facilities the agency takes juveniles to, a jail approved to hold juveniles among them, used on a juvenile's arrest.",
        PicklistTypes.Court => "Court destinations and filing options used on citations.",
        PicklistTypes.Race => "Master Name Index descriptors for race and ethnicity reporting.",
        PicklistTypes.Sex => "Master Name Index descriptors for sex and gender entry.",
        PicklistTypes.Suffix => "Name suffixes such as JR, SR, II, and professional designators.",
        PicklistTypes.State => "US states and territories used for licenses and address entry.",
        PicklistTypes.HairColor => "Master Name Index descriptors for physical description entry.",
        PicklistTypes.EyeColor => "Master Name Index descriptors for physical description entry.",
        PicklistTypes.Direction => "Pre- and post-direction values for address formatting.",
        PicklistTypes.StreetType => "Street suffix values such as St, Ave, Blvd, and Rd.",
        PicklistTypes.Country => "Countries, used on addresses and for an arrested person who is a foreign national.",
        PicklistTypes.ViolationSourceType => "Citation violation sources such as state statute and local ordinance.",
        PicklistTypes.ViolationGroup => "Primary citation offense groupings used to print the citation form.",
        PicklistTypes.SpeedBand => "Citation speeding ranges used when a speed violation is recorded.",
        PicklistTypes.MovementViolation => "Citation movement-related checkbox values.",
        PicklistTypes.ParkingViolation => "Citation parking-related checkbox values.",
        PicklistTypes.EnvironmentFactor => "Citation surface, visibility, traffic, and avoidance factors.",
        PicklistTypes.CollisionConfiguration => "Citation collision diagram and impact configuration values.",
        PicklistTypes.IncidentSeverity => "Citation incident severity values such as PD, PI, and Fatal.",
        PicklistTypes.AreaType => "Citation area-context values such as business, school, and rural.",
        PicklistTypes.HighwayType => "Citation roadway type values used for roadway description.",
        PicklistTypes.NameInvolvementRole => "The role a person or business plays on a report: victim, suspect, witness and so on.",
        PicklistTypes.LocationInvolvementRole => "The role a location plays on a report: occurred at, arrest location, recovery location, residence of.",
        PicklistTypes.PropertyInvolvementRole => "What happened to property on a report. The six NIBRS types of loss (stolen, recovered, seized, damaged, burned, counterfeited) are fixed; local roles such as found or safekeeping are not reported to NIBRS.",
        PicklistTypes.PropertyValueSource => "Whose estimate a property value on a report is: owner, officer, receipt, insurer.",
        PicklistTypes.VehicleInvolvementRole => "The role a vehicle plays on a report: suspect vehicle, victim vehicle, towed and so on. A stolen or recovered vehicle is entered as property naming the vehicle, so Stolen and Recovered are refused here.",
        PicklistTypes.Ethnicity => "NCIC and NIBRS ethnicity codes (H, N, U).",
        PicklistTypes.SkinTone => "NCIC skin tone codes (SKN).",
        PicklistTypes.NameIdentifierType => "Identifier types for a person: NCIC OLN, SOC, SID, FBI and miscellaneous-number (MNU) prefixes.",
        PicklistTypes.AliasType => "Kinds of alternate name: alias, maiden or prior name, moniker, misspelling.",
        PicklistTypes.NameAddressType => "Kinds of address for a person: home, mailing, work, temporary, transient.",
        PicklistTypes.ScarMarkTattooType => "NCIC scar, mark and tattoo type codes. Enter from the NCIC Code Manual: NCIC SMT codes combine type and location, so there is no table to load.",
        PicklistTypes.ScarMarkTattooLocation => "NCIC scar, mark and tattoo body location codes. Enter from the NCIC Code Manual: NCIC SMT codes combine type and location, so there is no table to load.",
        PicklistTypes.PremiseType => "NIBRS location type codes (data element 9).",
        PicklistTypes.CoordinateSource => "Where a location's coordinates came from: geocoder, GPS or a manual pin.",
        PicklistTypes.PremiseHazard => "Kinds of hazard note on a place: officer safety, weapons history, dog, hazardous materials, medical, access or gate code. A place's notes are listed in this order.",
        PicklistTypes.VehicleColor => "NCIC vehicle color codes (VCO).",
        PicklistTypes.VehicleMake => "NCIC vehicle make codes (VMA). Load them from the NCIC code table on the list's page.",
        PicklistTypes.VehicleStyle => "NCIC vehicle style codes (VST). Load them from the NCIC code table on the list's page.",
        PicklistTypes.PlateType => "NCIC license plate type codes (LIT). Load them from the NCIC code table on the list's page.",
        PicklistTypes.VehicleType => "Labels for the vehicle index's fixed kinds of vehicle (automobile, truck, motorcycle, trailer, boat and so on). The values are fixed because vehicles are shared across agencies; a new value here is not offered.",
        PicklistTypes.VehicleStatus => "Vehicle status history values: stolen, recovered, towed, impounded, evidence, released.",
        PicklistTypes.VehiclePersonRole => "Labels for how a person is linked to a vehicle in the vehicle index: registered owner, lienholder, lessee, known user. The values are fixed because vehicles are shared across agencies; a new value here is not offered. A driver or passenger belongs to the report, not the vehicle.",
        PicklistTypes.PropertyDescription => "NIBRS property description codes (data element 15).",
        PicklistTypes.PropertyLossType => "NIBRS type of property loss codes (data element 14).",
        PicklistTypes.DrugType => "NIBRS suspected drug type codes (data element 20).",
        PicklistTypes.DrugMeasurement => "NIBRS drug measurement codes (data element 22).",
        PicklistTypes.GunType => "NCIC gun type codes (TYP). Load them from the NCIC code table on the list's page.",
        PicklistTypes.GunMake => "NCIC gun make codes (MAK). Load them from the NCIC code table on the list's page.",
        PicklistTypes.ArticleType => "NCIC article type codes (TYP). Load them from the NCIC code table on the list's page.",
        PicklistTypes.CaseActivityType => "Kinds of logged case work and tasks: victim contact, canvass, lab submission and so on.",
        PicklistTypes.ProsecutorOffice => "Prosecutor's offices the agency files cases with, such as the county or district attorney.",
        PicklistTypes.FilingChecklistItem => "What a prosecutor's filing packet must include beyond what the RMS generates: probable cause affidavit, lab results, media index and so on.",
        PicklistTypes.NarrativeKind => "What a narrative is: a report, an arrest narrative, a statement, a follow-up. Shown beside its title and on prints; a narrative keeps the kind it was given after the kind is switched off.",
        PicklistTypes.ProtectionOrderType => "Kinds of protection order the agency records. A Texas agency gets the Texas orders with the law that sets their length; values marked for another state are never offered.",
        PicklistTypes.ProtectionOrderCondition => "What an order forbids or requires. The nine NCIC protection order conditions (PCO 01 to 09) cannot be switched off; any other condition is sent to NCIC as 08 with its text.",
        PicklistTypes.ProtectionOrderRelationship => "The restrained person's relationship to a protected person, as the order or the state system records it.",
        PicklistTypes.ProtectionOrderServiceMethod => "How an order was served on the restrained person: in person, electronically, at magistration, by substituted service.",
        PicklistTypes.WarrantType => "Kinds of warrant the agency holds for service. A Texas agency gets the Texas warrants with the law that authorises them; values marked for another state are never offered.",
        PicklistTypes.WarrantCaution => "Cautions and medical conditions shown first wherever an active warrant appears. The eighteen NCIC caution codes (CMC) cannot be switched off.",
        PicklistTypes.WarrantBondType => "Kinds of bond a warrant may set.",
        PicklistTypes.WarrantAttemptResult => "What happened when an officer tried to serve a warrant.",
        PicklistTypes.EvidenceCategory => "Kinds of evidence taken into custody. Each category's retention class (firearm, drugs, currency and the rest) is set by the EvidenceCategoryClasses setting; a category it does not list is general evidence.",
        PicklistTypes.EvidencePackaging => "How an item of evidence is packaged when it is submitted: bags, envelopes, boxes, tamper-evident bags.",
        PicklistTypes.EvidenceExternalParty => "Outside parties evidence is handed to: crime laboratories, courts, prosecutors, other agencies.",
        PicklistTypes.EvidenceCheckoutPurpose => "Why an item of evidence is checked out of storage: laboratory analysis, court, an interview.",
        PicklistTypes.EvidenceDestructionMethod => "How evidence is destroyed once its disposal is approved: incineration, shredding, smelting, chemical destruction.",
        PicklistTypes.DigitalEvidenceSystem => "Systems that hold recordings and photographs an incident names by their id: body-worn camera, in-car video, interview room, phone extraction. The DigitalEvidenceLinkTemplates setting gives each its address, so the id becomes a link.",
        PicklistTypes.DigitalEvidenceCategory => "What a recording named on an incident shows: an arrest, a traffic stop, use of force, an interview. Match your camera system's own categories where you can.",
        PicklistTypes.AttachmentType => "What a file attached to a record is: a photograph, a scanned document, a signed statement. Required on every attachment unless the AttachmentTypeRequired setting is off.",
        PicklistTypes.FieldContactReason => "Why an officer made a field contact: a suspicious person or vehicle, an area check, a violation seen, a community contact.",
        PicklistTypes.FieldContactPersonRole => "Labels for what a person was to a field contact: the person contacted, a driver, a passenger, a companion. The values are fixed because the rules on a contact read them, and they cannot be switched off; a new value here is not offered.",
        PicklistTypes.FieldContactAction => "What officers did on a field contact: a frisk, a search, a warning, a citation, an arrest, a referral.",
        _ => "Additional configurable dropdown values used across records."
    };

    public static string GetGroupKey(string type) => type switch
    {
        PicklistTypes.Race or PicklistTypes.Sex or PicklistTypes.Suffix or PicklistTypes.HairColor or PicklistTypes.EyeColor or PicklistTypes.State
            or PicklistTypes.Ethnicity or PicklistTypes.SkinTone or PicklistTypes.NameIdentifierType or PicklistTypes.AliasType
            or PicklistTypes.NameAddressType or PicklistTypes.ScarMarkTattooType or PicklistTypes.ScarMarkTattooLocation
            => "mni",
        PicklistTypes.Direction or PicklistTypes.StreetType or PicklistTypes.Country
            or PicklistTypes.PremiseType or PicklistTypes.CoordinateSource or PicklistTypes.PremiseHazard
            => "mli",
        PicklistTypes.NameInvolvementRole or PicklistTypes.LocationInvolvementRole
            or PicklistTypes.VehicleInvolvementRole
            or PicklistTypes.PropertyInvolvementRole or PicklistTypes.PropertyValueSource
            => "involvement",
        PicklistTypes.VehicleColor or PicklistTypes.VehicleMake or PicklistTypes.VehicleStyle or PicklistTypes.PlateType
            or PicklistTypes.VehicleType or PicklistTypes.VehicleStatus or PicklistTypes.VehiclePersonRole
            => "mvi",
        PicklistTypes.PropertyDescription or PicklistTypes.PropertyLossType or PicklistTypes.DrugType
            or PicklistTypes.DrugMeasurement or PicklistTypes.GunType or PicklistTypes.GunMake or PicklistTypes.ArticleType
            => "mpi",
        PicklistTypes.EvidenceCategory or PicklistTypes.EvidencePackaging or PicklistTypes.EvidenceExternalParty
            or PicklistTypes.EvidenceCheckoutPurpose or PicklistTypes.EvidenceDestructionMethod
            or PicklistTypes.DigitalEvidenceSystem or PicklistTypes.DigitalEvidenceCategory
            => "evidence",
        PicklistTypes.ArrestType or PicklistTypes.BookingFacility or PicklistTypes.CustodyReleaseMethod
            or PicklistTypes.JuvenileProcessingOffice or PicklistTypes.JuvenileFacility
            or PicklistTypes.Court or PicklistTypes.ViolationSourceType or PicklistTypes.ViolationGroup
            or PicklistTypes.SpeedBand or PicklistTypes.MovementViolation or PicklistTypes.ParkingViolation
            or PicklistTypes.EnvironmentFactor or PicklistTypes.CollisionConfiguration or PicklistTypes.IncidentSeverity
            or PicklistTypes.AreaType or PicklistTypes.HighwayType
            or PicklistTypes.CaseActivityType
            or PicklistTypes.ProsecutorOffice or PicklistTypes.FilingChecklistItem
            or PicklistTypes.NarrativeKind
            or PicklistTypes.ProtectionOrderType or PicklistTypes.ProtectionOrderCondition
            or PicklistTypes.ProtectionOrderRelationship or PicklistTypes.ProtectionOrderServiceMethod
            or PicklistTypes.WarrantType or PicklistTypes.WarrantCaution or PicklistTypes.WarrantBondType or PicklistTypes.WarrantAttemptResult
            or PicklistTypes.AttachmentType
            or PicklistTypes.FieldContactReason or PicklistTypes.FieldContactPersonRole or PicklistTypes.FieldContactAction
            => "records",
        _ => "other"
    };

    public static string GetGroupName(string groupKey) => groupKey switch
    {
        "records" => "Records and Case Processing",
        "mni" => "Master Name Index",
        "mli" => "Master Location Index",
        "involvement" => "Report Involvements",
        "mvi" => "Master Vehicle Index",
        "mpi" => "Master Property Index",
        "evidence" => "Property and Evidence",
        _ => "Other Picklists"
    };

    public static string GetGroupDescription(string groupKey) => groupKey switch
    {
        "records" => "Picklists tied directly to arrest, citation, and case workflow.",
        "mni" => "Person-description values reused across names, identifiers, and demographic entry.",
        "mli" => "Address and location values used for street formatting and jurisdictional data.",
        "involvement" => "Roles an index entry can play on a report.",
        "mvi" => "Vehicle descriptors and statuses, using NCIC codes where they exist.",
        "mpi" => "Property, drug and firearm descriptors, using NIBRS and NCIC codes.",
        "evidence" => "Evidence custody values: categories, packaging, outside parties and check-out purposes, and the systems and event types of digital evidence.",
        _ => "Additional dropdown sets that do not fit the main operational buckets yet."
    };

    public static string GetGroupTag(string groupKey) => groupKey switch
    {
        "records" => "Workflow",
        "mni" => "MNI",
        "mli" => "MLI",
        "involvement" => "Roles",
        "mvi" => "MVI",
        "mpi" => "MPI",
        "evidence" => "Evidence",
        _ => "Other"
    };

    public static int GetGroupOrder(string groupKey) => groupKey switch
    {
        "records" => 0,
        "mni" => 1,
        "mli" => 2,
        "involvement" => 3,
        "mvi" => 4,
        "mpi" => 5,
        "evidence" => 6,
        _ => 8
    };

    private static string SplitPascalCase(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length + 8);
        builder.Append(value[0]);

        for (var i = 1; i < value.Length; i++)
        {
            var current = value[i];
            var previous = value[i - 1];

            if (char.IsUpper(current) && (char.IsLower(previous) || char.IsDigit(previous)))
            {
                builder.Append(' ');
            }

            builder.Append(current);
        }

        return builder.ToString();
    }
}
