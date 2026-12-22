namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>How a court order reaches a table (decision D22 of <c>Documents/specs/3.3-sealing-and-expunction.md</c>).</summary>
public enum CourtOrderStoreClass
{
    /// <summary>A record that can be a scope line: an arrest, a citation, an incident, a case, a name record.</summary>
    Subject,

    /// <summary>Rows that belong to exactly one subject record and share its fate.</summary>
    PartOf,

    /// <summary>Rows that join a subject record to another record or index entry; they go when either side goes.</summary>
    Link,

    /// <summary>Rows that live while a link to them lives: narratives, mugshots.</summary>
    Shared,

    /// <summary>A read model: it follows the record it copies, and the rebuild reads only the records.</summary>
    Copy,

    /// <summary>The outbox, the dead letters, the audit trail and the output log: cleared by their own rules.</summary>
    Log,

    /// <summary>A stored copy of what left the agency: a filing packet, an issued release copy.</summary>
    Sent,

    /// <summary>An entry of a shared index that is not the person: a place, an item, a vehicle.</summary>
    Index,

    /// <summary>
    /// A row of an index entry that records the report it was learned from (an alias, an address, a vehicle link): it
    /// goes when that report is removed.
    /// </summary>
    SourcedDetail,

    /// <summary>
    /// A record of its own that can name the person and is not a scope line yet (a protection order, a records request):
    /// it counts as a reference to the name record, and its free text is reviewed.
    /// </summary>
    OtherRecord,

    /// <summary>The court order register's own tables: never in another order's scope; reduced when their order ends.</summary>
    Register,

    /// <summary>Reference data, settings, the organisation, counters: nothing about a subject.</summary>
    NoPersonData,
}

/// <summary>One table's place in the catalog.</summary>
/// <param name="BelongsTo">For <see cref="CourtOrderStoreClass.PartOf"/> and details: the table of the record it belongs to.</param>
/// <param name="FreeText">
/// The columns that hold prose a person typed, which no code can search for a person: each is listed for review when
/// the person is taken out of a record that stays (D23).
/// </param>
public sealed record CourtOrderStore(string Table, CourtOrderStoreClass Class, string? BelongsTo = null, params string[] FreeText);

/// <summary>
/// Every table of the records database, classified by how a court order reaches it (decision D22). "Reaches every copy"
/// (roadmap 3.3) is a property the build checks: <c>CourtOrderStoreCatalogTests</c> fails when a table of the model is
/// missing here, when a table here is no longer in the model, when a free-text column named here does not exist, and
/// when a table classed as holding nothing about a subject has a column that points at one. A track that adds a table
/// adds its row; the slices that carry orders out walk this catalog and never a hand-kept list.
/// </summary>
public static class CourtOrderStoreCatalog
{
    private const string Arrests = "Arrests";
    private const string Citations = "Citations";
    private const string Incidents = "Incidents";
    private const string Cases = "Cases";
    private const string Names = "Names";

    public static readonly IReadOnlyList<CourtOrderStore> All =
    [
        // ---- Subjects ----
        new(Arrests, CourtOrderStoreClass.Subject),
        new(Citations, CourtOrderStoreClass.Subject, null, "Description"),
        new(Incidents, CourtOrderStoreClass.Subject, null, "Description", "VoidReason", "ReopenReason", "NumberCorrectionReason"),
        new(Cases, CourtOrderStoreClass.Subject, null, "DispositionReason"),
        new(Names, CourtOrderStoreClass.Subject, null, "ModusOperandi"),

        // ---- Part of an arrest ----
        new("ArrestNameSnapshots", CourtOrderStoreClass.PartOf, Arrests),
        new("ArrestChargeLinks", CourtOrderStoreClass.PartOf, Arrests),
        // The arrest report's review (roadmap 1.1 PR 7): its submissions with their return comments, and who changed it.
        new("ArrestReviews", CourtOrderStoreClass.PartOf, Arrests, "Comments"),
        new("ArrestContributors", CourtOrderStoreClass.PartOf, Arrests),
        // Amendments of the approved arrest report (the owner's ruling on #501): who took it for editing and why.
        new("ArrestAmendments", CourtOrderStoreClass.PartOf, Arrests, "Reason"),

        // ---- Part of a citation ----
        new("CitationNameSnapshots", CourtOrderStoreClass.PartOf, Citations),
        new("CitationChargeLinks", CourtOrderStoreClass.PartOf, Citations),
        new("CitationOfficerProfiles", CourtOrderStoreClass.PartOf, Citations),
        new("CitationTexasDetails", CourtOrderStoreClass.PartOf, Citations),
        // The two signature texts are short, and are a typed name: the defendant's is the wrongly named person's under
        // an order to re-identify (D17).
        new("CitationOffenseDetails", CourtOrderStoreClass.PartOf, Citations, "NarrativeOtherViolations", "AcceptedBondNotes",
            "DefendantSignatureText", "ComplainantSignatureText"),
        new("CitationViolationFlags", CourtOrderStoreClass.PartOf, Citations),
        new("CitationVehicles", CourtOrderStoreClass.PartOf, Citations),
        // Which index vehicle the citation's vehicle is (1.9, D16): the plate, state, make and year it read.
        new("CitationVehicleLinks", CourtOrderStoreClass.PartOf, Citations),
        new("CitationCorrections", CourtOrderStoreClass.PartOf, Citations, "Reason"),

        // ---- Part of an incident ----
        new("IncidentOffenders", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentVictims", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentOffenses", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentChargeLinks", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentContributors", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentTexasSexOffenses", CourtOrderStoreClass.PartOf, Incidents),
        new("IncidentTexasPrecursors", CourtOrderStoreClass.PartOf, Incidents),
        // A record's restriction flags and who took part in it (roadmap 1.3): each row is one incident's, arrest's or
        // citation's, by RecordType and RecordId, and goes with it, so none is left saying that a user worked a record
        // that is gone, or that a removed record was a juvenile's.
        new("RestrictedRecords", CourtOrderStoreClass.PartOf),
        new("RecordAccessGrants", CourtOrderStoreClass.PartOf),
        // The restrictions people applied and the access lists (1.3 PR 4c): the same, and a ledger reason can name people.
        new("RecordRestrictionLedger", CourtOrderStoreClass.PartOf, null, "Reason", "LiftReason"),
        new("RecordAccessListEntries", CourtOrderStoreClass.PartOf),
        // A record's officers of record (post-MVP item 1): each row is one incident's (an arrest's in the item's second PR),
        // by OwnerType and OwnerId, and goes with it. The names are officers', typed for one of another agency, never the
        // subject's, and short.
        new("OfficersOfRecord", CourtOrderStoreClass.PartOf),
        // A name that is only a juvenile subject, beside each record it is on (1.3 PR 4c, fourth part, D15): a row joins one
        // name record to one incident, arrest or citation, and goes when either goes, so none is left saying that a removed
        // name or record was a juvenile's.
        new("JuvenileOnlyNameRecords", CourtOrderStoreClass.Link),
        // The records each user changed (roadmap 2.2, the home page's "My recent work"): each row is one incident's,
        // arrest's, citation's or name record's, by RecordType and RecordId, and goes with it, for the same reason.
        new("UserRecordChanges", CourtOrderStoreClass.PartOf),
        // The records each user pinned (roadmap 5.5): a type, an id and a time, no text. A pin is a bookmark of one record
        // and goes with it; the pinned list never shows a record its reader may not see, so a sealed one is already absent.
        new("PinnedRecords", CourtOrderStoreClass.PartOf),
        // The shortcuts each user set for themselves (roadmap 5.3): an action name and a key combination, no record data.
        new("UserHotkeyOverrides", CourtOrderStoreClass.PartOf),
        new("IncidentReviews", CourtOrderStoreClass.PartOf, Incidents, "Comments"),
        new("IncidentAmendments", CourtOrderStoreClass.PartOf, Incidents, "Reason"),
        // Requests to reopen the closed report (roadmap 1.1 PR 8): the reason asked with and a decline's reason.
        new("IncidentReopenRequests", CourtOrderStoreClass.PartOf, Incidents, "Reason", "DeclineReason"),
        new("VictimPseudonyms", CourtOrderStoreClass.PartOf, Incidents, "WithdrawalReason"),
        new("VictimPseudonymDuties", CourtOrderStoreClass.PartOf, Incidents, "Note"),
        // The recordings other systems hold that the incident names (roadmap 1.11, D22): the id is typed and can hold a name, and
        // it says which system outside still has the footage once the row is gone.
        new("DigitalEvidenceReferences", CourtOrderStoreClass.PartOf, Incidents, "ExternalId", "WithdrawalReason"),

        // ---- Part of a case ----
        new("CaseActivities", CourtOrderStoreClass.PartOf, Cases, "Summary", "StrikeReason"),
        new("CaseTasks", CourtOrderStoreClass.PartOf, Cases, "Instructions", "CancelReason"),
        new("CaseSolvabilityAssessments", CourtOrderStoreClass.PartOf, Cases),
        new("CaseClosureRequests", CourtOrderStoreClass.PartOf, Cases, "Reason", "DecisionNote"),
        new("CaseAssignments", CourtOrderStoreClass.PartOf, Cases, "Reason"),
        new("CaseStatusChanges", CourtOrderStoreClass.PartOf, Cases, "Reason"),
        new("CaseFilings", CourtOrderStoreClass.PartOf, Cases, "DecisionNote"),
        new("CaseFilingCharges", CourtOrderStoreClass.PartOf, Cases),
        new("CaseFilingChecklistAnswers", CourtOrderStoreClass.PartOf, Cases, "Note"),
        new("CaseFilingDisclosures", CourtOrderStoreClass.PartOf, Cases),
        new("CaseFilingDisclosedItems", CourtOrderStoreClass.PartOf, Cases),

        // ---- Part of a name record ----
        new("NameMerges", CourtOrderStoreClass.PartOf, Names, "Reason", "UnmergeReason"),
        new("NameMergeEntries", CourtOrderStoreClass.PartOf, Names, "PreviousValue", "MergedValue"),
        new("NameProposedUpdates", CourtOrderStoreClass.PartOf, Names, "Values"),
        new("NameDuplicateCandidates", CourtOrderStoreClass.PartOf, Names),

        // ---- Part of the report it states (its source kind and id) ----
        new("NibrsReportStates", CourtOrderStoreClass.PartOf, null, "ChangeSummary"),

        // ---- Details that record the report they were learned from ----
        new("NameAliases", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameAdditionalDatesOfBirth", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameIdentifiers", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameAddresses", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameEmails", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameEmployers", CourtOrderStoreClass.SourcedDetail, Names),
        // An organization's contact (roadmap 1.13, D21): learned from an expunged report, it goes with the report; kept, it
        // is a reference that keeps the contact's own name record, as a vehicle's person link is (A7).
        new("NameOrganizationContacts", CourtOrderStoreClass.SourcedDetail, Names),
        new("NameScarsMarksTattoos", CourtOrderStoreClass.SourcedDetail, Names, "Description"),
        new("NameDescriptorHistory", CourtOrderStoreClass.SourcedDetail, Names),
        new("VehiclePersonLinks", CourtOrderStoreClass.SourcedDetail, "Vehicles"),

        // ---- Links ----
        new("IncidentArrestLinks", CourtOrderStoreClass.Link),
        new("IncidentCitationLinks", CourtOrderStoreClass.Link),
        // A report and the dispatch call it was started from (roadmap 1G.0, D12): it joins the two and goes when either goes.
        new("CallIncidentLinks", CourtOrderStoreClass.Link),
        new("NameInvolvements", CourtOrderStoreClass.Link, null, "DescriptionAtTime"),
        new("LocationInvolvements", CourtOrderStoreClass.Link),
        new("PropertyInvolvements", CourtOrderStoreClass.Link, null, "Remarks", "Description"),
        new("PropertyInvolvementDrugs", CourtOrderStoreClass.Link),
        new("PropertyReportItemNumbers", CourtOrderStoreClass.Link),
        new("VehicleInvolvements", CourtOrderStoreClass.Link, null, "Damage", "Remarks", "Features"),
        new("ReportVehicleNumbers", CourtOrderStoreClass.Link),
        new("MugshotLinks", CourtOrderStoreClass.Link),
        new("NarrativeLinks", CourtOrderStoreClass.Link),
        new("SupplementReviews", CourtOrderStoreClass.Link, null, "Comments"),
        new("SupplementWriters", CourtOrderStoreClass.Link),
        new("ReleaseRequestRecordLinks", CourtOrderStoreClass.Link),

        // ---- Shared ----
        new("Narratives", CourtOrderStoreClass.Shared, null, "Title", "Content"),
        new("Mugshots", CourtOrderStoreClass.Shared),
        // Files on records (1.8, D27): an attachment lives while its owner lives; the file under its StorageKey goes with the row.
        new("Attachments", CourtOrderStoreClass.Shared, null, "Title", "Description", "OriginalFileName", "RemovedReason"),

        // ---- Read models ----
        new("ArrestReadModels", CourtOrderStoreClass.Copy, Arrests),
        new("CitationReadModels", CourtOrderStoreClass.Copy, Citations),
        new("IncidentReadModels", CourtOrderStoreClass.Copy, Incidents),
        new("CaseReadModels", CourtOrderStoreClass.Copy, Cases),
        new("NameReadModels", CourtOrderStoreClass.Copy, Names),
        new("NameMatchKeyReadModels", CourtOrderStoreClass.Copy, Names),
        new("MugshotReadModels", CourtOrderStoreClass.Copy, "Mugshots"),
        new("MugshotLinkReadModels", CourtOrderStoreClass.Copy, "MugshotLinks"),
        new("NarrativeReadModels", CourtOrderStoreClass.Copy, "Narratives"),
        new("NarrativeLinkReadModels", CourtOrderStoreClass.Copy, "NarrativeLinks"),
        new("IncidentArrestLinkReadModels", CourtOrderStoreClass.Copy, "IncidentArrestLinks"),
        new("IncidentCitationLinkReadModels", CourtOrderStoreClass.Copy, "IncidentCitationLinks"),
        new("InvolvementReadModels", CourtOrderStoreClass.Copy, "NameInvolvements"),
        new("LocationReadModels", CourtOrderStoreClass.Copy, "Locations"),
        new("PropertyItemReadModels", CourtOrderStoreClass.Copy, "PropertyItems"),
        new("VehicleReadModels", CourtOrderStoreClass.Copy, "Vehicles"),
        new("FieldContactReadModels", CourtOrderStoreClass.Copy, "FieldContacts"),

        // ---- Report facts (roadmap 1.21, D13 and D33): copies the fact builder writes from the records ----
        new("IncidentFacts", CourtOrderStoreClass.Copy, Incidents),
        new("OffenseFacts", CourtOrderStoreClass.Copy, Incidents),
        new("VictimFacts", CourtOrderStoreClass.Copy, Incidents),
        new("ClearanceFacts", CourtOrderStoreClass.Copy, Incidents),
        new("ArrestFacts", CourtOrderStoreClass.Copy, Arrests),
        new("ArrestChargeFacts", CourtOrderStoreClass.Copy, Arrests),
        new("CitationFacts", CourtOrderStoreClass.Copy, Citations),
        new("ViolationFacts", CourtOrderStoreClass.Copy, Citations),
        new("CaseFacts", CourtOrderStoreClass.Copy, Cases),

        // ---- Logs ----
        new("OutboxMessages", CourtOrderStoreClass.Log),
        new("DeadLetterMessages", CourtOrderStoreClass.Log),
        new("AuditTrailEntries", CourtOrderStoreClass.Log),
        new("AuditEntrySubjects", CourtOrderStoreClass.Log),
        new("RecordOutputs", CourtOrderStoreClass.Log),
        // Which evidence items, storage locations and custody events a print of several covers (1.11 PR 7a): ids only.
        new("RecordOutputSubjects", CourtOrderStoreClass.Log),
        // Record ids waiting to be built; worked off and deleted.
        new("ReportFactsQueue", CourtOrderStoreClass.Log),
        // Agencies waiting for the NIBRS re-check after a setting change (1.15 PR 5a); no record named, deleted once re-checked.
        new("NibrsRecheckQueue", CourtOrderStoreClass.Log),
        // Refused attempts waiting for their restricted-record audit row (1.3, D22; #505); decided within seconds and deleted.
        new("RestrictedRefusalChecks", CourtOrderStoreClass.Log),

        // ---- What was sent ----
        new("CaseFilingPackets", CourtOrderStoreClass.Sent, "CaseFilings"),
        new("CaseFilingExports", CourtOrderStoreClass.Sent, "CaseFilings"),
        new("ReleaseCopies", CourtOrderStoreClass.Sent),
        new("ReleaseCopyDecisions", CourtOrderStoreClass.Sent, "ReleaseCopies"),
        new("ReleaseCopyConfirmations", CourtOrderStoreClass.Sent, "ReleaseCopies"),
        new("ReleaseCopyPreparers", CourtOrderStoreClass.Sent, "ReleaseCopies"),
        new("ReleaseCopyFiles", CourtOrderStoreClass.Sent, "ReleaseCopies"),
        // The media blotter and public statistics (roadmap 1.21, D40): prepared as 1.19's copies are, and stored as they left.
        // An issued blotter names its records (IssuedPublicOutputRecords), so an order's list of copies that left finds it
        // (3.3 D30).
        new("PreparedPublicOutputs", CourtOrderStoreClass.Sent),
        new("PreparedPublicOutputDecisions", CourtOrderStoreClass.Sent, "PreparedPublicOutputs"),
        new("IssuedPublicOutputs", CourtOrderStoreClass.Sent),
        new("IssuedPublicOutputRecords", CourtOrderStoreClass.Sent, "IssuedPublicOutputs"),
        new("IssuedPublicOutputFiles", CourtOrderStoreClass.Sent, "IssuedPublicOutputs"),
        // The monthly NIBRS submission (roadmap 1.15, D24): what was sent to the state program, kept unchanged for the FBI's
        // two-year database, and what the state answered. Whether an expunction reaches a sent file is 3.3's open question 4.
        // The state's message on a result line is the state's own prose; an item's hold reasons are listed for review as a
        // report state's change summary is.
        new("NibrsSubmissions", CourtOrderStoreClass.Sent),
        new("NibrsSubmissionItems", CourtOrderStoreClass.Sent, "NibrsSubmissions", "HoldReasons"),
        new("NibrsSubmissionFiles", CourtOrderStoreClass.Sent, "NibrsSubmissions"),
        new("NibrsSubmissionResponses", CourtOrderStoreClass.Sent, "NibrsSubmissions"),
        new("NibrsSubmissionResults", CourtOrderStoreClass.Sent, "NibrsSubmissions", "Message"),

        // ---- Index entries that are not the person ----
        new("Locations", CourtOrderStoreClass.Index),
        new("PropertyItems", CourtOrderStoreClass.Index),
        new("Vehicles", CourtOrderStoreClass.Index),
        new("VehiclePlates", CourtOrderStoreClass.Index, "Vehicles"),
        new("VehicleStatusEntries", CourtOrderStoreClass.Index, "Vehicles"),

        // ---- Other records that can name the person ----
        new("ProtectionOrders", CourtOrderStoreClass.OtherRecord, null, "OtherTerms", "DeleteReason"),
        new("ProtectionOrderParties", CourtOrderStoreClass.OtherRecord, "ProtectionOrders"),
        new("ProtectionOrderProtectedContacts", CourtOrderStoreClass.OtherRecord, "ProtectionOrders"),
        new("ProtectionOrderPlaces", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Description"),
        new("ProtectionOrderConditionLines", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Details"),
        new("ProtectionOrderCustodyNotices", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note"),
        new("ProtectionOrderExpiryChanges", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note"),
        new("ProtectionOrderModifications", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Summary"),
        new("ProtectionOrderRelatedOrders", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note"),
        new("ProtectionOrderServiceEntries", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Notes"),
        new("ProtectionOrderTerminations", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note"),
        // An evidence item and its chain of custody (roadmap 1.11, D28): records of their own that can name a person (the notes,
        // the intake copy's description, a reason, an outside party's person) and are not a scope line; 3.3's executor reaches
        // them through the checked exemption of D6, after the physical item is dealt with. Every agency user an event names is
        // kept by name in it (owner, 9 December 2026).
        new("EvidenceItems", CourtOrderStoreClass.OtherRecord, null, "Notes", "Description", "HolderPartyPersonName"),
        new("EvidenceCustodyEvents", CourtOrderStoreClass.OtherRecord, "EvidenceItems", "Reason", "FromPartyPersonName", "ToPartyPersonName"),
        // A field contact (roadmap 1.17, D27) names the people on it, whom an order can cover ("all records relating to the
        // person"). It is not a scope line yet, so these entries say where it holds a person and typed text; whoever disposes of
        // a contact (D20) walks them too. The candidate search lists the contacts that name the person beside the warrants, to
        // be set aside or handled by hand.
        new("FieldContacts", CourtOrderStoreClass.OtherRecord, null, "LocationDetail", "LegalBasis", "Narrative", "ReturnReason", "DeleteReason"),
        new("FieldContactPersons", CourtOrderStoreClass.OtherRecord, "FieldContacts", "DescriptionAtTime"),
        new("FieldContactVehicles", CourtOrderStoreClass.OtherRecord, "FieldContacts", "Description", "Features"),
        new("FieldContactActions", CourtOrderStoreClass.OtherRecord, "FieldContacts", "Basis"),
        new("FieldContactLinks", CourtOrderStoreClass.OtherRecord, "FieldContacts"),
        // A count of a storage location (roadmap 1.11, D19) names no person but the agency's users; its lines name evidence items by
        // id and tag, so an item 3.3's executor takes away takes its lines with it, through the same checked exemption.
        new("EvidenceInventories", CourtOrderStoreClass.OtherRecord, null, "CancelReason"),
        new("EvidenceInventoryLines", CourtOrderStoreClass.OtherRecord, "EvidenceInventories"),
        // A hold on evidence and what ended it (roadmap 1.11, D11) name an item or a report by id, and a cause number and typed words
        // that can be the person's. 3.3's executor takes them with the item, or the report, they are on, through the same exemption.
        new("EvidenceHolds", CourtOrderStoreClass.OtherRecord, null, "Note"),
        new("EvidenceHoldReleases", CourtOrderStoreClass.OtherRecord, null, "Reason"),
        // A warrant (roadmap 1.16) names its subject and can be the warrant an expunged arrest was made on. It is not a
        // scope line yet, so it counts as a reference to the name record and its free text is reviewed.
        new("Warrants", CourtOrderStoreClass.OtherRecord, null, "Notes", "BondNote", "CautionNote", "SealedReason", "DeleteReason"),
        new("WarrantCharges", CourtOrderStoreClass.OtherRecord, "Warrants"),
        new("WarrantCautionLines", CourtOrderStoreClass.OtherRecord, "Warrants"),
        new("WarrantConfirmations", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantLocates", CourtOrderStoreClass.OtherRecord, "Warrants", "Pickup", "WithdrawReason"),
        new("WarrantSecondPartyChecks", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantServiceAttempts", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantServices", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantStateFileEntries", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantStatusEntries", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("WarrantSubjectRelinks", CourtOrderStoreClass.OtherRecord, "Warrants", "Reason", "WithdrawReason"),
        new("WarrantValidations", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason"),
        new("ReleaseRequests", CourtOrderStoreClass.OtherRecord, null, "Description", "ClosingSummary"),
        // Dispatch's calls for service (roadmap 1G.0 PR 5a, D11, D12, D36). A call is its own record, not a part of the report
        // written from it: its address, units and remarks can still tell of an expunged event. The slice that carries an order out
        // reaches it through its link to the report (CallIncidentLinks). The caller and the remarks are encrypted, in a table of their own.
        new("CallsForService", CourtOrderStoreClass.OtherRecord, null, "Units", "Officers"),
        new("CallRemarks", CourtOrderStoreClass.OtherRecord, "CallsForService"),
        // What a call proposed for a report (1G.0 PR 5b, D14): the call's number, times and address again, as text in one column, and
        // never the caller or the remarks. Which message a report came from is a part of the report (InterfaceRecordSources, D15).
        new("InterfaceSuggestions", CourtOrderStoreClass.OtherRecord, "CallsForService", "ProposedJson"),
        new("InterfaceRecordSources", CourtOrderStoreClass.PartOf, Incidents, "ChangesJson"),
        new("ReleaseRequestEntries", CourtOrderStoreClass.OtherRecord, "ReleaseRequests", "Note"),

        // ---- The register itself ----
        new("CourtOrders", CourtOrderStoreClass.Register),
        new("CourtOrderMatters", CourtOrderStoreClass.Register, "CourtOrders"),
        new("CourtOrderScopeLines", CourtOrderStoreClass.Register, "CourtOrders"),
        new("CourtOrderSetAsides", CourtOrderStoreClass.Register, "CourtOrders"),

        // ---- Nothing about a subject ----
        new("Charges", CourtOrderStoreClass.NoPersonData),
        new("PicklistItems", CourtOrderStoreClass.NoPersonData),
        new("PicklistSettings", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionConfigurations", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionSettings", CourtOrderStoreClass.NoPersonData),
        new("AgencyConfigurations", CourtOrderStoreClass.NoPersonData),
        new("AgencyRoles", CourtOrderStoreClass.NoPersonData),
        new("AgencyModules", CourtOrderStoreClass.NoPersonData),
        new("PermissionConflicts", CourtOrderStoreClass.NoPersonData),
        new("AgencyPrintLogos", CourtOrderStoreClass.NoPersonData),
        new("AgencySequenceCounters", CourtOrderStoreClass.NoPersonData),
        new("OrgUnits", CourtOrderStoreClass.NoPersonData),
        new("Shifts", CourtOrderStoreClass.NoPersonData),
        // The agency's evidence storage locations (roadmap 1.11, D10 and D28): places, not people or records.
        new("EvidenceStorageLocations", CourtOrderStoreClass.NoPersonData),
        new("Personnel", CourtOrderStoreClass.NoPersonData),
        new("UnitAssignments", CourtOrderStoreClass.NoPersonData),
        new("NameNicknames", CourtOrderStoreClass.NoPersonData),
        new("NameDuplicateScanStates", CourtOrderStoreClass.NoPersonData),
        new("ReportFactsState", CourtOrderStoreClass.NoPersonData),
        // The custom report builder's definitions and code groups (1.28, D25, D26): they hold no record and no person, only
        // catalog keys, codes and unit ids. The name and description are typed text the screen asks to keep free of names.
        new("SavedReports", CourtOrderStoreClass.NoPersonData),
        new("ReportCodeGroups", CourtOrderStoreClass.NoPersonData),
        // An agency's narrative templates (2.4): headings and prompts an administrator types, never facts of a record.
        new("NarrativeTemplates", CourtOrderStoreClass.NoPersonData),
        // An issued statistics table's figures (1.21, D40, D43): row and column keys and counts, never a record.
        new("IssuedPublicOutputCells", CourtOrderStoreClass.NoPersonData),
        // The one-time data steps the application has run at start-up (1.3 PR 4c, fourth part): a key and a time.
        new("CompletedDataSteps", CourtOrderStoreClass.NoPersonData),
        // The interface engine's connections and their history (roadmap 1G.0, D36): an agency's set-up of a connector, its
        // status and agreement, and who changed it when. The other party's name and who confirmed its kind are typed text
        // about an organization and an agency employee, never a record or a person in one.
        new("InterfaceConnections", CourtOrderStoreClass.NoPersonData),
        new("InterfaceConnectionChanges", CourtOrderStoreClass.NoPersonData),
        // The interface engine's message store (1G.0, D8, D9, D32, D36): every message's row and its tries are a log, cleared
        // by their own rules (a test message after 7 days); the content of a received message is a log too, encrypted and
        // deleted after the agency's content period. What is sent keeps its content in a table of its own, class Sent (PR 12b).
        // The records a message is about are named in a table of their own, by type and id (InterfaceMessageRecords, D36, from
        // PR 5a): a log too, by which an order finds every message, and so every stored content, about a record it reaches. A
        // message's summary counts items and names our fields, and quotes nothing.
        new("InterfaceMessages", CourtOrderStoreClass.Log),
        new("InterfaceMessageAttempts", CourtOrderStoreClass.Log),
        new("InterfaceMessageContents", CourtOrderStoreClass.Log),
        new("InterfaceMessageRecords", CourtOrderStoreClass.Log),
        // The interface engine's mappings and crosswalks (1G.0 PR 4, D36): set-up. A mapping names fields and changes, with
        // constants an administrator typed; a crosswalk entry is a code of theirs and its answer, held only up to 100
        // characters (a longer value is not listed). An officer crosswalk (a later message type's) names users, as other
        // reference data does. Neither names a record or a person in one.
        new("InterfaceMappings", CourtOrderStoreClass.NoPersonData),
        new("InterfaceCrosswalkEntries", CourtOrderStoreClass.NoPersonData),
        // A mapping's sample (D32): a real export of the other system, a log of set-up: encrypted, and deleted when a mapping of
        // its type goes live or after 30 days. It names no record of ours.
        new("InterfaceMappingSamples", CourtOrderStoreClass.Log),
    ];

    private static readonly IReadOnlyDictionary<string, CourtOrderStore> ByTable =
        All.ToDictionary(s => s.Table, StringComparer.Ordinal);

    /// <summary>The catalog row of <paramref name="table"/>, or null for a table that is not classified.</summary>
    public static CourtOrderStore? Find(string table) => ByTable.GetValueOrDefault(table);

    /// <summary>
    /// Column names that point at a subject record or at a master-index entry. A table classed
    /// <see cref="CourtOrderStoreClass.NoPersonData"/> may have none of them: a pointer at a record is exactly what an
    /// order has to follow.
    /// </summary>
    public static readonly IReadOnlySet<string> PointerColumns = new HashSet<string>(StringComparer.Ordinal)
    {
        "ArrestId", "CitationId", "IncidentId", "CaseId", "NameId", "DefendantNameId", "OwnerNameId", "PersonNameId", "DriverNameId",
        "OwnerId", "OwnerType", "SourceOwnerId", "SourceOwnerType", "RecordId", "SubjectId", "AggregateId",
        "SurvivorNameId", "RetiredNameId", "FirstNameId", "SecondNameId", "IndexEntryId", "PrimaryIncidentId",
    };
}
