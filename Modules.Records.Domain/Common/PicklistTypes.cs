namespace Modules.Records.Domain.Common;

/// <summary>Well-known picklist type keys used throughout the system.</summary>
public static class PicklistTypes
{
    public const string ArrestType = "ArrestType";
    public const string Court      = "Court";

    /// <summary>
    /// Picklist types that no longer exist, kept only so migrations and old audit rows can name them. They are not in
    /// <see cref="All"/> and are not picklist type constants of this class.
    /// </summary>
    public static class Retired
    {
        /// <summary>
        /// Retired (roadmap 1.3): cases are routed to the agency's units (<c>OrgUnit</c>), which took over these items
        /// with their ids. No longer an editable picklist.
        /// </summary>
        public const string InvestigativeUnit = "InvestigativeUnit";

        /// <summary>
        /// Retired (roadmap 1.13, D3, D4): "Gang, club, school, government body, other agency". No record read it, and a
        /// "Gang" organization type in every agency's picklists was a designation waiting for a screen. An organization's
        /// type is now a fixed code (<see cref="OrganizationTypes"/>). Its items stay in the table, switched off.
        /// </summary>
        public const string OrganizationType = "OrganizationType";

        /// <summary>
        /// Retired (roadmap 1.13, D4): "Victim business, suspect group, employer". No record read it; an organization on a
        /// report keeps its <see cref="NameInvolvementRole"/>. Its items stay in the table, switched off.
        /// </summary>
        public const string OrganizationInvolvementRole = "OrganizationInvolvementRole";

        /// <summary>
        /// The retired lists whose items are kept, switched off (roadmap 1.13, D4, A2): every picklist command that adds,
        /// changes, switches on or seeds an item, or sets the list's "required" setting, refuses them
        /// (<c>picklist.retired</c>), a configuration import skips them and an export leaves them out, and a start-up step
        /// switches off any item of them found on (<c>RetiredOrganizationPicklists</c>). Switching one off stays allowed.
        /// </summary>
        public static readonly IReadOnlySet<string> SwitchedOff =
            new HashSet<string>(StringComparer.Ordinal) { OrganizationType, OrganizationInvolvementRole };
    }

    /// <summary>Kind of work logged on a case: victim contact, canvass, lab submission and so on.</summary>
    public const string CaseActivityType = "CaseActivityType";

    /// <summary>Prosecutor's offices the agency files cases with: county attorney, district attorney and so on.</summary>
    public const string ProsecutorOffice = "ProsecutorOffice";

    /// <summary>What a filing packet has to include beyond what the RMS generates: probable cause affidavit, lab results and so on.</summary>
    public const string FilingChecklistItem = "FilingChecklistItem";

    /// <summary>What kind of narrative a text is: a report, an arrest narrative, a statement, a follow-up (post-MVP item 12).</summary>
    public const string NarrativeKind = "NarrativeKind";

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

    // Custody record picklist types (post-MVP item 5)
    public const string BookingFacility = "BookingFacility";           // The jails the agency books into (agency-defined, no defaults)
    public const string CustodyReleaseMethod = "CustodyReleaseMethod"; // How a person left custody: on bond, no charges filed

    // A juvenile's custody (post-MVP item 6): both agency-defined, no defaults
    public const string JuvenileProcessingOffice = "JuvenileProcessingOffice"; // The places the juvenile court or board has designated
    public const string JuvenileFacility = "JuvenileFacility";                 // Juvenile detention and intake

    // Citation form picklist types (offense details printed on the citation; first used by the Texas UTC form)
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

    // Master indices (Documents/master-indices-plan.md). Types are added in phase 1 so every
    // later phase finds its picklist ready; the screens that use them arrive with each phase.
    // Where NCIC or NIBRS defines the values, the item Value is the code and the Label its text.

    // Report involvements: the role an index entry plays on a report.
    public const string NameInvolvementRole         = "NameInvolvementRole";         // Victim, Suspect, Witness, ...
    public const string LocationInvolvementRole     = "LocationInvolvementRole";     // Occurred at, arrest location, ...
    public const string VehicleInvolvementRole      = "VehicleInvolvementRole";      // Suspect vehicle, towed, crash, ... (no Stolen or Recovered: property)

    // Master Name Index (phase 2)
    public const string Ethnicity              = "Ethnicity";              // NCIC ETN (same values as NIBRS)
    public const string SkinTone               = "SkinTone";               // NCIC SKN
    public const string NameIdentifierType     = "NameIdentifierType";     // NCIC OLN, SOC, SID, FBI and MNU prefixes
    public const string AliasType              = "AliasType";              // Alias, prior name, moniker, misspelling
    public const string NameAddressType        = "NameAddressType";        // Home, mailing, work, temporary, transient
    public const string ScarMarkTattooType     = "ScarMarkTattooType";     // NCIC SMT type codes: load from the NCIC Code Manual
    public const string ScarMarkTattooLocation = "ScarMarkTattooLocation"; // NCIC SMT body locations: load from the NCIC Code Manual

    // Master Location Index (phase 3)
    public const string PremiseType      = "PremiseType";      // NIBRS DE 9 Location Type
    public const string CoordinateSource = "CoordinateSource"; // Geocoder, GPS, manual pin
    public const string PremiseHazard    = "PremiseHazard";    // Kinds of hazard note: dog, gate code, weapons history, ...

    // Master Vehicle Index (phase 4)
    public const string VehicleColor      = "VehicleColor";      // NCIC VCO
    public const string VehicleMake       = "VehicleMake";       // NCIC VMA: load from the NCIC Code Manual
    public const string VehicleStyle      = "VehicleStyle";      // NCIC VST: load from the NCIC Code Manual
    public const string PlateType         = "PlateType";         // NCIC LIT: load from the NCIC Code Manual
    public const string VehicleType       = "VehicleType";       // Automobile, truck, motorcycle, ...
    public const string VehicleStatus     = "VehicleStatus";     // Stolen, recovered, towed, impounded, ...
    public const string VehiclePersonRole = "VehiclePersonRole"; // Labels for the fixed VehiclePersonRoles

    // Master Property Index (phase 5)
    public const string PropertyDescription = "PropertyDescription"; // NIBRS DE 15
    public const string PropertyLossType    = "PropertyLossType";    // NIBRS DE 14
    public const string DrugType            = "DrugType";            // NIBRS DE 20
    public const string DrugMeasurement     = "DrugMeasurement";     // NIBRS DE 22
    public const string GunType             = "GunType";             // NCIC gun type: load from the NCIC Code Manual
    public const string GunMake             = "GunMake";             // NCIC gun make: load from the NCIC Code Manual
    public const string ArticleType         = "ArticleType";         // NCIC article type: load from the NCIC Code Manual
    public const string PropertyInvolvementRole = "PropertyInvolvementRole"; // Stolen, recovered, seized, ... mapped to NIBRS DE 14 (1.10, D2)
    public const string PropertyValueSource     = "PropertyValueSource";     // Whose estimate a property value is

    // Protection orders (roadmap 1.18). Types and conditions have state defaults; a state's own values are written
    // "TX:..." and are refused for an agency in another state (D8). The nine NCIC PCO conditions cannot be switched off (D9).
    public const string ProtectionOrderType          = "ProtectionOrderType";
    public const string ProtectionOrderCondition     = "ProtectionOrderCondition";
    public const string ProtectionOrderRelationship  = "ProtectionOrderRelationship";  // What the restrained person is to the protected person
    public const string ProtectionOrderServiceMethod = "ProtectionOrderServiceMethod";

    // Warrants (roadmap 1.16). Types have state defaults written "TX:..." for Texas (D4); the eighteen NCIC caution
    // and medical condition codes cannot be switched off (D12).
    public const string WarrantType          = "WarrantType";
    public const string WarrantCaution       = "WarrantCaution";
    public const string WarrantBondType      = "WarrantBondType";
    public const string WarrantAttemptResult = "WarrantAttemptResult";

    // Property and evidence custody (roadmap 1.11, its picklists table). A category's retention class is mapped by the
    // EvidenceCategoryClasses setting, not stored in the value (values are unique within a picklist).
    public const string EvidenceCategory        = "EvidenceCategory";
    public const string EvidencePackaging       = "EvidencePackaging";
    public const string EvidenceExternalParty   = "EvidenceExternalParty";   // A laboratory, court or other party an item is handed to
    public const string EvidenceCheckoutPurpose = "EvidenceCheckoutPurpose";
    public const string EvidenceDestructionMethod = "EvidenceDestructionMethod"; // How a disposition destroys an item (D16)
    public const string DigitalEvidenceSystem   = "DigitalEvidenceSystem";   // The system that holds a recording an incident names (D22)
    public const string DigitalEvidenceCategory = "DigitalEvidenceCategory"; // What the recording shows: an arrest, a traffic stop, an interview

    // Attachments (roadmap 1.8, D5): what a file on a record is, required by default (AttachmentTypeRequired).
    public const string AttachmentType = "AttachmentType";

    // Field contacts (roadmap 1.17, D2, D4, D7). The four person roles cannot be switched off: rules and settings name them.
    public const string FieldContactReason     = "FieldContactReason";
    public const string FieldContactPersonRole = "FieldContactPersonRole"; // Labels for the fixed FieldContactPersonRole values
    public const string FieldContactAction     = "FieldContactAction";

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
        BookingFacility,
        CustodyReleaseMethod,
        JuvenileProcessingOffice,
        JuvenileFacility,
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
        CaseActivityType,
        ProsecutorOffice,
        FilingChecklistItem,
        NarrativeKind,
        NameInvolvementRole,
        LocationInvolvementRole,
        VehicleInvolvementRole,
        Ethnicity,
        SkinTone,
        NameIdentifierType,
        AliasType,
        NameAddressType,
        ScarMarkTattooType,
        ScarMarkTattooLocation,
        PremiseType,
        CoordinateSource,
        PremiseHazard,
        VehicleColor,
        VehicleMake,
        VehicleStyle,
        PlateType,
        VehicleType,
        VehicleStatus,
        VehiclePersonRole,
        PropertyDescription,
        PropertyLossType,
        DrugType,
        DrugMeasurement,
        GunType,
        GunMake,
        ArticleType,
        PropertyInvolvementRole,
        PropertyValueSource,
        ProtectionOrderType,
        ProtectionOrderCondition,
        ProtectionOrderRelationship,
        ProtectionOrderServiceMethod,
        WarrantType,
        WarrantCaution,
        WarrantBondType,
        WarrantAttemptResult,
        EvidenceCategory,
        EvidencePackaging,
        EvidenceExternalParty,
        EvidenceCheckoutPurpose,
        EvidenceDestructionMethod,
        DigitalEvidenceSystem,
        DigitalEvidenceCategory,
        AttachmentType,
        FieldContactReason,
        FieldContactPersonRole,
        FieldContactAction,
    ];
}
