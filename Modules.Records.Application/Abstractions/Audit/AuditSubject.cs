using Modules.Records.Domain.Common;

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

    /// <summary>
    /// A role assigned to somebody for dates (roadmap 1.3R PR 5b), by its id: what a request on the assignment alone is about, which is
    /// all that the row of a refused one can say. What changed is in the account's own rows.
    /// </summary>
    public const string RoleAssignment = "RoleAssignment";

    /// <summary>
    /// A state or national lookup (roadmap 1G.1, D17): its id and kind, never what was asked. Left out of the audit log for a reader without <c>lookup.audit</c> (D34).
    /// </summary>
    public const string Lookup = "Lookup";

    /// <summary>A person's record as an operator of the state's system (roadmap 1G.1, D7).</summary>
    public const string LookupOperator = "LookupOperator";

    /// <summary>An item in the property index (roadmap 1.10).</summary>
    public const string PropertyItem = "PropertyItem";

    /// <summary>A vehicle in the vehicle index (roadmap 1.9).</summary>
    public const string Vehicle = "Vehicle";

    /// <summary>A prosecutor filing of a case (its packet, disclosures and filing), by its id.</summary>
    public const string CaseFiling = "CaseFiling";

    /// <summary>
    /// A task on a case, by its id: what a command on the task alone is about (roadmap 1.4, #500). Its change rows are typed
    /// <see cref="Case"/> with the task's id and its incident in their payload; an access row carries only what the request
    /// sent, the task's id, so it names a task, which <c>AuditRecordStamp</c> resolves to the task's incident (a row typed
    /// <see cref="Case"/> is read as a case's id).
    /// </summary>
    public const string CaseTask = "CaseTask";

    /// <summary>An entry in a case's activity log, by its id, as <see cref="CaseTask"/> names a task.</summary>
    public const string CaseActivity = "CaseActivity";

    /// <summary>A merge of two names, by its id, which an unmerge reverses.</summary>
    public const string NameMerge = "NameMerge";

    /// <summary>A possible duplicate pair on the name index's review queue, by its id (1.25 PR 12c).</summary>
    public const string NameDuplicate = "NameDuplicate";

    /// <summary>
    /// Details for an existing name held for review instead of saved, by its id (roadmap 1.4, #500). Its change rows are typed
    /// <see cref="Name"/> with the proposal's id; an access row carries only what the request sent, so it names a proposal,
    /// never a name looked up from it.
    /// </summary>
    public const string NameProposedUpdate = "NameProposedUpdate";

    /// <summary>A protection order (roadmap 1.18), by its id or record number.</summary>
    public const string ProtectionOrder = "ProtectionOrder";

    /// <summary>A warrant (roadmap 1.16), by its id or record number.</summary>
    public const string Warrant = "Warrant";

    /// <summary>A field contact (roadmap 1.17), by its id or record number: the record type its change rows carry.</summary>
    public const string FieldContact = RestrictableRecordTypes.FieldContact;

    /// <summary>A disposal of expired field contacts (roadmap 1.17, D20), by its id: the record type its change rows carry.</summary>
    public const string FieldContactDisposal = "FieldContactDisposal";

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

    /// <summary>A custom report saved by a user (roadmap 1.28), by its id: the record type its change rows carry.</summary>
    public const string SavedReport = "SavedReport";

    /// <summary>A saved group of codes a custom report filters on (roadmap 1.28), by its id: the record type its change rows carry.</summary>
    public const string ReportCodeGroup = "ReportCodeGroup";

    /// <summary>A month's NIBRS submission (roadmap 1.15), by its id: the record type its change rows carry.</summary>
    public const string NibrsSubmission = "NibrsSubmission";

    /// <summary>An evidence item (roadmap 1.11), by its id: the record type its change rows carry.</summary>
    public const string EvidenceItem = "EvidenceItem";

    /// <summary>An evidence storage location (roadmap 1.11, D10), by its id: the record type its change rows carry.</summary>
    public const string EvidenceLocation = "EvidenceLocation";

    /// <summary>An inventory or audit of the agency's evidence (roadmap 1.11, D19), by its id: the record type its change rows carry.</summary>
    public const string EvidenceInventory = "EvidenceInventory";

    /// <summary>
    /// A recording in another system that an incident names (roadmap 1.11, D22), by its id: the record type its change rows carry,
    /// with the incident in their payload. A request names the incident.
    /// </summary>
    public const string DigitalEvidenceReference = "DigitalEvidenceReference";

    /// <summary>
    /// A hold someone placed on evidence, or the release of a hold (roadmap 1.11, D11), by its id: the record type their change rows
    /// carry, with the item or the report in their payload.
    /// </summary>
    public const string EvidenceHold = "EvidenceHold";

    /// <summary>A request to dispose of evidence, or to keep it (roadmap 1.11, D14), by its id.</summary>
    public const string EvidenceDisposition = "EvidenceDisposition";

    /// <summary>
    /// A file on a record (roadmap 1.8, D21), by its id: what a request on the attachment alone is about, and the record type
    /// its change rows carry. <c>AuditRecordStamp</c> and the audit viewer resolve it to the record it is on (D34), a case's to
    /// the case's incident.
    /// </summary>
    public const string Attachment = "Attachment";

    /// <summary>A call for service from dispatch (roadmap 1G.0, D11), by its id.</summary>
    public const string CallForService = "CallForService";

    /// <summary>
    /// One agency's hazard note on a place (roadmap 1.12, D17), by its id: the record type its change rows carry, with the location in their
    /// payload. A request names the location, so this is not in <see cref="All"/>.
    /// </summary>
    public const string PremiseNote = "PremiseNote";

    /// <summary>An entry of the audit trail itself: what a <see cref="IntegrityActions.Redaction"/> row is about.</summary>
    public const string AuditEntry = "AuditEntry";

    /// <summary>
    /// What a list's or an export's row says beside the records it names (roadmap 1.20): a court had sealed this record, or the one that a record
    /// on the list is a part of, when the list was read (<see cref="ReadModels.AuditLogReadModel.MarkSealed"/>). A mark for the audit viewer and
    /// no record of its own, so it is not in <see cref="All"/>: no request names one, and nothing is found by it.
    /// </summary>
    public const string SealedRecord = "SealedRecord";

    /// <summary>A suggestion an outside system's message made (roadmap 1G.0, D14), by its id.</summary>
    public const string InterfaceSuggestion = "InterfaceSuggestion";

    /// <summary>A message received from an outside system (roadmap 1G.0, D8), by its id.</summary>
    public const string InterfaceMessage = "InterfaceMessage";

    /// <summary>An item of an agency's picklist, by its id: the record type its change rows carry, "Picklist" (1.25 PR 14).</summary>
    public const string PicklistItem = "Picklist";

    /// <summary>A pair of the jurisdiction's nickname table, by its id: the record type its change rows carry, "Nickname" (1.25 PR 14).</summary>
    public const string NameNickname = "Nickname";

    /// <summary>A line of an agency's list for finding a charge, by its id: a shorthand, or a charge moved up (post-MVP item 11).</summary>
    public const string ChargeSearchEntry = "ChargeSearchEntry";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Incident, Arrest, Citation, Name, Location, Narrative, Case, Mugshot, Involvement, Charge, User, Role, RoleAssignment,
        CaseFiling, CaseTask, CaseActivity, NameMerge, NameDuplicate, NameProposedUpdate, PropertyItem, Vehicle, ProtectionOrder, Warrant, FieldContact,
        FieldContactDisposal,
        Agency, Jurisdiction, ReleaseRequest, ReleaseCopy, VictimPseudonym, CourtOrder, PublicOutput, SavedReport, ReportCodeGroup,
        NibrsSubmission, EvidenceItem, EvidenceLocation, EvidenceInventory, DigitalEvidenceReference, EvidenceHold, EvidenceDisposition, PicklistItem, NameNickname, Attachment,
        CallForService, InterfaceSuggestion, InterfaceMessage, ChargeSearchEntry, Lookup, LookupOperator,
    };

    /// <summary>
    /// The most records <see cref="ByIds(string, IEnumerable{Guid}?)"/> or <see cref="ByNumbers"/> names from one list a
    /// request carries: the request, not the database, says how many, so a refused one cannot make its row list more of them
    /// than a page of a list does.
    /// </summary>
    public const int MaxNamedByRequest = Common.Paging.ListPaging.MaxPageSize;

    /// <summary>
    /// The records a request names by id, in the order given, each one it left empty (<see cref="Guid.Empty"/> or absent)
    /// skipped: a command that makes a new record under existing ones names those (roadmap 1.4, #500). Only what the request
    /// carries, never a record looked up, so a refused command's row says no more than a refused view's.
    /// </summary>
    public static IEnumerable<AuditSubject> ByIds(params (string RecordType, Guid? Id)[] records) =>
        records.Where(r => r.Id is { } id && id != Guid.Empty).Select(r => AuditSubject.ById(r.RecordType, r.Id!.Value)).Distinct();

    /// <summary>Each of <paramref name="ids"/> as a record of <paramref name="recordType"/>, empty ones skipped, at most <see cref="MaxNamedByRequest"/>.</summary>
    public static IEnumerable<AuditSubject> ByIds(string recordType, IEnumerable<Guid>? ids) =>
        (ids ?? []).Where(id => id != Guid.Empty).Distinct().Take(MaxNamedByRequest).Select(id => AuditSubject.ById(recordType, id));

    /// <summary>
    /// Each of <paramref name="numbers"/> as a record of <paramref name="recordType"/> by its number, those below 1 skipped (no
    /// record has one: the request's own mistake, answered by validation), at most <see cref="MaxNamedByRequest"/>.
    /// </summary>
    public static IEnumerable<AuditSubject> ByNumbers(string recordType, IEnumerable<long>? numbers) =>
        (numbers ?? []).Where(n => n > 0).Distinct().Take(MaxNamedByRequest).Select(n => AuditSubject.ByNumber(recordType, n));

    /// <summary>
    /// The audit record type for an owner or index type a request carries as text ("Incident", "Name", ...), or
    /// <c>Unknown</c> when it names none of them; the row still holds the record's id.
    /// </summary>
    public static string FromOwnerType(string? ownerType)
    {
        if (string.IsNullOrWhiteSpace(ownerType))
            return "Unknown";

        // The owner type of a property item on a report or an attachment is "Property"; its audit type is PropertyItem (roadmap
        // 1.8, D21), so a refused request about one names it.
        if (string.Equals(ownerType.Trim(), "Property", StringComparison.OrdinalIgnoreCase))
            return PropertyItem;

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

    /// <summary>Whether the row says how many it named. False where the response names none on purpose and "0 results" would be untrue.</summary>
    bool SaysHowMany() => true;
}

/// <summary>Implemented by an item a search or list returns, so the records a search returned are recorded (D12).</summary>
public interface IAuditSubject
{
    AuditSubject GetAuditSubject();
}
