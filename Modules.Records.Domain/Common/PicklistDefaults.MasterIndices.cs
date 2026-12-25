namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the master index picklists (Documents/master-indices-plan.md). Sources:
/// NCIC tables from the ncic-cjis skill (references/ncic-code-tables.md), NIBRS data elements
/// from the nibrs-ucr-reporting skill (references/data-elements-1-22.md), and the local lists
/// in the rms-data-entry skill (references/master-indices.md and incident-report-entry.md).
/// Labels follow the source text, except that the FBI's en dashes and curly apostrophes are
/// written as plain hyphens and apostrophes so they can be typed in a search box.
/// </summary>
public static partial class PicklistDefaults
{
    private static IReadOnlyList<(string Value, string Label)> MasterIndexDefaults(string picklistType) =>
        picklistType switch
        {
            // ── Report involvements (rms-data-entry) ─────────────────────────────
            PicklistTypes.NameInvolvementRole =>
            [
                ("Victim",         "Victim"),
                ("Suspect",        "Suspect"),
                ("Arrestee",       "Arrestee"),
                ("ReportingParty", "Reporting Party / Complainant"),
                ("Witness",        "Witness"),
                ("Involved",       "Involved / Mentioned"),
                ("MissingPerson",  "Missing Person"),
                ("Runaway",        "Runaway"),
                ("ParentGuardian", "Parent / Guardian"),
                ("Owner",          "Owner"),
                ("Driver",         "Driver"),
                ("Passenger",      "Passenger"),
                ("Deceased",       "Deceased"),
            ],
            PicklistTypes.LocationInvolvementRole =>
            [
                ("OccurredAt",       "Occurred At"),
                ("ArrestLocation",   "Arrest Location"),
                ("RecoveryLocation", "Recovery Location"),
                ("ResidenceOf",      "Residence Of"),
            ],
            // Property on a report (roadmap 1.10, D2). A value that is a NIBRS DE 14 code from 2 to 7
            // is that type of loss; the six official items cannot be deactivated or recoded
            // (PropertyInvolvementRoles). The others are local and not reported to NIBRS. None (1)
            // and Unknown (8) are not item roles (D3).
            PicklistTypes.PropertyInvolvementRole =>
            [
                ("7",           "Stolen"),
                ("5",           "Recovered"),
                ("6",           "Seized"),
                ("4",           "Destroyed/Damaged/Vandalized"),
                ("2",           "Burned"),
                ("3",           "Counterfeited/Forged"),
                ("EVIDENCE",    "Evidence"),
                ("FOUND",       "Found"),
                ("LOST",        "Lost"),
                ("SAFEKEEPING", "Safekeeping"),
            ],
            PicklistTypes.PropertyValueSource =>
            [
                ("Owner",    "Owner or victim"),
                ("Officer",  "Officer"),
                ("Receipt",  "Receipt or appraisal"),
                ("Insurer",  "Insurer"),
                ("Other",    "Other"),
            ],
            // Vehicles on a report (roadmap 1.9, D24): the roles that are not property losses. A stolen or recovered
            // vehicle is a property involvement of an item naming the vehicle, so neither is a role here
            // (VehicleInvolvementRoles refuses them).
            PicklistTypes.VehicleInvolvementRole =>
            [
                ("SuspectVehicle", "Suspect Vehicle"),
                ("VictimVehicle",  "Victim Vehicle"),
                ("Towed",          "Towed"),
                ("CrashInvolved",  "Involved in Crash"),
            ],

            // ── Master Name Index ───────────────────────────────────────────────
            // NCIC SEX (person files). The Interstate Identification Index uses X for unknown.
            PicklistTypes.Sex =>
            [
                ("M", "Male"),
                ("F", "Female"),
                ("U", "Unknown"),
            ],
            // NCIC RAC; NIBRS uses the same six letters for victim, offender and arrestee race.
            // Neither has a Hispanic race: that is ethnicity.
            PicklistTypes.Race =>
            [
                ("A", "Asian"),
                ("B", "Black"),
                ("I", "American Indian or Alaskan Native"),
                ("P", "Native Hawaiian or Other Pacific Islander"),
                ("W", "White"),
                ("U", "Unknown"),
            ],
            // NCIC HAI. BLD (bald) appears on some state forms; NCIC uses XXX for completely bald.
            PicklistTypes.HairColor =>
            [
                ("BLK", "Black"),
                ("BLN", "Blond or strawberry"),
                ("BLU", "Blue"),
                ("BRO", "Brown"),
                ("GRY", "Gray or partially gray"),
                ("GRN", "Green"),
                ("ONG", "Orange"),
                ("PNK", "Pink"),
                ("PLE", "Purple"),
                ("RED", "Red or auburn"),
                ("SDY", "Sandy"),
                ("WHI", "White"),
                ("XXX", "Unknown or completely bald"),
            ],
            // NCIC EYE.
            PicklistTypes.EyeColor =>
            [
                ("BLK", "Black"),
                ("BLU", "Blue"),
                ("BRO", "Brown"),
                ("GRY", "Gray"),
                ("GRN", "Green"),
                ("HAZ", "Hazel"),
                ("MAR", "Maroon"),
                ("MUL", "Multicolored"),
                ("PNK", "Pink"),
                ("XXX", "Unknown"),
            ],
            // NCIC ETN; NIBRS uses the same three values.
            PicklistTypes.Ethnicity =>
            [
                ("H", "Hispanic or Latino"),
                ("N", "Not Hispanic or Latino"),
                ("U", "Unknown"),
            ],
            // NCIC SKN.
            PicklistTypes.SkinTone =>
            [
                ("ALB", "Albino"),
                ("BLK", "Black"),
                ("DRK", "Dark"),
                ("DBR", "Dark brown"),
                ("FAR", "Fair"),
                ("LGT", "Light"),
                ("LBR", "Light brown"),
                ("MED", "Medium"),
                ("MBR", "Medium brown"),
                ("OLV", "Olive"),
                ("RUD", "Ruddy"),
                ("SAL", "Sallow"),
                ("YEL", "Yellow"),
            ],
            // NCIC person identifier fields, then the MNU miscellaneous-number prefixes the
            // skill lists (the full MNU prefix list is in the NCIC Code Manual), then an
            // organization's four (roadmap 1.13, D8: OrganizationIdentifierTypes).
            PicklistTypes.NameIdentifierType =>
            [
                ("OLN", "Operator's licence or state ID number"),
                ("SOC", "Social Security Number"),
                ("SID", "State identification number"),
                ("FBI", "FBI number (UCN)"),
                ("AF",  "Air Force serial number"),
                ("AR",  "Alien registration number"),
                ("AS",  "Army serial number"),
                ("CG",  "Coast Guard serial number"),
                ("MC",  "Marine Corps serial number"),
                ("MD",  "Mariner's document number"),
                ("NS",  "Navy serial number"),
                ("OA",  "Originating agency police or identification number"),
                ("PI",  "Personal identification number (state-issued non-driver ID)"),
                ("PP",  "Passport number"),
                ("SS",  "Selective Service number"),
                ("VA",  "Veterans Administration claim number"),
                (OrganizationIdentifierTypes.Fein,            "Federal employer identification number"),
                (OrganizationIdentifierTypes.StateTaxpayerId, "State taxpayer number"),
                (OrganizationIdentifierTypes.SalesTaxPermit,  "Sales tax permit number"),
                (OrganizationIdentifierTypes.BusinessLicence, "Business, alcohol or other license or permit number"),
            ],
            // An organization's legal and trade names (roadmap 1.13, D6) after a person's.
            PicklistTypes.AliasType =>
            [
                ("Alias",       "Alias (AKA)"),
                (AliasTypes.PriorName, "Maiden or Prior Name"),
                ("Moniker",     "Nickname or Moniker"),
                ("Misspelling", "Misspelling"),
                (AliasTypes.LegalName, "Legal name"),
                (AliasTypes.TradeName, "Trade name (DBA)"),
            ],
            // Premises: where an organization operates (roadmap 1.13, D7), never switched off (PicklistItem.IsAlwaysOn).
            PicklistTypes.NameAddressType =>
            [
                ("Home",      "Home"),
                ("Mailing",   "Mailing"),
                ("Work",      "Work"),
                ("Temporary", "Temporary"),
                ("Transient", "Homeless or Transient"),
                (NameAddressTypes.Premises, "Premises (where it operates)"),
            ],

            // ── Master Location Index ───────────────────────────────────────────
            // NIBRS DE 9 Location Type. The source list has no 22, 26-36 or 43.
            PicklistTypes.PremiseType =>
            [
                ("01", "Air/Bus/Train Terminal"),
                ("02", "Bank/Savings and Loan"),
                ("03", "Bar/Nightclub"),
                ("04", "Church/Synagogue/Temple/Mosque"),
                ("05", "Commercial/Office Building"),
                ("06", "Construction Site"),
                ("07", "Convenience Store"),
                ("08", "Department/Discount Store"),
                ("09", "Drug Store/Doctor's Office/Hospital"),
                ("10", "Field/Woods"),
                ("11", "Government/Public Building"),
                ("12", "Grocery/Supermarket"),
                ("13", "Highway/Road/Alley/Street/Sidewalk"),
                ("14", "Hotel/Motel/Etc."),
                ("15", "Jail/Prison/Penitentiary/Corrections Facility"),
                ("16", "Lake/Waterway/Beach"),
                ("17", "Liquor Store"),
                ("18", "Parking/Drop Lot/Garage"),
                ("19", "Rental Storage Facility"),
                ("20", "Residence/Home"),
                ("21", "Restaurant"),
                ("23", "Service/Gas Station"),
                ("24", "Specialty Store"),
                ("25", "Other/Unknown"),
                ("37", "Abandoned/Condemned Structure"),
                ("38", "Amusement Park"),
                ("39", "Arena/Stadium/Fairgrounds/Coliseum"),
                ("40", "ATM Separate from Bank"),
                ("41", "Auto Dealership New/Used"),
                ("42", "Camp/Campground"),
                ("44", "Daycare Facility"),
                ("45", "Dock/Wharf/Freight/Modal Terminal"),
                ("46", "Farm Facility"),
                ("47", "Gambling Facility/Casino/Race Track"),
                ("48", "Industrial Site"),
                ("49", "Military Installation"),
                ("50", "Park/Playground"),
                ("51", "Rest Area"),
                ("52", "School-College/University"),
                ("53", "School-Elementary/Secondary"),
                ("54", "Shelter-Mission/Homeless"),
                ("55", "Shopping Mall"),
                ("56", "Tribal Lands"),
                ("57", "Community Center"),
                ("58", "Cyberspace"),
            ],
            PicklistTypes.CoordinateSource =>
            [
                ("Geocoder", "Geocoder"),
                ("Gps",      "GPS"),
                ("Manual",   "Manual pin"),
            ],
            // Kinds of hazard note on a place (roadmap 1.12, D17). A place's notes are listed in this order, the most dangerous first.
            PicklistTypes.PremiseHazard =>
            [
                ("OfficerSafety", "Officer safety"),
                ("Weapons",       "Weapons history"),
                ("Dog",           "Dog"),
                ("Hazmat",        "Hazardous materials"),
                ("Medical",       "Medical"),
                ("AccessCode",    "Access or gate code"),
                ("Other",         "Other"),
            ],

            // ── Master Vehicle Index ────────────────────────────────────────────
            // NCIC VCO. The skill lists MUL or COL for multicolored and says to confirm it in
            // the Code Manual; MUL is the code NCIC also uses for multicolored eyes.
            PicklistTypes.VehicleColor =>
            [
                ("AME", "Amethyst"),
                ("BGE", "Beige"),
                ("BLK", "Black"),
                ("BLU", "Blue"),
                ("BRO", "Brown"),
                ("BRZ", "Bronze"),
                ("CAM", "Camouflage"),
                ("COM", "Chrome or stainless steel"),
                ("CPR", "Copper"),
                ("CRM", "Cream or ivory"),
                ("DBL", "Blue, dark"),
                ("DGR", "Green, dark"),
                ("GLD", "Gold"),
                ("GRN", "Green"),
                ("GRY", "Gray"),
                ("LAV", "Lavender"),
                ("LBL", "Blue, light"),
                ("LGR", "Green, light"),
                ("MAR", "Maroon or burgundy"),
                ("MVE", "Mauve"),
                ("MUL", "Multicolored"),
                ("ONG", "Orange"),
                ("PNK", "Pink"),
                ("PLE", "Purple"),
                ("RED", "Red"),
                ("SIL", "Silver or aluminum"),
                ("TAN", "Tan"),
                ("TEA", "Teal"),
                ("TPE", "Taupe"),
                ("TRQ", "Turquoise"),
                ("WHI", "White"),
                ("YEL", "Yellow"),
            ],
            PicklistTypes.VehicleType =>
            [
                ("Automobile",            "Automobile"),
                ("Truck",                 "Truck"),
                ("Motorcycle",            "Motorcycle"),
                ("Trailer",               "Trailer"),
                ("RecreationalVehicle",   "Recreational Vehicle"),
                ("Bus",                   "Bus"),
                ("ConstructionEquipment", "Construction Equipment"),
                ("FarmEquipment",         "Farm Equipment"),
                ("Aircraft",              "Aircraft"),
                ("Boat",                  "Boat"),
                ("Other",                 "Other"),
            ],
            PicklistTypes.VehicleStatus =>
            [
                ("Stolen",    "Stolen"),
                ("Recovered", "Recovered"),
                ("Towed",     "Towed"),
                ("Impounded", "Impounded"),
                ("Evidence",  "Evidence"),
                ("Released",  "Released"),
            ],
            // The fixed VehiclePersonRoles (roadmap 1.9, D5): this list only labels them. A driver or passenger is one
            // report's fact, so neither is a role here; an agency that already holds those items keeps them, unused.
            PicklistTypes.VehiclePersonRole =>
            [
                ("RegisteredOwner", "Registered Owner"),
                ("Lienholder",      "Lienholder"),
                ("Lessee",          "Lessee"),
                ("KnownUser",       "Known User"),
            ],

            // ── Master Property Index ───────────────────────────────────────────
            // NIBRS DE 15 Property Description. The source list has no 40, 50-58, 60-63 or 81-87.
            PicklistTypes.PropertyDescription =>
            [
                ("01", "Aircraft"),
                ("02", "Alcohol"),
                ("03", "Automobiles"),
                ("04", "Bicycles"),
                ("05", "Buses"),
                ("06", "Clothes/Furs"),
                ("07", "Computer Hardware/Software"),
                ("08", "Consumable Goods"),
                ("09", "Credit/Debit Cards"),
                ("10", "Drugs/Narcotics"),
                ("11", "Drug/Narcotic Equipment"),
                ("12", "Farm Equipment"),
                ("13", "Firearms"),
                ("14", "Gambling Equipment"),
                ("15", "Heavy Construction/Industrial Equipment"),
                ("16", "Household Goods"),
                ("17", "Jewelry/Precious Metals/Gems"),
                ("18", "Livestock"),
                ("19", "Merchandise"),
                ("20", "Money"),
                ("21", "Negotiable Instruments"),
                ("22", "Nonnegotiable Instruments"),
                ("23", "Office-type Equipment"),
                ("24", "Other Motor Vehicles"),
                ("25", "Purses/Handbags/Wallets"),
                ("26", "Radios/TVs/VCRs/DVD Players"),
                ("27", "Recordings-Audio/Visual"),
                ("28", "Recreational Vehicles"),
                ("29", "Structures-Single Occupancy Dwellings"),
                ("30", "Structures-Other Dwellings"),
                ("31", "Structures-Other Commercial/Business"),
                ("32", "Structures-Industrial/Manufacturing"),
                ("33", "Structures-Public/Community"),
                ("34", "Structures-Storage"),
                ("35", "Structures-Other"),
                ("36", "Tools"),
                ("37", "Trucks"),
                ("38", "Vehicle Parts/Accessories"),
                ("39", "Watercraft"),
                ("41", "Aircraft Parts/Accessories"),
                ("42", "Artistic Supplies/Accessories"),
                ("43", "Building Materials"),
                ("44", "Camping/Hunting/Fishing Equipment/Supplies"),
                ("45", "Chemicals"),
                ("46", "Collections/Collectibles"),
                ("47", "Crops"),
                ("48", "Documents/Personal or Business"),
                ("49", "Explosives"),
                ("59", "Firearm Accessories"),
                ("64", "Fuel"),
                ("65", "Identity Documents"),
                ("66", "Identity-Intangible"),
                ("67", "Law Enforcement Equipment"),
                ("68", "Lawn/Yard/Garden Equipment"),
                ("69", "Logging Equipment"),
                ("70", "Medical/Medical Lab Equipment"),
                ("71", "Metals, Non-Precious"),
                ("72", "Musical Instruments"),
                ("73", "Pets"),
                ("74", "Photographic/Optical Equipment"),
                ("75", "Portable Electronic Communications"),
                ("76", "Recreational/Sports Equipment"),
                ("77", "Other"),
                ("78", "Trailers"),
                ("79", "Watercraft Equipment/Parts/Accessories"),
                ("80", "Weapons-Other"),
                ("88", "Pending Inventory"),
            ],
            // NIBRS DE 14 Type Property Loss/Etc.
            PicklistTypes.PropertyLossType =>
            [
                ("1", "None"),
                ("2", "Burned"),
                ("3", "Counterfeited/Forged"),
                ("4", "Destroyed/Damaged/Vandalized"),
                ("5", "Recovered"),
                ("6", "Seized"),
                ("7", "Stolen/Etc."),
                ("8", "Unknown"),
            ],
            // NIBRS DE 20 Suspected Drug Type.
            PicklistTypes.DrugType =>
            [
                ("A", "Crack Cocaine"),
                ("B", "Cocaine (all forms except Crack)"),
                ("C", "Hashish"),
                ("D", "Heroin"),
                ("E", "Marijuana"),
                ("F", "Morphine"),
                ("G", "Opium"),
                ("H", "Other Narcotics: Codeine; Demerol; Dihydromorphinone or Dilaudid; Hydrocodone or Percodan; Methadone; Pentazocine; Propoxyphene or Darvon; etc."),
                ("I", "LSD"),
                ("J", "PCP"),
                ("K", "Other Hallucinogens: BMDA or White Acid; DMT; MDA; MDMA; Mescaline or Peyote; Psilocybin; STP; Spice; Dronabinol or Marinol; etc."),
                ("L", "Amphetamines/Methamphetamines (includes Methcathinone)"),
                ("M", "Other Stimulants: Adipex, Fastine, and Ionamin (Derivatives of Phentermine); Benzedrine; Didrex; Khat; Bath Salts; Methylphenidate or Ritalin; Phenmetrazine or Preludin; Tenuate; etc."),
                ("N", "Barbiturates"),
                ("O", "Other Depressants: Glutethimide or Doriden, Methaqualone or Quaalude, or Talwin; etc."),
                ("P", "Other Drugs: Antidepressants (Elavil, Triavil, Tofranil, etc.); Aromatic Hydrocarbons; Tranquilizers (Chlordiazepoxide or Librium, Diazepam or Valium, etc.); Steroids; etc."),
                ("U", "Unknown Type Drug"),
                ("X", "Over 3 Drug Types"),
            ],
            // NIBRS DE 22 Type Drug Measurement.
            PicklistTypes.DrugMeasurement =>
            [
                ("GM", "Gram"),
                ("KG", "Kilogram"),
                ("LB", "Pound"),
                ("OZ", "Ounce"),
                ("FO", "Fluid Ounce"),
                ("GL", "Gallon"),
                ("LT", "Liter"),
                ("ML", "Milliliter"),
                ("DU", "Dosage Units/Items"),
                ("NP", "Number of Plants"),
                ("XX", "Not Reported"),
            ],

            // The retired OrganizationType and OrganizationInvolvementRole lists (roadmap 1.13, D4) have no defaults, so no
            // agency is seeded with them.

            // VehicleMake, VehicleStyle, PlateType, ScarMarkTattooType, ScarMarkTattooLocation,
            // GunType, GunMake and ArticleType: the skill gives only samples of these NCIC
            // tables, so there are no system defaults. Load them from the NCIC Code Manual.
            _ => ProtectionOrderDefaults(picklistType, state: null)
        };
}
