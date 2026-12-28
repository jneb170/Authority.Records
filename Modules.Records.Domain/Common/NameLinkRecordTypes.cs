namespace Modules.Records.Domain.Common;

/// <summary>
/// The kinds of record that point at a Master Name Index entry and can be moved to another name
/// by a relink (one record) or a merge (all of them).
/// </summary>
public static class NameLinkRecordTypes
{
    /// <summary>The arrested person on an arrest.</summary>
    public const string Arrest = "Arrest";

    /// <summary>The defendant on a citation.</summary>
    public const string Citation = "Citation";

    /// <summary>The defendant on a prosecutor filing.</summary>
    public const string CaseFiling = "CaseFiling";

    /// <summary>A person or business involved in a report in a role (victim, witness ...).</summary>
    public const string Involvement = "Involvement";

    /// <summary>A NIBRS victim segment on an incident.</summary>
    public const string IncidentVictim = "IncidentVictim";

    /// <summary>A NIBRS offender segment on an incident.</summary>
    public const string IncidentOffender = "IncidentOffender";

    /// <summary>The owner a report records for a property item (roadmap 1.10, D11).</summary>
    public const string PropertyOwner = "PropertyOwner";

    /// <summary>The driver a report records for a vehicle on it (roadmap 1.9, D12).</summary>
    public const string VehicleDriver = "VehicleDriver";

    /// <summary>The owner a report records for a vehicle on it (roadmap 1.9, D12).</summary>
    public const string VehicleOwner = "VehicleOwner";

    /// <summary>A photo of the name. Moved by a merge only.</summary>
    public const string Mugshot = "Mugshot";

    /// <summary>A name's employer row naming a business in the index. Moved by a merge only.</summary>
    public const string Employer = "Employer";

    /// <summary>An organization's contact row naming a person or organization in the index (roadmap 1.13, D14). Moved by a merge only.</summary>
    public const string OrganizationContact = "OrganizationContact";

    /// <summary>A party (restrained or protected) on a protection order (roadmap 1.18).</summary>
    public const string ProtectionOrderParty = "ProtectionOrderParty";

    /// <summary>The wanted person on a warrant (roadmap 1.16).</summary>
    public const string WarrantSubject = "WarrantSubject";

    /// <summary>A person on a field contact (roadmap 1.17, D23).</summary>
    public const string FieldContactPerson = "FieldContactPerson";

    /// <summary>Whom evidence goes back to on a disposition request (roadmap 1.11, D17).</summary>
    public const string EvidenceRecipient = "EvidenceRecipient";

    /// <summary>The records a reviewer can relink one at a time.</summary>
    public static readonly IReadOnlyList<string> Relinkable =
        [Arrest, Citation, CaseFiling, Involvement, IncidentVictim, IncidentOffender, PropertyOwner, VehicleDriver, VehicleOwner, ProtectionOrderParty,
         WarrantSubject, FieldContactPerson, EvidenceRecipient];

    public static bool IsRelinkable(string? recordType) => recordType is not null && Relinkable.Contains(recordType);

    public static string Describe(string recordType) => recordType switch
    {
        Arrest => "arrest",
        Citation => "citation",
        CaseFiling => "prosecutor filing",
        Involvement => "report involvement",
        PropertyOwner => "property owner on a report",
        VehicleDriver => "vehicle driver on a report",
        VehicleOwner => "vehicle owner on a report",
        IncidentVictim => "NIBRS victim",
        IncidentOffender => "NIBRS offender",
        Mugshot => "photo",
        Employer => "employer entry",
        OrganizationContact => "organization contact entry",
        _ => "record"
    };
}
