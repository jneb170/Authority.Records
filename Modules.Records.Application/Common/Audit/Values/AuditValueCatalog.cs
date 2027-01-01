using System.Collections.Frozen;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Common.Audit.Values;

/// <summary>How the audit log treats the values of one kind of row when it is saved (the 1.4 specification, "Old and new values").</summary>
public enum AuditValueClass
{
    /// <summary>A record: its changes are kept, old and new. What was first entered is not repeated, the first change of a field keeps it as the old value.</summary>
    Record,

    /// <summary>A part of a record, or a link between two: its changes, and what was added and removed, too.</summary>
    Part,

    /// <summary>What an agency or the region set up: as a record, but about nobody.</summary>
    Setting,

    /// <summary>No value is kept, for the reason given.</summary>
    Left,
}

/// <param name="Class">How its values are treated.</param>
/// <param name="Owners">
/// Of a part, the records it belongs to: <c>Name:NameId</c> is the name in its <c>NameId</c>, and <c>Owner</c> the record in its <c>OwnerType</c> and
/// <c>OwnerId</c>. Whoever reads the values must be able to open every one of them.
/// </param>
/// <param name="Permission">A permission the reader of the values needs besides.</param>
/// <param name="Why">Of what is left, why.</param>
public sealed record AuditValueRule(AuditValueClass Class, IReadOnlyList<string> Owners, string? Permission = null, string? Why = null);

/// <summary>
/// Which kinds of row the audit log keeps the old and new values of, and which it does not and why. An owned part (an incident's offense) goes with what
/// owns it. A new entity is on no list, and <c>AuditValueCoverageTests</c> fails until somebody puts it on one.
/// </summary>
public static class AuditValueCatalog
{
    private const string Contents = "The content of a file. Its record says that it was made, and by whom.";
    private const string Personal = "One user's own list or setting, about no record.";
    private const string Derived = "Worked out by the software from records whose own changes are kept.";
    private const string SaidAlready = "Its own entry already says the old and the new value.";
    private const string OfAnOrder = "The words of a court order must not outlive it, and its own entries say what was done.";
    private const string OfAMessage = "What an outside system sent or was sent is kept with the message until its content is cleared, and an entry would outlive that.";
    private const string Engine = "The interface engine's own bookkeeping.";
    private const string WhoMayOpen = "Its own entry says who may open the record, by rules of its own.";
    private const string Numbered = "Each numbered version is kept and one that is live is never edited, so the versions say what a change was from and to.";
    private const string WrittenOnce = "Written once and never changed.";
    private const string OfALookup = "A lookup is a log of its own, which no person edits; what was asked is kept encrypted, and its own entry says that somebody asked.";

    private static AuditValueRule Record(string? permission = null) => new(AuditValueClass.Record, [], permission);

    private static AuditValueRule PartOf(params string[] owners) => new(AuditValueClass.Part, owners);

    private static AuditValueRule PartNeeding(string permission, params string[] owners) => new(AuditValueClass.Part, owners, permission);

    private static AuditValueRule Setting(string? permission = null) => new(AuditValueClass.Setting, [], permission);

    private static AuditValueRule Left(string why) => new(AuditValueClass.Left, [], Why: why);

    /// <summary>The kinds of row, but for the owned parts.</summary>
    public static readonly FrozenDictionary<Type, AuditValueRule> Rules = new Dictionary<Type, AuditValueRule>
    {
        // ---- Reports and what hangs on them ----
        [typeof(Incident)] = Record(),
        // Which charges a record has is read with charge.read on each of the three.
        [typeof(IncidentChargeLink)] = PartNeeding(Permissions.ChargeRead, "Incident:IncidentId"),
        [typeof(IncidentFamilyViolence)] = PartOf("Incident:IncidentId"),
        [typeof(IncidentRecordsCheck)] = PartOf("Incident:IncidentId"),
        [typeof(IncidentArrestLink)] = PartOf("Incident:IncidentId", "Arrest:ArrestId"),
        [typeof(IncidentCitationLink)] = PartOf("Incident:IncidentId", "Citation:CitationId"),
        [typeof(Arrest)] = Record(),
        [typeof(ArrestAffidavit)] = PartOf("Arrest:ArrestId"),
        [typeof(ArrestChargeLink)] = PartNeeding(Permissions.ChargeRead, "Arrest:ArrestId"),
        [typeof(ArrestCustody)] = PartOf("Arrest:ArrestId"),
        [typeof(ArrestNameSnapshot)] = PartOf("Arrest:ArrestId"),
        [typeof(ArrestTracking)] = PartOf("Arrest:ArrestId"),
        [typeof(Citation)] = Record(),
        [typeof(CitationChargeLink)] = PartNeeding(Permissions.ChargeRead, "Citation:CitationId"),
        [typeof(CitationNameSnapshot)] = PartOf("Citation:CitationId"),
        [typeof(CitationOffenseDetails)] = PartOf("Citation:CitationId"),
        [typeof(CitationOfficerProfile)] = PartOf("Citation:CitationId"),
        [typeof(CitationTexasDetails)] = PartOf("Citation:CitationId"),
        [typeof(CitationVehicle)] = PartOf("Citation:CitationId"),
        [typeof(CitationVehicleLink)] = PartNeeding(Permissions.VehicleRead, "Citation:CitationId"),
        [typeof(FieldContact)] = Record(),
        // Why a contact is kept is for who manages the contacts' retention, as in the contact's view (1.17, D19).
        [typeof(FieldContactHold)] = PartNeeding(Permissions.FieldContactManage, "FieldContact:FieldContactId"),
        [typeof(FieldContactDisposal)] = Record(Permissions.FieldContactManage),
        [typeof(NameInvolvement)] = PartNeeding(Permissions.NameRead, "Owner"),
        [typeof(LocationInvolvement)] = PartNeeding(Permissions.LocationRead, "Owner"),
        [typeof(PropertyInvolvement)] = PartNeeding(Permissions.PropertyRead, "Owner"),
        [typeof(PropertyInvolvementDrug)] = PartNeeding(Permissions.PropertyRead, "PropertyInvolvement:PropertyInvolvementId"),
        [typeof(VehicleInvolvement)] = PartNeeding(Permissions.VehicleRead, "Owner"),
        [typeof(OfficerOfRecord)] = PartOf("Owner"),
        [typeof(Narrative)] = Record(),
        [typeof(NarrativeLink)] = PartOf("Owner"),
        [typeof(Attachment)] = PartOf("Owner"),
        [typeof(Mugshot)] = Record(),
        [typeof(MugshotLink)] = PartOf("Owner"),
        [typeof(VictimPseudonym)] = PartNeeding(Permissions.RecordsPseudonym, "Owner"),
        [typeof(DigitalEvidenceReference)] = PartOf("Incident:IncidentId"),

        // ---- Cases ----
        [typeof(Case)] = Record(),
        [typeof(CaseActivity)] = PartOf("Case:CaseId"),
        [typeof(CaseFiling)] = PartOf("Case:CaseId"),
        [typeof(CaseSolvabilityAssessment)] = PartOf("Case:CaseId"),
        [typeof(CaseTask)] = PartOf("Case:CaseId"),

        // ---- The indices ----
        [typeof(Name)] = Record(),
        [typeof(NameAdditionalDateOfBirth)] = PartOf("Name:NameId"),
        [typeof(NameAddress)] = PartOf("Name:NameId"),
        [typeof(NameAlias)] = PartOf("Name:NameId"),
        [typeof(NameDescriptorEntry)] = PartOf("Name:SubjectId"),
        [typeof(NameEmail)] = PartOf("Name:NameId"),
        [typeof(NameEmployer)] = PartOf("Name:NameId"),
        [typeof(NameIdentifier)] = PartOf("Name:NameId"),
        [typeof(NameOrganizationContact)] = PartOf("Name:NameId"),
        [typeof(NameScarMarkTattoo)] = PartOf("Name:NameId"),
        [typeof(NameProposedUpdate)] = PartOf("Name:NameId"),
        [typeof(NameMerge)] = PartOf("Name:SurvivorNameId", "Name:RetiredNameId"),
        [typeof(Location)] = Record(),
        [typeof(LocationPlaceName)] = PartOf("Location:LocationId"),
        [typeof(PremiseNote)] = PartOf("Location:LocationId"),
        [typeof(PropertyItem)] = Record(),
        [typeof(Vehicle)] = Record(),
        [typeof(VehiclePersonLink)] = PartNeeding(Permissions.NameRead, "Vehicle:VehicleId"),
        [typeof(VehiclePlate)] = PartOf("Vehicle:VehicleId"),
        [typeof(VehicleStatusEntry)] = PartOf("Vehicle:VehicleId"),

        // ---- Warrants, protection orders, evidence, releases, calls ----
        [typeof(Warrant)] = Record(),
        [typeof(ProtectionOrder)] = Record(),
        [typeof(EvidenceItem)] = Record(),
        [typeof(EvidenceHold)] = Record(Permissions.EvidenceHold),
        [typeof(EvidenceHoldRelease)] = Record(Permissions.EvidenceHold),
        [typeof(EvidenceDispositionRequest)] = Record(Permissions.EvidenceApproveDisposition),
        [typeof(EvidenceDispositionTermsVersion)] = PartOf("EvidenceDispositionRequest:EvidenceDispositionRequestId"),
        [typeof(EvidenceDispositionItem)] = PartNeeding(Permissions.EvidenceApproveDisposition, "EvidenceItem:EvidenceItemId"),
        [typeof(EvidenceDispositionDecision)] = PartNeeding(Permissions.EvidenceApproveDisposition, "EvidenceItem:EvidenceItemId"),
        [typeof(EvidenceDispositionOutcome)] = PartNeeding(Permissions.EvidenceApproveDisposition, "EvidenceItem:EvidenceItemId"),
        [typeof(EvidenceDispositionSignOff)] = PartNeeding(Permissions.EvidenceApproveDisposition, "EvidenceItem:EvidenceItemId"),
        [typeof(EvidenceInventory)] = Record(Permissions.EvidenceAudit),
        [typeof(ReleaseRequest)] = Record(),
        // A copy is of an incident: its decisions are for who may read the request and that report.
        [typeof(ReleaseCopy)] = PartNeeding(Permissions.IncidentRead, "ReleaseRequest:RequestId", "Incident:RecordId"),
        [typeof(ReleaseLetter)] = PartOf("ReleaseRequest:RequestId"),
        [typeof(ReleaseFeeStatement)] = PartOf("ReleaseRequest:RequestId"),
        [typeof(ReleasePayment)] = PartOf("ReleaseRequest:RequestId"),
        [typeof(PreparedPublicOutput)] = Record(Permissions.ReportsPublic),
        [typeof(CallIncidentLink)] = PartNeeding(Permissions.CallRead, "Incident:IncidentId"),

        // ---- What an agency or the region set up ----
        [typeof(AddedField)] = Setting(),
        [typeof(AddedFieldVersion)] = Setting(),
        [typeof(AgencyModule)] = Setting(),
        [typeof(AgencyPrintLogo)] = Setting(),
        [typeof(AgencyRole)] = Setting(),
        [typeof(AreaLayer)] = Setting(),
        [typeof(AreaLayerVersion)] = Setting(),
        [typeof(Charge)] = Setting(),
        [typeof(EvidenceStorageLocation)] = Setting(Permissions.EvidenceRead),
        [typeof(InterfaceConnection)] = Setting(Permissions.InterfaceRead),
        [typeof(InterfaceConnectionAcceptance)] = Setting(Permissions.InterfaceRead),
        [typeof(JurisdictionPicklistCopy)] = Setting(),
        // Who may ask the state and national files (1G.1, D7), for who keeps the operators.
        [typeof(LookupOperator)] = Setting(Permissions.LookupOperators),
        [typeof(NameNickname)] = Setting(),
        [typeof(NarrativeTemplate)] = Setting(),
        [typeof(OrgUnit)] = Setting(),
        [typeof(PermissionConflict)] = Setting(),
        [typeof(Personnel)] = Setting(),
        [typeof(PicklistItem)] = Setting(),
        [typeof(PicklistSetting)] = Setting(),
        [typeof(ReleaseLetterWording)] = Setting(),
        [typeof(ReportEntryType)] = Setting(),
        [typeof(Shift)] = Setting(),
        [typeof(ReportCodeGroup)] = Setting(Permissions.ReportsBuild),
        [typeof(SavedReport)] = Setting(Permissions.ReportsBuild),

        // ---- Left, and why ----
        [typeof(AgencyConfiguration)] = Left(SaidAlready),
        [typeof(AgencyRoleSetting)] = Left(SaidAlready),
        [typeof(JurisdictionSetting)] = Left(SaidAlready),
        [typeof(JurisdictionPicklist)] = Left(SaidAlready),
        [typeof(JurisdictionPicklistItem)] = Left(SaidAlready),
        [typeof(ChargeSearchEntry)] = Left(SaidAlready),
        [typeof(JurisdictionConfiguration)] = Left("It holds a map service's key, a secret. Its own entry says that it changed."),
        // Roadmap 1.29, D19: the log says who changed what with the record's own entry, and a fact is never changed.
        [typeof(IndexFact)] = Left("The store of past values itself. The record's own changes are kept field by field."),
        [typeof(IndexFactState)] = Left("One row, which the migration writes: when past values began to be kept."),
        [typeof(NameMergeEntry)] = Left("The merge's own list of what it moved, for its undo. The names' own changes are kept field by field."),
        [typeof(NameDuplicateCandidate)] = Left("Found by the software. Its own entry says who decided what."),
        [typeof(NibrsReportState)] = Left(Derived),
        [typeof(NibrsSubmission)] = Left("A month's file made of reports whose own changes are kept. Its own entries say what was done with it, by rules of their own."),
        [typeof(NibrsSubmissionResult)] = Left("What the state answered."),
        [typeof(NibrsSubmissionResponse)] = Left("What the state answered."),
        [typeof(NibrsSubmissionStoredFile)] = Left(Contents),
        [typeof(ArrestAffidavitFile)] = Left(Contents),
        [typeof(CaseFilingPacket)] = Left(Contents),
        [typeof(ReleaseCopyFile)] = Left(Contents),
        [typeof(ReleaseLetterFile)] = Left(Contents),
        [typeof(IssuedPublicOutputFile)] = Left(Contents),
        [typeof(Area)] = Left(Contents),
        [typeof(AreaAddressRange)] = Left(Contents),
        [typeof(CaseFilingExport)] = Left(WrittenOnce),
        [typeof(IssuedPublicOutput)] = Left(WrittenOnce),
        [typeof(RecordOutput)] = Left(WrittenOnce),
        [typeof(RecordOutputSubject)] = Left(WrittenOnce),
        [typeof(EvidenceCustodyEvent)] = Left("The chain of custody is only ever added to: it is its own history, with a keyed digest on each entry's row."),
        [typeof(EvidenceInventoryLine)] = Left(WrittenOnce),
        [typeof(CourtOrder)] = Left(OfAnOrder),
        [typeof(CourtOrderCopyLeft)] = Left(OfAnOrder),
        [typeof(CourtOrderPendingFile)] = Left(OfAnOrder),
        [typeof(CourtOrderStoreCount)] = Left(OfAnOrder),
        [typeof(CourtOrderTextReview)] = Left(OfAnOrder),
        [typeof(RecordRestriction)] = Left(WhoMayOpen),
        [typeof(RecordAccessGrant)] = Left(WhoMayOpen),
        [typeof(RecordAccessListEntry)] = Left(WhoMayOpen),
        [typeof(RestrictedRecord)] = Left(WhoMayOpen),
        [typeof(JuvenileOnlyNameRecord)] = Left(Derived),
        [typeof(ArrestContributor)] = Left(Derived),
        [typeof(IncidentContributor)] = Left(Derived),
        [typeof(CitationViolationFlag)] = Left(Derived),
        [typeof(FieldContactLiveLink)] = Left(Derived),
        [typeof(NameDuplicateScanState)] = Left(Derived),
        [typeof(PropertyReportItemNumber)] = Left(Derived),
        [typeof(ReportVehicleNumber)] = Left(Derived),
        [typeof(RecordNumberInUse)] = Left(Derived),
        [typeof(AgencySequenceCounter)] = Left(Derived),
        [typeof(AreaStampRun)] = Left(Derived),
        [typeof(LocationAreaAssignment)] = Left(Derived),
        [typeof(ReportAreaStamp)] = Left(Derived),
        [typeof(ReportAreaStampHistory)] = Left(Derived),
        [typeof(UserRecordChange)] = Left(Derived),
        [typeof(Lookup)] = Left(OfALookup),
        [typeof(LookupSource)] = Left(OfALookup),
        [typeof(LookupToken)] = Left(OfALookup),
        [typeof(LookupOperatorChange)] = Left("An operator record's own history, only ever added to."),
        [typeof(HiddenNarrativeTemplate)] = Left(Personal),
        [typeof(LayerNarrativeTemplate)] = Left("Mostly one user's own wording. Its own entry says that it changed and does not quote it."),
        [typeof(PinnedRecord)] = Left(Personal),
        [typeof(RecentRecord)] = Left(Personal),
        [typeof(UserSetting)] = Left(Personal),
        [typeof(WorkNotice)] = Left(Personal),
        [typeof(CallForService)] = Left("Filled in from the dispatch center's messages, which nobody here types: " + OfAMessage),
        [typeof(CallRemarks)] = Left("Kept encrypted, for few to read, and removed after a time."),
        [typeof(InterfaceMessage)] = Left(OfAMessage),
        [typeof(InterfaceMessageAttempt)] = Left(OfAMessage),
        [typeof(InterfaceMessageContent)] = Left(OfAMessage),
        [typeof(InterfaceMessageRecord)] = Left(OfAMessage),
        [typeof(InterfaceSentContent)] = Left(OfAMessage),
        [typeof(InterfaceMappingSample)] = Left(OfAMessage),
        [typeof(InterfaceSuggestion)] = Left(OfAMessage),
        [typeof(InterfaceRecordSource)] = Left(OfAMessage),
        [typeof(InterfaceOutsideReference)] = Left(OfAMessage),
        [typeof(InterfaceLedgerEntry)] = Left(OfAMessage),
        [typeof(InterfaceLedgerPerson)] = Left(OfAMessage),
        [typeof(InterfaceMapping)] = Left(Numbered),
        [typeof(InterfaceRule)] = Left(Numbered),
        [typeof(InterfaceCrosswalkEntry)] = Left("Made from the codes an outside system sends. The request that answers one is an entry of its own, with the answer."),
        [typeof(InterfaceAcceptanceBatch)] = Left(Engine),
        [typeof(InterfaceAcceptanceDecision)] = Left(Engine),
        [typeof(InterfaceConnectionHealth)] = Left(Engine),
        [typeof(InterfaceConnectionChange)] = Left("A connection's own history, only ever added to."),
        [typeof(InterfaceSendState)] = Left(Engine),
        [typeof(InterfaceKey)] = Left("A connection's key, a secret. Its own entry says that it was made or ended."),
        [typeof(InterfaceSigningSecret)] = Left("A connection's signing secret. Its own entry says that it was made or ended."),
    }.ToFrozenDictionary();

    /// <summary>Owned parts that are left out of what owns them, because the software keeps them for itself.</summary>
    public static readonly FrozenSet<Type> LeftParts = new[] { typeof(SupplementWriter), typeof(ReleaseCopyPreparer), typeof(IncidentFilledAnswer) }.ToFrozenSet();

    /// <summary>The rule of a kind of row that is not an owned part; null for one that is no record of the Domain (a list built from records, a queue).</summary>
    public static AuditValueRule? RuleOf(Type type) => Rules.GetValueOrDefault(type);

    /// <summary>The kinds of row by the name an entry gives them, for whoever reads one back.</summary>
    public static readonly FrozenDictionary<string, AuditValueRule> ByName =
        Rules.Where(r => r.Value.Class != AuditValueClass.Left).ToFrozenDictionary(r => r.Key.Name, r => r.Value, StringComparer.Ordinal);
}
