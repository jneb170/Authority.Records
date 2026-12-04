namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// A record an audit row is about: its type (one of <see cref="AuditSubjects"/>) and its id, its record number, or both.
/// Record numbers are unique per type, so either identifies the record (roadmap 1.4, D17).
/// </summary>
public readonly record struct AuditSubject(string RecordType, Guid? RecordId, long? RecordNumber)
{
    public static AuditSubject ById(string recordType, Guid id) => new(recordType, id, null);

    public static AuditSubject ByNumber(string recordType, long recordNumber) => new(recordType, null, recordNumber);
}

/// <summary>A record type the audit trail names, matching the <c>RecordType</c> the change rows already use.</summary>
public static class AuditSubjects
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string Name = "Name";
    public const string Location = "Location";
    public const string Narrative = "Narrative";
    public const string Case = "Case";
    public const string Mugshot = "Mugshot";
    public const string Involvement = "Involvement";
    public const string Charge = "Charge";
    public const string User = "User";
    public const string Role = "Role";

    /// <summary>An item in the property index (roadmap 1.10).</summary>
    public const string PropertyItem = "PropertyItem";

    /// <summary>A vehicle in the vehicle index (roadmap 1.9).</summary>
    public const string Vehicle = "Vehicle";

    /// <summary>A prosecutor filing of a case (its packet, disclosures and filing), by its id.</summary>
    public const string CaseFiling = "CaseFiling";

    /// <summary>A merge of two names, by its id, which an unmerge reverses.</summary>
    public const string NameMerge = "NameMerge";

    /// <summary>A possible duplicate pair on the name index's review queue, by its id (1.25 PR 12c).</summary>
    public const string NameDuplicate = "NameDuplicate";

    /// <summary>A protection order (roadmap 1.18), by its id or record number.</summary>
    public const string ProtectionOrder = "ProtectionOrder";

    /// <summary>A warrant (roadmap 1.16), by its id or record number.</summary>
    public const string Warrant = "Warrant";

    /// <summary>An agency, by its id: what an administration call on agencies is about.</summary>
    public const string Agency = "Agency";

    /// <summary>A jurisdiction, by its id: what an administration call on jurisdictions is about.</summary>
    public const string Jurisdiction = "Jurisdiction";

    /// <summary>A public information request (roadmap 1.19), by its id.</summary>
    public const string ReleaseRequest = "ReleaseRequest";

    /// <summary>A release copy of a record under a request (roadmap 1.19), by its id.</summary>
    public const string ReleaseCopy = "ReleaseCopy";

    /// <summary>A victim pseudonym (roadmap 1.19, CCP ch. 58), by its id.</summary>
    public const string VictimPseudonym = "VictimPseudonym";

    /// <summary>A court order about the agency's records (roadmap 1.20 and 3.3), by its id.</summary>
    public const string CourtOrder = "CourtOrder";

    /// <summary>A media blotter or a public statistics table prepared or issued for the public (roadmap 1.21, D40), by its id.</summary>
    public const string PublicOutput = "PublicOutput";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Incident, Arrest, Citation, Name, Location, Narrative, Case, Mugshot, Involvement, Charge, User, Role,
        CaseFiling, NameMerge, NameDuplicate, PropertyItem, Vehicle, ProtectionOrder, Warrant, Agency, Jurisdiction, ReleaseRequest, ReleaseCopy,
        VictimPseudonym, CourtOrder, PublicOutput,
    };

    /// <summary>
    /// The audit record type for an owner or index type a request carries as text ("Incident", "Name", ...), or
    /// <c>Unknown</c> when it names none of them; the row still holds the record's id.
    /// </summary>
    public static string FromOwnerType(string? ownerType)
    {
        if (string.IsNullOrWhiteSpace(ownerType))
            return "Unknown";

        foreach (var known in All)
        {
            if (string.Equals(known, ownerType.Trim(), StringComparison.OrdinalIgnoreCase))
                return known;
        }

        // Never the caller's text: it would reach the row's record type and message ("Incident 10023").
        return "Unknown";
    }
}

/// <summary>
/// Implemented by a request whose record type is in its data (<c>GetNarrativesByOwnerQuery(OwnerType, OwnerId)</c>), or
/// that is about several records. A method, not a property, so it is never serialized into criteria or a response.
/// </summary>
public interface IAuditSubjectSource
{
    IEnumerable<AuditSubject> GetAuditSubjects();
}

/// <summary>Implemented by a response that names the records it returned or exported.</summary>
public interface IAuditSubjects
{
    IEnumerable<AuditSubject> GetAuditSubjects();
}

/// <summary>Implemented by an item a search or list returns, so the records a search returned are recorded (D12).</summary>
public interface IAuditSubject
{
    AuditSubject GetAuditSubject();
}
