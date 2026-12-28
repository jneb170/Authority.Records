using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the evidence custody picklists (roadmap 1.11, <c>Documents/specs/1.11-evidence-custody.md</c>, its picklists
/// table). The same in every state. The categories' values are <see cref="EvidenceCategories"/>, which the default of
/// <see cref="ConfigurationKeys.EvidenceCategoryClasses"/> maps to retention classes.
/// </summary>
public static partial class PicklistDefaults
{
    private static IReadOnlyList<(string Value, string Label)> EvidenceDefaults(string picklistType) =>
        picklistType switch
        {
            PicklistTypes.EvidenceCategory =>
            [
                (EvidenceCategories.GeneralEvidence,    "General evidence"),
                (EvidenceCategories.Ammunition,         "Ammunition"),
                (EvidenceCategories.Clothing,           "Clothing"),
                (EvidenceCategories.Documents,          "Documents"),
                (EvidenceCategories.Electronics,        "Electronics"),
                (EvidenceCategories.Jewelry,            "Jewelry"),
                (EvidenceCategories.Vehicle,            "Vehicle"),
                (EvidenceCategories.Firearm,            "Firearm"),
                (EvidenceCategories.KnifeOrOtherWeapon, "Knife or other weapon"),
                (EvidenceCategories.ProhibitedItem,     "Prohibited item"),
                (EvidenceCategories.Drugs,              "Drugs"),
                (EvidenceCategories.DrugParaphernalia,  "Drug paraphernalia"),
                (EvidenceCategories.Currency,           "Currency"),
                (EvidenceCategories.BiologicalSample,   "Biological sample (DNA)"),
                (EvidenceCategories.BloodOrUrineKit,    "Blood or urine kit"),
                (EvidenceCategories.SexualAssaultKit,   "Sexual assault kit"),
                (EvidenceCategories.DigitalMedia,       "Digital media"),
            ],
            PicklistTypes.EvidencePackaging =>
            [
                ("PaperBag",              "Paper bag"),
                ("PlasticBag",            "Plastic bag"),
                ("Envelope",              "Envelope"),
                ("Box",                   "Box"),
                ("TamperEvidentBag",      "Tamper-evident bag"),
                ("GunBox",                "Gun box"),
                ("SharpsTube",            "Sharps tube"),
                ("RefrigeratedContainer", "Refrigerated container"),
                ("TaggedLooseItem",       "Tagged loose item"),
            ],
            PicklistTypes.EvidenceExternalParty =>
            [
                ("CrimeLaboratory",      "Crime laboratory"),
                ("StateCrimeLaboratory", "State crime laboratory"),
                ("Court",                "Court"),
                ("ProsecutorsOffice",    "Prosecutor's office"),
                ("OtherAgency",          "Other agency"),
                ("DispositionOfficer",   "City or county disposition officer"),
            ],
            PicklistTypes.EvidenceCheckoutPurpose =>
            [
                ("LaboratoryAnalysis",      "Laboratory analysis"),
                ("Court",                   "Court"),
                ("InvestigationOrInterview", "Investigation or interview"),
                ("ProsecutorReview",        "Prosecutor review"),
                ("Photography",             "Photography"),
            ],
            PicklistTypes.EvidenceDestructionMethod =>
            [
                ("Incineration",        "Incineration"),
                ("Shredding",           "Shredding"),
                ("Smelting",            "Smelting"),
                ("ChemicalDestruction", "Chemical destruction"),
                ("Other",               "Other"),
            ],
            PicklistTypes.DigitalEvidenceSystem =>
            [
                ("BodyWornCamera",  "Body-worn camera"),
                ("InCarVideo",      "In-car video"),
                ("InterviewRoom",   "Interview room"),
                ("PhoneExtraction", "Phone extraction"),
                ("Photographs",     "Photographs"),
            ],
            PicklistTypes.DigitalEvidenceCategory =>
            [
                ("Arrest",          "Arrest"),
                ("TrafficStop",     "Traffic stop"),
                ("ImpairedDriving", "Impaired driving"),
                ("UseOfForce",      "Use of force"),
                ("Pursuit",         "Pursuit"),
                ("Interview",       "Interview or statement"),
                ("CrimeScene",      "Crime scene"),
                ("Search",          "Search or warrant service"),
                ("Crash",           "Crash"),
                ("CallForService",  "Other call for service"),
                ("Other",           "Other"),
            ],
            _ => AttachmentDefaults(picklistType)
        };
}
