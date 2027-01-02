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
public sealed record CourtOrderStore(string Table, CourtOrderStoreClass Class, string? BelongsTo = null, params string[] FreeText)
{
    /// <summary>The columns by which a removed record is found in this table, and what each does to the row (1.20 PR 4b).</summary>
    public IReadOnlyList<CourtOrderStoreKey> Keys { get; private init; } = [];

    /// <summary>What removing a record does here, where the class and the keys alone do not say it (<see cref="CourtOrderStoreRules"/>).</summary>
    public CourtOrderStoreEffect? OwnRule { get; private init; }

    /// <summary>States <see cref="OwnRule"/>.</summary>
    public CourtOrderStore By(CourtOrderStoreEffect rule) => this with { OwnRule = rule };

    /// <summary>
    /// The row goes with the row that <paramref name="column"/> names, in <paramref name="of"/> (one of several for an owner's
    /// id), or in the table it belongs to.
    /// </summary>
    public CourtOrderStore GoesWith(string column, params string[] of) => With(column, CourtOrderKeyRule.GoesWith, of);

    /// <summary>The row stays, and <paramref name="column"/> (with the type column beside it) is emptied when the record it names goes.</summary>
    public CourtOrderStore Empties(string column, string? typeColumn, params string[] of) => With(column, CourtOrderKeyRule.Empties, of, typeColumn);

    /// <summary>
    /// The column a removal sets where the record that an emptied pointer named was under a court's seal (roadmap 1.20 PR 10d): the seal went with the record,
    /// and what the row says of it stays a custodian of records' alone. Null where nothing in the row needs it.
    /// </summary>
    public string? SealedColumn { get; private init; }

    /// <summary>States <see cref="SealedColumn"/>.</summary>
    public CourtOrderStore StaysClosedBy(string column) => this with { SealedColumn = column };

    /// <summary>
    /// The row names a person's name record and stays: a name record is not removed while such a row is left. The name record
    /// is a scope line of its own, and never goes with a report.
    /// </summary>
    public CourtOrderStore RefersTo(string column) => With(column, CourtOrderKeyRule.RefersTo, ["Names"]);

    /// <summary>While a row names the record, the order that removes it is refused: another slice has to deal with the row first.</summary>
    public CourtOrderStore Stops(string column, params string[] of) => With(column, CourtOrderKeyRule.Stops, of);

    private CourtOrderStore With(string column, CourtOrderKeyRule rule, string[] of, string? typeColumn = null) =>
        this with
        {
            Keys =
            [
                .. Keys,
                new CourtOrderStoreKey(column, rule,
                    of.Length > 0 ? of : [BelongsTo ?? throw new InvalidOperationException($"{Table}.{column}: say which table it names.")], typeColumn),
            ],
        };
}

/// <summary>What removing a record does to a row that names it.</summary>
public enum CourtOrderKeyRule
{
    /// <summary>The row is deleted.</summary>
    GoesWith,

    /// <summary>The row stays, its pointer emptied.</summary>
    Empties,

    /// <summary>The row stays and keeps the name record it names from being removed.</summary>
    RefersTo,

    /// <summary>The order is refused while the row exists.</summary>
    Stops,
}

/// <param name="Column">The property or column that holds the other row's id.</param>
/// <param name="Of">The tables whose rows it can name.</param>
/// <param name="TypeColumn">For a pointer that is emptied: the column beside it that says what kind of record it names.</param>
public sealed record CourtOrderStoreKey(string Column, CourtOrderKeyRule Rule, IReadOnlyList<string> Of, string? TypeColumn = null);

/// <summary>
/// Every table of the records database, classified by how a court order reaches it (decision D22). "Reaches every copy"
/// (roadmap 3.3) is a property the build checks: <c>CourtOrderStoreCatalogTests</c> fails when a table of the model is
/// missing here, when a table here is no longer in the model, when a free-text column named here does not exist, and
/// when a table classed as holding nothing about a subject has a column that points at one. A track that adds a table
/// adds its row; the slices that carry orders out walk this catalog and never a hand-kept list.
/// </summary>
public static class CourtOrderStoreCatalog
{
    /// <summary>The reports evidence is taken in on: an item names its report by an id that is no foreign key.</summary>
    public static readonly IReadOnlyList<string> ReportTables = ["Arrests", "Citations", "Incidents"];

    /// <summary>
    /// The tables of the chain of custody that a removed report takes with it (roadmap 1.20 PR 4d): the database refuses the delete of a row of
    /// one until the report it leads to is gone (1.11, D6), so a removal deletes the reports before them.
    /// </summary>
    public static readonly IReadOnlyList<string> GoesOnceItsReportIsGone =
    [
        "EvidenceItems", "EvidenceCustodyEvents", "EvidenceInventoryLines", "EvidenceHolds", "EvidenceHoldReleases", "EvidenceDispositionRequests",
        "EvidenceDispositionTerms", "EvidenceDispositionItems", "EvidenceSignOffs", "EvidenceDispositionDecisions", "EvidenceDispositionOutcomes",
    ];

    private const string Arrests = "Arrests";
    private const string Citations = "Citations";
    private const string Incidents = "Incidents";
    private const string Cases = "Cases";
    private const string Names = "Names";

    /// <summary>The records an involvement, a narrative, an officer or a restriction can belong to.</summary>
    private static readonly string[] Reports = [Incidents, Arrests, Citations];

    /// <summary>Every record that can be a scope line.</summary>
    private static readonly string[] Subjects = [Incidents, Arrests, Citations, Cases, Names];

    /// <summary>The rows a merge can have moved from one name record to another.</summary>
    private static readonly string[] NameDetails =
        ["NameAliases", "NameAdditionalDatesOfBirth", "NameIdentifiers", "NameAddresses", "NameEmails", "NameEmployers", "NameScarsMarksTattoos",
         "NameOrganizationContacts", "NameDescriptorHistory", "VehiclePersonLinks"];

    /// <summary>A row whose keys or rule are chained to it.</summary>
    private static CourtOrderStore Row(string table, CourtOrderStoreClass storeClass, string? belongsTo = null, params string[] freeText) =>
        new(table, storeClass, belongsTo, freeText);

    public static readonly IReadOnlyList<CourtOrderStore> All =
    [
        // ---- Subjects ----
        Row(Arrests, CourtOrderStoreClass.Subject).RefersTo("NameId").Empties("PrimaryIncidentId", null, Incidents),
        Row(Citations, CourtOrderStoreClass.Subject, null, "Description").RefersTo("DefendantNameId"),
        Row(Incidents, CourtOrderStoreClass.Subject, null, "Description", "VoidReason", "ReopenReason", "NumberCorrectionReason"),
        Row(Cases, CourtOrderStoreClass.Subject, null, "DispositionReason").GoesWith("IncidentId", Incidents),
        Row(Names, CourtOrderStoreClass.Subject, null, "ModusOperandi").GoesWith("MergedIntoNameId", Names),

        // ---- Part of an arrest ----
        Row("ArrestNameSnapshots", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestId").RefersTo("SourceNameId"),
        Row("ArrestChargeLinks", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestId"),
        // The booking number, the state tracking number and the SID, and each charge's number within it (post-MVP item 5).
        Row("ArrestTrackings", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestId"),
        Row("ArrestChargeSuffixes", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestTrackingId", "ArrestTrackings").GoesWith("ArrestChargeLinkId", "ArrestChargeLinks"),
        // What the jail's system says of an arrest it was sent (1G.0 PR 13b, D24): its booking number, which leads to the person there, and where they stand with
        // the jail. It goes with the arrest, and with a person an order takes off an arrest that stays (CourtOrderGather.TakeSharedAsync).
        Row("InterfaceOutsideReferences", CourtOrderStoreClass.PartOf, Arrests).GoesWith("RecordId", Subjects),
        // Where the arrested person went, the jail, the magistrate, the release and the consulate (post-MVP item 5), and of a juvenile the
        // parent told and the adult they were released to (item 6).
        Row("ArrestCustodies", CourtOrderStoreClass.PartOf, Arrests,
            "PlaceName", "MagistrateName", "ParentName", "ParentNote", "StatementWarnedBy", "ReleasedToName").GoesWith("ArrestId"),
        // The probable cause affidavit (post-MVP item 12, PR 2): the row beside its statement's narrative, and the kept PDF of each
        // print. The arrest's own: they go or stay with it, and with the narrative.
        // The names it holds are the affiant's and the oath giver's, not the arrested person's; the reason for a corrected marking is prose.
        Row("ArrestAffidavits", CourtOrderStoreClass.PartOf, Arrests, "CorrectionReason").GoesWith("ArrestId").GoesWith("NarrativeId", "Narratives"),
        // A print gives the incident's number and the offense's date and place, so it goes with the incident too; and with a statement that
        // was redacted, or a person taken off the arrest (CourtOrderRemoval.TakeAffidavitPrintsAsync).
        Row("ArrestAffidavitFiles", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestId").GoesWith("AffidavitId", "ArrestAffidavits").GoesWith("IncidentId", Incidents),
        // The arrest report's review (roadmap 1.1 PR 7): its submissions with their return comments, and who changed it.
        Row("ArrestReviews", CourtOrderStoreClass.PartOf, Arrests, "Comments").GoesWith("ArrestId"),
        Row("ArrestContributors", CourtOrderStoreClass.PartOf, Arrests).GoesWith("ArrestId"),
        // Amendments of the approved arrest report (the owner's ruling on #501): who took it for editing and why.
        Row("ArrestAmendments", CourtOrderStoreClass.PartOf, Arrests, "Reason").GoesWith("ArrestId"),

        // ---- Part of a citation ----
        Row("CitationNameSnapshots", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId").RefersTo("SourceNameId"),
        Row("CitationChargeLinks", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId"),
        Row("CitationOfficerProfiles", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId").RefersTo("SourceNameId"),
        Row("CitationTexasDetails", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId"),
        // The two signature texts are short, and are a typed name: the defendant's is the wrongly named person's under
        // an order to re-identify (D17).
        Row("CitationOffenseDetails", CourtOrderStoreClass.PartOf, Citations, "NarrativeOtherViolations", "AcceptedBondNotes",
            "DefendantSignatureText", "ComplainantSignatureText").GoesWith("CitationId"),
        Row("CitationViolationFlags", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId"),
        Row("CitationVehicles", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId"),
        // Which index vehicle the citation's vehicle is (1.9, D16): the plate, state, make and year it read.
        Row("CitationVehicleLinks", CourtOrderStoreClass.PartOf, Citations).GoesWith("CitationId"),
        Row("CitationCorrections", CourtOrderStoreClass.PartOf, Citations, "Reason").GoesWith("CitationId"),

        // ---- Part of an incident ----
        Row("IncidentOffenders", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId").RefersTo("NameId"),
        Row("IncidentVictims", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId").RefersTo("NameId"),
        Row("IncidentOffenses", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        Row("IncidentChargeLinks", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        // The answers the entry page filled in on the report (4.13 entry by type, E13): codes and ids, no text anyone typed.
        // A row goes with the entry its answer is on too: an order can take one person's segment out of a report that stays. One that goes to
        // somebody else keeps its answers, so their rows are written again for it (CourtOrderRemoval.ReadFilledAnswersAsync).
        Row("IncidentFilledAnswers", CourtOrderStoreClass.PartOf, Incidents)
            .GoesWith("IncidentId").GoesWith("EntryId", "IncidentOffenders", "IncidentVictims", "IncidentOffenses", "IncidentChargeLinks"),
        Row("IncidentContributors", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        Row("IncidentTexasSexOffenses", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        Row("IncidentTexasPrecursors", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        // The family violence section (post-MVP item 7): codes, times and yes or no, never text. A victim's row goes with their entry on the
        // report; what it says of the suspect is emptied when the offender is taken out of a report that stays (CourtOrderRemoval.FindSegmentsAsync).
        Row("IncidentFamilyViolences", CourtOrderStoreClass.PartOf, Incidents).GoesWith("IncidentId"),
        Row("IncidentFamilyViolenceVictims", CourtOrderStoreClass.PartOf, Incidents)
            .GoesWith("SectionId", "IncidentFamilyViolences").GoesWith("InvolvementId", "NameInvolvements"),
        // A record's restriction flags and who took part in it (roadmap 1.3): each row is one incident's, arrest's or
        // citation's, by RecordType and RecordId, and goes with it, so none is left saying that a user worked a record
        // that is gone, or that a removed record was a juvenile's. A case carries one mark, that it is held (D29); a name that one,
        // or the one that keeps it closed when the field contact that closed it was disposed of (1.17, D20) or an order destroyed the record that did (1.20 PR 7b-4).
        Row("RestrictedRecords", CourtOrderStoreClass.PartOf).GoesWith("RecordId", [.. Reports, "Cases", Names]),
        Row("RecordAccessGrants", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Reports),
        // The restrictions people applied and the access lists (1.3 PR 4c): the same, and a ledger reason can name people.
        Row("RecordRestrictionLedger", CourtOrderStoreClass.PartOf, null, "Reason", "LiftReason").GoesWith("RecordId", Reports),
        Row("RecordAccessListEntries", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Reports),
        // A record's officers of record (post-MVP item 1): each row is one incident's (an arrest's in the item's second PR),
        // by OwnerType and OwnerId, and goes with it. The names are officers', typed for one of another agency, never the
        // subject's, and short.
        Row("OfficersOfRecord", CourtOrderStoreClass.PartOf).GoesWith("OwnerId", Reports),
        // A name that is only a juvenile subject, beside each record it is on (1.3 PR 4c, fourth part, D15): a row joins one
        // name record to one incident, arrest or citation, or to a name that stays closed by itself (1.17, D20), and goes when
        // either goes, so none is left saying that a removed name or record was a juvenile's.
        Row("JuvenileOnlyNameRecords", CourtOrderStoreClass.Link).GoesWith("RecordId", [.. Reports, Names]).GoesWith("NameId", Names),
        // The records each user changed (roadmap 2.2, the home page's "My recent work"): each row is one incident's,
        // arrest's, citation's or name record's, by RecordType and RecordId, and goes with it, for the same reason.
        Row("UserRecordChanges", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Subjects),
        // The records each user pinned (roadmap 5.5): a type, an id and a time, no text. A pin is a bookmark of one record
        // and goes with it; the pinned list never shows a record its reader may not see, so a sealed one is already absent.
        Row("PinnedRecords", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Subjects),
        // The records each user opened or used lately (roadmap 5.1): the same, so that no row is left saying that somebody opened
        // a removed record.
        Row("RecentRecords", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Subjects),
        // The numbers in use (3.10): the row says that a record has a number, and goes with it, which frees the number.
        Row("RecordNumbersInUse", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Reports),
        // What the home page told each user of their work (roadmap 4.4): ids and codes, no text. A notice goes with its record, and one
        // about a supplement goes with the supplement.
        Row("WorkNotices", CourtOrderStoreClass.PartOf).GoesWith("RecordId", Subjects).GoesWith("AboutId", "NarrativeLinks", "CaseTasks"),
        // What each person chose for themselves (roadmap 3.11, D25): a setting's key and a value from a closed set, no record data.
        new("UserSettings", CourtOrderStoreClass.NoPersonData),
        Row("IncidentReviews", CourtOrderStoreClass.PartOf, Incidents, "Comments").GoesWith("IncidentId"),
        Row("IncidentAmendments", CourtOrderStoreClass.PartOf, Incidents, "Reason").GoesWith("IncidentId"),
        // Records' check after approval (post-MVP item 14): what Records asked the officer to correct, and the officer's answer.
        Row("IncidentRecordsChecks", CourtOrderStoreClass.PartOf, Incidents, "Note").GoesWith("IncidentId"),
        // Requests to reopen the closed report (roadmap 1.1 PR 8): the reason asked with and a decline's reason.
        Row("IncidentReopenRequests", CourtOrderStoreClass.PartOf, Incidents, "Reason", "DeclineReason").GoesWith("IncidentId"),
        Row("VictimPseudonyms", CourtOrderStoreClass.PartOf, Incidents, "WithdrawalReason")
            .GoesWith("OwnerId", Reports).GoesWith("InvolvementId", "NameInvolvements").RefersTo("NameId"),
        Row("VictimPseudonymDuties", CourtOrderStoreClass.PartOf, Incidents, "Note").GoesWith("PseudonymId", "VictimPseudonyms"),
        // The recordings other systems hold that the incident names (roadmap 1.11, D22): the id is typed and can hold a name, and
        // it says which system outside still has the footage once the row is gone.
        Row("DigitalEvidenceReferences", CourtOrderStoreClass.PartOf, Incidents, "ExternalId", "WithdrawalReason").GoesWith("IncidentId"),

        // ---- Part of a case ----
        Row("CaseActivities", CourtOrderStoreClass.PartOf, Cases, "Summary", "StrikeReason")
            .GoesWith("CaseId").GoesWith("IncidentId", Incidents).Empties("NarrativeId", null, "Narratives"),
        Row("CaseTasks", CourtOrderStoreClass.PartOf, Cases, "Instructions", "CancelReason").GoesWith("CaseId").GoesWith("IncidentId", Incidents),
        Row("CaseSolvabilityAssessments", CourtOrderStoreClass.PartOf, Cases).GoesWith("CaseId").GoesWith("IncidentId", Incidents),
        Row("CaseClosureRequests", CourtOrderStoreClass.PartOf, Cases, "Reason", "DecisionNote").GoesWith("CaseId"),
        Row("CaseAssignments", CourtOrderStoreClass.PartOf, Cases, "Reason").GoesWith("CaseId"),
        Row("CaseStatusChanges", CourtOrderStoreClass.PartOf, Cases, "Reason").GoesWith("CaseId"),
        Row("CaseFilings", CourtOrderStoreClass.PartOf, Cases, "DecisionNote")
            .GoesWith("CaseId").GoesWith("IncidentId", Incidents).GoesWith("ArrestId", Arrests).RefersTo("DefendantNameId").Empties("RefilesFilingId", null, "CaseFilings"),
        Row("CaseFilingCharges", CourtOrderStoreClass.PartOf, Cases).GoesWith("FilingId", "CaseFilings"),
        Row("CaseFilingChecklistAnswers", CourtOrderStoreClass.PartOf, Cases, "Note").GoesWith("FilingId", "CaseFilings"),
        Row("CaseFilingDisclosures", CourtOrderStoreClass.PartOf, Cases).GoesWith("FilingId", "CaseFilings"),
        // A file (1.8, D26) is deleted under a filing that stays when somebody decided that it goes; the packets that list it go with it. A booking photo goes
        // with the last of its records, as do an arrest and a citation that a packet lists, and a packet that stays and lists it stops the order (CourtOrderRemoval.PacketsOfRecordsAsync).
        Row("CaseFilingDisclosedItems", CourtOrderStoreClass.PartOf, Cases).GoesWith("FilingId", "CaseFilings")
            .Stops("ItemId", "Narratives", "CaseActivities").GoesWith("ItemId", "Attachments", "Mugshots", "Arrests", "Citations"),

        // ---- Part of a name record ----
        Row("NameMerges", CourtOrderStoreClass.PartOf, Names, "Reason", "UnmergeReason").GoesWith("SurvivorNameId").GoesWith("RetiredNameId"),
        Row("NameMergeEntries", CourtOrderStoreClass.PartOf, Names, "PreviousValue", "MergedValue")
            .GoesWith("MergeId", "NameMerges").GoesWith("ItemId", NameDetails),
        Row("NameProposedUpdates", CourtOrderStoreClass.PartOf, Names, "Values").GoesWith("NameId"),
        // Of names that stay, a pair a removed detail made goes too, and the merges forget what they were matched on (MatchesOfRemovedDetails).
        Row("NameDuplicateCandidates", CourtOrderStoreClass.PartOf, Names).GoesWith("FirstNameId").GoesWith("SecondNameId"),

        // ---- Part of the report it states (its source kind and id) ----
        Row("NibrsReportStates", CourtOrderStoreClass.PartOf, null, "ChangeSummary").GoesWith("SourceId", Reports),

        // ---- Details that record the report they were learned from ----
        Row("NameAliases", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameAdditionalDatesOfBirth", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameIdentifiers", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameAddresses", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameEmails", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameEmployers", CourtOrderStoreClass.SourcedDetail, Names)
            .GoesWith("NameId").GoesWith("SourceOwnerId", Reports).RefersTo("EmployerNameId"),
        // An organization's contact (roadmap 1.13, D21): learned from an expunged report, it goes with the report; kept, it
        // is a reference that keeps the contact's own name record, as a vehicle's person link is (A7).
        Row("NameOrganizationContacts", CourtOrderStoreClass.SourcedDetail, Names)
            .GoesWith("NameId").GoesWith("SourceOwnerId", Reports).RefersTo("ContactNameId"),
        Row("NameScarsMarksTattoos", CourtOrderStoreClass.SourcedDetail, Names, "Description").GoesWith("NameId").GoesWith("SourceOwnerId", Reports),
        Row("NameDescriptorHistory", CourtOrderStoreClass.SourcedDetail, Names).GoesWith("SubjectId").GoesWith("SourceOwnerId", Reports),
        // What a name record and its details said before (roadmap 1.29, D15): a fact goes with its record, with either report that gave it, with the detail
        // row, the merge or the proposal it came from, and with the name it refers to. A clerk is asked about one alone only in a mistaken identity, where a
        // detail of somebody else's has another source since (CourtOrderPastDetails).
        Row("IndexFacts", CourtOrderStoreClass.SourcedDetail, Names, "Text", "Label", "DateAsWritten", "InErrorReason")
            .GoesWith("SubjectId").GoesWith("SourceOwnerId", Reports).GoesWith("AlsoSourceOwnerId", Reports).GoesWith("ItemId", NameDetails)
            .GoesWith("MergeId", "NameMerges").GoesWith("ProposalId", "NameProposedUpdates").GoesWith("RefersToNameId", Names)
            .Empties("CorrectsFactId", null, "IndexFacts"),
        Row("VehiclePersonLinks", CourtOrderStoreClass.SourcedDetail, "Vehicles")
            .GoesWith("VehicleId").GoesWith("SourceOwnerId", Reports).RefersTo("NameId"),

        // ---- Links ----
        Row("IncidentArrestLinks", CourtOrderStoreClass.Link).GoesWith("IncidentId", Incidents).GoesWith("ArrestId", Arrests),
        Row("IncidentCitationLinks", CourtOrderStoreClass.Link).GoesWith("IncidentId", Incidents).GoesWith("CitationId", Citations),
        // A report and the dispatch call it was started from (roadmap 1G.0, D12): it joins the two and goes when either goes.
        Row("CallIncidentLinks", CourtOrderStoreClass.Link).GoesWith("IncidentId", Incidents).GoesWith("CallId", "CallsForService"),
        Row("NameInvolvements", CourtOrderStoreClass.Link, null, "DescriptionAtTime").GoesWith("OwnerId", Reports).RefersTo("NameId"),
        Row("LocationInvolvements", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports),
        // The area each report is in, and what that was before a re-derive (roadmap 1.12, D30): the report's place and day, so they go with it.
        Row("ReportAreaStamps", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports),
        Row("ReportAreaStampHistory", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports),
        Row("PropertyInvolvements", CourtOrderStoreClass.Link, null, "Remarks", "Description").GoesWith("OwnerId", Reports).RefersTo("OwnerNameId"),
        Row("PropertyInvolvementDrugs", CourtOrderStoreClass.Link).GoesWith("PropertyInvolvementId", "PropertyInvolvements"),
        Row("PropertyReportItemNumbers", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports),
        Row("VehicleInvolvements", CourtOrderStoreClass.Link, null, "Damage", "Remarks", "Features")
            .GoesWith("OwnerId", Reports).RefersTo("DriverNameId").RefersTo("OwnerNameId"),
        Row("ReportVehicleNumbers", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports),
        Row("MugshotLinks", CourtOrderStoreClass.Link).GoesWith("OwnerId", Arrests, Names).GoesWith("MugshotId", "Mugshots"),
        Row("NarrativeLinks", CourtOrderStoreClass.Link).GoesWith("OwnerId", Reports).GoesWith("NarrativeId", "Narratives"),
        Row("SupplementReviews", CourtOrderStoreClass.Link, null, "Comments").GoesWith("NarrativeLinkId", "NarrativeLinks"),
        Row("SupplementWriters", CourtOrderStoreClass.Link).GoesWith("NarrativeLinkId", "NarrativeLinks"),
        Row("ReleaseRequestRecordLinks", CourtOrderStoreClass.Link).GoesWith("RecordId", Reports).GoesWith("RequestId", "ReleaseRequests"),

        // ---- Shared ----
        Row("Narratives", CourtOrderStoreClass.Shared, null, "Title", "Content").By(CourtOrderStoreEffect.DeletedWithLastLink),
        Row("Mugshots", CourtOrderStoreClass.Shared).By(CourtOrderStoreEffect.DeletedWithLastLink),
        // Files on records (1.8, D27): an attachment lives while its owner lives; the file under its StorageKey goes with the row.
        Row("Attachments", CourtOrderStoreClass.Shared, null, "Title", "Description", "OriginalFileName", "RemovedReason")
            .GoesWith("OwnerId", Incidents, Arrests, Citations, Cases, Names, "Locations", "PropertyItems", "Vehicles"),

        // ---- Read models ----
        Row("ArrestReadModels", CourtOrderStoreClass.Copy, Arrests).GoesWith("Id"),
        Row("CitationReadModels", CourtOrderStoreClass.Copy, Citations).GoesWith("Id"),
        Row("IncidentReadModels", CourtOrderStoreClass.Copy, Incidents).GoesWith("Id"),
        Row("CaseReadModels", CourtOrderStoreClass.Copy, Cases).GoesWith("Id").GoesWith("IncidentId", Incidents),
        Row("NameReadModels", CourtOrderStoreClass.Copy, Names).GoesWith("Id"),
        Row("NameMatchKeyReadModels", CourtOrderStoreClass.Copy, Names).GoesWith("NameId"),
        Row("MugshotReadModels", CourtOrderStoreClass.Copy, "Mugshots").GoesWith("Id"),
        Row("MugshotLinkReadModels", CourtOrderStoreClass.Copy, "MugshotLinks")
            .GoesWith("Id").GoesWith("MugshotId", "Mugshots").GoesWith("OwnerId", Arrests, Names),
        Row("NarrativeReadModels", CourtOrderStoreClass.Copy, "Narratives").GoesWith("Id"),
        Row("NarrativeLinkReadModels", CourtOrderStoreClass.Copy, "NarrativeLinks")
            .GoesWith("Id").GoesWith("NarrativeId", "Narratives").GoesWith("OwnerId", Reports),
        Row("IncidentArrestLinkReadModels", CourtOrderStoreClass.Copy, "IncidentArrestLinks")
            .GoesWith("Id").GoesWith("IncidentId", Incidents).GoesWith("ArrestId", Arrests),
        Row("IncidentCitationLinkReadModels", CourtOrderStoreClass.Copy, "IncidentCitationLinks")
            .GoesWith("Id").GoesWith("IncidentId", Incidents).GoesWith("CitationId", Citations),
        Row("InvolvementReadModels", CourtOrderStoreClass.Copy, "NameInvolvements")
            .GoesWith("Id", "NameInvolvements", "LocationInvolvements", "PropertyInvolvements", "VehicleInvolvements").GoesWith("OwnerId", Reports),
        Row("LocationReadModels", CourtOrderStoreClass.Copy, "Locations").GoesWith("Id"),
        Row("PropertyItemReadModels", CourtOrderStoreClass.Copy, "PropertyItems").GoesWith("Id"),
        Row("VehicleReadModels", CourtOrderStoreClass.Copy, "Vehicles").GoesWith("Id"),
        Row("FieldContactReadModels", CourtOrderStoreClass.Copy, "FieldContacts").GoesWith("Id"),

        // ---- Report facts (roadmap 1.21, D13 and D33): copies the fact builder writes from the records ----
        Row("IncidentFacts", CourtOrderStoreClass.Copy, Incidents).GoesWith("IncidentId"),
        Row("OffenseFacts", CourtOrderStoreClass.Copy, Incidents).GoesWith("IncidentId"),
        Row("VictimFacts", CourtOrderStoreClass.Copy, Incidents).GoesWith("IncidentId"),
        Row("ClearanceFacts", CourtOrderStoreClass.Copy, Incidents).GoesWith("IncidentId").GoesWith("SourceId", Arrests, Citations),
        Row("ArrestFacts", CourtOrderStoreClass.Copy, Arrests).GoesWith("ArrestId"),
        Row("ArrestChargeFacts", CourtOrderStoreClass.Copy, Arrests).GoesWith("ArrestId"),
        Row("CitationFacts", CourtOrderStoreClass.Copy, Citations).GoesWith("CitationId"),
        Row("ViolationFacts", CourtOrderStoreClass.Copy, Citations).GoesWith("CitationId"),
        Row("CaseFacts", CourtOrderStoreClass.Copy, Cases).GoesWith("CaseId").GoesWith("IncidentId", Incidents),
        Row("ReportFactAreas", CourtOrderStoreClass.Copy, "ReportAreaStamps").GoesWith("RecordId", Reports),

        // ---- Logs ----
        Row("OutboxMessages", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.Searched),
        Row("DeadLetterMessages", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.Searched),
        Row("AuditTrailEntries", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.Emptied),
        Row("AuditEntrySubjects", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.Emptied),
        // A letter to a requester is an output of the request (roadmap 3.4), so its row goes when the person's own request does.
        // So does the row of a print of one evidence item, or of one request to dispose of evidence, that an order takes away (1.20 PR 4d).
        Row("RecordOutputs", CourtOrderStoreClass.Log).GoesWith("SubjectId", [.. Subjects, "ReleaseRequests", "EvidenceItems", "EvidenceDispositionRequests"]),
        // Which evidence items, storage locations and custody events a print of several covers (1.11 PR 7a): ids only. The row of an item
        // or an event that goes, goes; the print's own row stays with what it counted.
        Row("RecordOutputSubjects", CourtOrderStoreClass.Log).GoesWith("RecordOutputId", "RecordOutputs").Stops("RecordId", Subjects)
            .GoesWith("RecordId", "EvidenceItems", "EvidenceCustodyEvents"),
        // Record ids waiting to be built; worked off and deleted.
        Row("ReportFactsQueue", CourtOrderStoreClass.Log).GoesWith("RecordId", Subjects),
        // Saved locations waiting to be placed in their areas again (1.12 PR 5b); worked off within seconds and deleted.
        Row("AreaWorkQueue", CourtOrderStoreClass.Log).GoesWith("LocationId", "Locations"),
        // Agencies waiting for the NIBRS re-check after a setting change (1.15 PR 5a); no record named, deleted once re-checked.
        Row("NibrsRecheckQueue", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.LeftAlone),
        // Refused attempts waiting for their restricted-record audit row (1.3, D22; #505); decided within seconds and deleted.
        Row("RestrictedRefusalChecks", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.LeftAlone),

        // ---- What was sent ----
        Row("CaseFilingPackets", CourtOrderStoreClass.Sent, "CaseFilings").GoesWith("FilingId").GoesWith("CaseId", Cases),
        Row("CaseFilingExports", CourtOrderStoreClass.Sent, "CaseFilings").GoesWith("FilingId").GoesWith("CaseId", Cases).GoesWith("IncidentId", Incidents),
        Row("ReleaseCopies", CourtOrderStoreClass.Sent).GoesWith("RecordId", Reports).GoesWith("RequestId", "ReleaseRequests"),
        Row("ReleaseCopyDecisions", CourtOrderStoreClass.Sent, "ReleaseCopies").GoesWith("CopyId"),
        Row("ReleaseCopyConfirmations", CourtOrderStoreClass.Sent, "ReleaseCopies").GoesWith("CopyId"),
        Row("ReleaseCopyPreparers", CourtOrderStoreClass.Sent, "ReleaseCopies").GoesWith("CopyId"),
        Row("ReleaseCopyFiles", CourtOrderStoreClass.Sent, "ReleaseCopies").GoesWith("CopyId"),
        // The media blotter and public statistics (roadmap 1.21, D40): prepared as 1.19's copies are, and stored as they left.
        // An issued blotter names its records (IssuedPublicOutputRecords), so an order's list of copies that left finds it
        // (3.3 D30).
        Row("PreparedPublicOutputs", CourtOrderStoreClass.Sent).By(CourtOrderStoreEffect.PublicOutputs),
        Row("PreparedPublicOutputDecisions", CourtOrderStoreClass.Sent, "PreparedPublicOutputs").GoesWith("PreparedOutputId").By(CourtOrderStoreEffect.PublicOutputs),
        Row("IssuedPublicOutputs", CourtOrderStoreClass.Sent).By(CourtOrderStoreEffect.PublicOutputs),
        Row("IssuedPublicOutputRecords", CourtOrderStoreClass.Sent, "IssuedPublicOutputs").GoesWith("RecordId", Reports).GoesWith("IssuedOutputId"),
        Row("IssuedPublicOutputFiles", CourtOrderStoreClass.Sent, "IssuedPublicOutputs").GoesWith("IssuedOutputId").By(CourtOrderStoreEffect.PublicOutputs),
        // The monthly NIBRS submission (roadmap 1.15, D24): what was sent to the state program, kept unchanged for the FBI's
        // two-year database, and what the state answered. Whether an expunction reaches a sent file is 3.3's open question 4.
        // The state's message on a result line is the state's own prose; an item's hold reasons are listed for review as a
        // report state's change summary is.
        Row("NibrsSubmissions", CourtOrderStoreClass.Sent).By(CourtOrderStoreEffect.StateReports),
        Row("NibrsSubmissionItems", CourtOrderStoreClass.Sent, "NibrsSubmissions", "HoldReasons").GoesWith("SubmissionId").By(CourtOrderStoreEffect.StateReports),
        Row("NibrsSubmissionFiles", CourtOrderStoreClass.Sent, "NibrsSubmissions").GoesWith("SubmissionId").By(CourtOrderStoreEffect.NotCleared),
        Row("NibrsSubmissionResponses", CourtOrderStoreClass.Sent, "NibrsSubmissions").GoesWith("SubmissionId").By(CourtOrderStoreEffect.NotCleared),
        Row("NibrsSubmissionResults", CourtOrderStoreClass.Sent, "NibrsSubmissions", "Message").GoesWith("SubmissionId").By(CourtOrderStoreEffect.StateReports),
        // The interface engine's ledger (roadmap 1G.0 PR 12a, D33, D38): what it sent of a record to another system, or held back, and
        // which people a message named. Codes and our field names, never what a field said. An order's list of copies that left is read
        // from it before the rows go (3.3 D30). A person's name record does not wait for it: the row goes with the name.
        Row("InterfaceLedgerEntries", CourtOrderStoreClass.Sent).GoesWith("RecordId", Subjects),
        Row("InterfaceLedgerPeople", CourtOrderStoreClass.Sent, "InterfaceLedgerEntries").GoesWith("EntryId").GoesWith("NameId", Names),
        // What each of those messages said (1G.0 PR 12b, D32), encrypted. It goes with the record, and with a person the ledger says it named; an order
        // that leaves the record and changes what it says of a person takes it too, since it says what the record said before.
        Row("InterfaceSentContents", CourtOrderStoreClass.Sent).GoesWith("RecordId", Subjects),

        // ---- Index entries that are not the person ----
        new("Locations", CourtOrderStoreClass.Index),
        Row("LocationPlaceNames", CourtOrderStoreClass.Index, "Locations").GoesWith("LocationId"),
        // Which beat or district each agency's map puts it in (1.12, D18, D30): worked out from the place, never from a report.
        Row("LocationAreaAssignments", CourtOrderStoreClass.Index, "Locations").GoesWith("LocationId"),
        // An agency's hazard notes on it (1.12, D17, D30): about the premises, so a note stays, without the report it was learned from. What was typed on it, and
        // why it was taken off, can name the person of that report and is read (PR 10d); so are the words beside a vehicle's status.
        Row("PremiseNotes", CourtOrderStoreClass.Index, "Locations", "Remarks", "RemovedReason").GoesWith("LocationId").Empties("SourceOwnerId", "SourceOwnerType", Reports),
        new("PropertyItems", CourtOrderStoreClass.Index),
        Row("Vehicles", CourtOrderStoreClass.Index).Empties("CreatedFromOwnerId", "CreatedFromOwnerType", Reports),
        Row("VehiclePlates", CourtOrderStoreClass.Index, "Vehicles").GoesWith("VehicleId").Empties("SourceOwnerId", "SourceOwnerType", Reports),
        Row("VehicleStatusEntries", CourtOrderStoreClass.Index, "Vehicles", "Remarks", "RemovedReason").GoesWith("VehicleId").Empties("SourceOwnerId", "SourceOwnerType", Reports)
            .StaysClosedBy("IsFromSealedReport"),

        // ---- Other records that can name the person ----
        Row("ProtectionOrders", CourtOrderStoreClass.OtherRecord, null, "OtherTerms", "DeleteReason")
            .Empties("ArrestId", null, Arrests).Empties("IncidentId", null, Incidents),
        Row("ProtectionOrderParties", CourtOrderStoreClass.OtherRecord, "ProtectionOrders").GoesWith("ProtectionOrderId").RefersTo("NameId"),
        Row("ProtectionOrderProtectedContacts", CourtOrderStoreClass.OtherRecord, "ProtectionOrders").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderPlaces", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Description").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderConditionLines", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Details").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderCustodyNotices", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderExpiryChanges", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderModifications", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Summary").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderRelatedOrders", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderServiceEntries", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Notes").GoesWith("ProtectionOrderId"),
        Row("ProtectionOrderTerminations", CourtOrderStoreClass.OtherRecord, "ProtectionOrders", "Note").GoesWith("ProtectionOrderId"),
        // An evidence item and its chain of custody (roadmap 1.11, D28): records of their own that can name a person (the notes,
        // the intake copy's description, a reason, an outside party's person) and are not a scope line. An item goes with the report it
        // was taken in on, and its chain with it, through the checked exemption of D6 (roadmap 1.20 PR 4d), once the physical item is
        // dealt with: the removal refuses one still in custody. Every agency user an event names is kept by name in it (owner, 9 December 2026).
        Row("EvidenceItems", CourtOrderStoreClass.OtherRecord, null, "Notes", "Description", "HolderPartyPersonName").GoesWith("OwnerId", Reports),
        Row("EvidenceCustodyEvents", CourtOrderStoreClass.OtherRecord, "EvidenceItems", "Reason", "FromPartyPersonName", "ToPartyPersonName", "RecipientName", "ReceivedByName")
            // An event names the request it was recorded for. A request goes only with the last item that ever had a place on it, so every
            // event that names it is going with its own item: one that stayed would be an event the request's removal leaves pointing nowhere.
            .GoesWith("EvidenceItemId").Stops("DispositionRequestId", "EvidenceDispositionRequests"),
        // A field contact (roadmap 1.17, D27) names the people on it, whom an order can cover ("all records relating to the
        // person"). It is not a scope line yet, so these entries say where it holds a person and typed text; whoever disposes of
        // a contact (D20) walks them too. The candidate search lists the contacts that name the person beside the warrants, to
        // be set aside or handled by hand.
        new("FieldContacts", CourtOrderStoreClass.OtherRecord, null, "LocationDetail", "LegalBasis", "Narrative", "ReturnReason", "DeleteReason"),
        Row("FieldContactPersons", CourtOrderStoreClass.OtherRecord, "FieldContacts", "DescriptionAtTime")
            .GoesWith("FieldContactId").RefersTo("NameId"),
        Row("FieldContactVehicles", CourtOrderStoreClass.OtherRecord, "FieldContacts", "Description", "Features").GoesWith("FieldContactId"),
        Row("FieldContactActions", CourtOrderStoreClass.OtherRecord, "FieldContacts", "Basis").GoesWith("FieldContactId"),
        Row("FieldContactLinks", CourtOrderStoreClass.OtherRecord, "FieldContacts").GoesWith("FieldContactId").GoesWith("RecordId", Reports),
        // What keeps a contact past its retention period (roadmap 1.17, D19): why, as typed.
        Row("FieldContactHolds", CourtOrderStoreClass.OtherRecord, "FieldContacts", "Reason", "ReleaseReason").GoesWith("FieldContactId"),
        // The disposals of expired contacts (roadmap 1.17, D20): the schedule item and the reason as typed, and the contacts by number. A contact
        // an order takes away leaves the proposal it is on, which then has to be made again.
        new("FieldContactDisposals", CourtOrderStoreClass.OtherRecord, null, "ScheduleItem", "Reason"),
        Row("FieldContactDisposalLines", CourtOrderStoreClass.OtherRecord, "FieldContactDisposals").GoesWith("DisposalId").GoesWith("FieldContactId", "FieldContacts"),
        // What a stop's officer answered about its driver (roadmap 1.17, A2): codes, and two short texts that can describe a person.
        Row("FieldContactStopData", CourtOrderStoreClass.OtherRecord, "FieldContacts", "ContrabandDescription", "OffenseText").GoesWith("FieldContactId"),
        // A count of a storage location (roadmap 1.11, D19) names no person but the agency's users; its lines name evidence items by
        // id and tag, so an item 3.3's executor takes away takes its lines with it, through the same checked exemption. The count
        // stays, with the number it expected.
        new("EvidenceInventories", CourtOrderStoreClass.OtherRecord, null, "CancelReason"),
        Row("EvidenceInventoryLines", CourtOrderStoreClass.OtherRecord, "EvidenceInventories")
            .GoesWith("EvidenceInventoryId").GoesWith("EvidenceItemId", "EvidenceItems"),
        // A hold on evidence and what ended it (roadmap 1.11, D11) name an item or a report by id, and a cause number and typed words
        // that can be the person's. They are inserted once and never deleted, as the chain of custody is: one goes with the report or
        // the item it names, through the exemption that takes the chain (PR 4d). What such a hold kept in custody refuses the order
        // before that (CourtOrderEvidence).
        Row("EvidenceHolds", CourtOrderStoreClass.OtherRecord, null, "Note", "OrderNumber")
            .GoesWith("OwnerId", Reports).GoesWith("EvidenceItemId", "EvidenceItems"),
        Row("EvidenceHoldReleases", CourtOrderStoreClass.OtherRecord, null, "Reason", "Reference")
            .GoesWith("OwnerId", Reports).GoesWith("EvidenceHoldId", "EvidenceHolds").GoesWith("EvidenceItemId", "EvidenceItems"),
        // A request to dispose of evidence (roadmap 1.11, D14) names no report: its items name evidence items by id, and its typed words can
        // name a person. Its terms can name the court order that is their basis, which the register never deletes. Insert-only or never
        // deleted, as the chain of custody is: what is on it of a removed item goes with the item, through the exemption that takes the chain,
        // and the request goes whole, with its terms, when its last item does (PR 4d; CourtOrderRemoval.TakeEvidenceRequestsAsync).
        // A return names whom the items go back to (D17), by their name record and by name: that record is not removed while a request that stays holds it.
        Row("EvidenceDispositionRequests", CourtOrderStoreClass.OtherRecord, null, "CancelReason").RefersTo("RecipientNameId")
            .By(CourtOrderStoreEffect.DeletedWithLastLink),
        Row("EvidenceDispositionTerms", CourtOrderStoreClass.OtherRecord, "EvidenceDispositionRequests",
                "Reason", "PartyReference", "OrderNumber", "OrderCondition", "RecipientName", "RelinkReason")
            .GoesWith("EvidenceDispositionRequestId").RefersTo("RecipientNameId"),
        Row("EvidenceDispositionItems", CourtOrderStoreClass.OtherRecord, "EvidenceDispositionRequests")
            .GoesWith("EvidenceDispositionRequestId").GoesWith("EvidenceItemId", "EvidenceItems"),
        Row("EvidenceSignOffs", CourtOrderStoreClass.OtherRecord, "EvidenceDispositionRequests", "DocumentReference")
            .GoesWith("EvidenceDispositionRequestId").GoesWith("EvidenceItemId", "EvidenceItems"),
        Row("EvidenceDispositionDecisions", CourtOrderStoreClass.OtherRecord, "EvidenceDispositionRequests", "Note")
            .GoesWith("EvidenceDispositionRequestId").GoesWith("EvidenceItemId", "EvidenceItems"),
        Row("EvidenceDispositionOutcomes", CourtOrderStoreClass.OtherRecord, "EvidenceDispositionRequests")
            .GoesWith("EvidenceDispositionRequestId").GoesWith("EvidenceItemId", "EvidenceItems").GoesWith("EvidenceCustodyEventId", "EvidenceCustodyEvents"),
        // A warrant (roadmap 1.16) names its subject and can be the warrant an expunged arrest was made on. It is not a
        // scope line yet, so it counts as a reference to the name record and its free text is reviewed.
        Row("Warrants", CourtOrderStoreClass.OtherRecord, null, "Notes", "BondNote", "CautionNote", "SealedReason", "DeleteReason")
            .RefersTo("SubjectNameId").Empties("IncidentId", null, Incidents).Empties("CitationId", null, Citations).Empties("CaseId", null, Cases),
        Row("WarrantCharges", CourtOrderStoreClass.OtherRecord, "Warrants").GoesWith("WarrantId"),
        Row("WarrantCautionLines", CourtOrderStoreClass.OtherRecord, "Warrants").GoesWith("WarrantId"),
        Row("WarrantConfirmations", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantLocates", CourtOrderStoreClass.OtherRecord, "Warrants", "Pickup", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantSecondPartyChecks", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantServiceAttempts", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantServices", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason")
            .GoesWith("WarrantId").Empties("ArrestId", null, Arrests),
        Row("WarrantStateFileEntries", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantStatusEntries", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        Row("WarrantSubjectRelinks", CourtOrderStoreClass.OtherRecord, "Warrants", "Reason", "WithdrawReason")
            .GoesWith("WarrantId").RefersTo("FromNameId").RefersTo("ToNameId"),
        Row("WarrantValidations", CourtOrderStoreClass.OtherRecord, "Warrants", "Note", "WithdrawReason").GoesWith("WarrantId"),
        new("ReleaseRequests", CourtOrderStoreClass.OtherRecord, null, "Description", "ClosingSummary"),
        // Dispatch's calls for service (roadmap 1G.0 PR 5a, D11, D12, D36). A call is its own record, not a part of the report
        // written from it: its address, units and remarks can still tell of an expunged event. The slice that carries an order out
        // reaches it through its link to the report (CallIncidentLinks). The caller and the remarks are encrypted, in a table of their own.
        new("CallsForService", CourtOrderStoreClass.OtherRecord, null, "Units", "Officers"),
        Row("CallRemarks", CourtOrderStoreClass.OtherRecord, "CallsForService", "Protected").GoesWith("CallId"),
        // What a call proposed for a report (1G.0 PR 5b, D14): the call's number, times and address again, as text in one column, and
        // never the caller or the remarks. The one that made a report, or is a change to it, is about that report and goes with it;
        // the call stays. Which message a report came from is a part of the report (InterfaceRecordSources, D15).
        Row("InterfaceSuggestions", CourtOrderStoreClass.OtherRecord, "CallsForService", "ProposedJson")
            .GoesWith("CallId").GoesWith("RecordId", Reports),
        Row("InterfaceRecordSources", CourtOrderStoreClass.PartOf, Incidents, "ChangesJson")
            .GoesWith("RecordId", Reports).GoesWith("SuggestionId", "InterfaceSuggestions"),
        // What the engine decided about a suggestion (1G.0 PR 23, A9): a kind, a position, an outcome and a reason of a fixed list, and
        // no value of the message. It tells that the suggestion existed, so it goes with it (the database deletes it with its suggestion).
        Row("InterfaceAcceptanceDecisions", CourtOrderStoreClass.OtherRecord, "InterfaceSuggestions").GoesWith("SuggestionId", "InterfaceSuggestions"),
        Row("ReleaseRequestEntries", CourtOrderStoreClass.OtherRecord, "ReleaseRequests", "Note").GoesWith("RequestId"),
        // Letters to a request's requester (roadmap 3.4): what was sent about the request, and the file as drawn. A letter names no
        // report, so a report's removal does not take it along; it goes with its request, and what the clerk typed on it is read. Once
        // any of that is redacted, the file as drawn goes (CourtOrderRemoval.TakeCopiesOfTextsAsync).
        Row("ReleaseLetters", CourtOrderStoreClass.OtherRecord, "ReleaseRequests",
            "RecipientName", "Address", "About", "Body", "Determination", "DiscardReason").GoesWith("RequestId"),
        Row("ReleaseLetterFiles", CourtOrderStoreClass.OtherRecord, "ReleaseLetters").GoesWith("LetterId"),
        // What a request costs (roadmap 3.4): its statements with their lines, and what was paid. They name no report and go with
        // their request; what the clerk typed on them is read. A statement letter prints its estimate's typed words, so its file
        // goes once any of them is redacted (CourtOrderRemoval.TakeCopiesOfTextsAsync).
        Row("ReleaseFeeStatements", CourtOrderStoreClass.OtherRecord, "ReleaseRequests", "LessCostlyWay", "Reason", "WaiverReason").GoesWith("RequestId"),
        Row("ReleaseFeeLines", CourtOrderStoreClass.OtherRecord, "ReleaseFeeStatements", "Note").GoesWith("StatementId"),
        Row("ReleasePayments", CourtOrderStoreClass.OtherRecord, "ReleaseRequests", "PayerName", "Note", "ReceiptNumber", "ReversalReason").GoesWith("RequestId"),

        // ---- The register itself ----
        new("CourtOrders", CourtOrderStoreClass.Register),
        new("CourtOrderMatters", CourtOrderStoreClass.Register, "CourtOrders"),
        new("CourtOrderScopeLines", CourtOrderStoreClass.Register, "CourtOrders"),
        // Which entries of a person's on a report a line takes off it (PR 5b): ids that name nothing any more once it is carried out.
        new("CourtOrderLineInvolvements", CourtOrderStoreClass.Register, "CourtOrderScopeLines"),
        // What was decided of each detail learned from a record a wrongly named person is taken off (PR 8a): the row's id, the decision and a digest.
        new("CourtOrderLineRowDecisions", CourtOrderStoreClass.Register, "CourtOrderScopeLines"),
        // What a sealing order cleared from a name that others still see, kept for its lift (B7): the person's own number or words. It goes with the
        // name record when an order removes that, whichever order's line holds it.
        Row("CourtOrderLineNameFields", CourtOrderStoreClass.Register, "CourtOrderScopeLines").GoesWith("NameId", Names).By(CourtOrderStoreEffect.Deleted),
        new("CourtOrderSetAsides", CourtOrderStoreClass.Register, "CourtOrders"),
        // Whom each print under an inspection order was made for (PR 7c): kept with that order, which only a custodian finds, until it is left with no
        // record and forgets its person (B11 (4), PR 10b).
        new("CourtOrderInspectionPrints", CourtOrderStoreClass.Register, "CourtOrders"),
        new("CourtOrderLifts", CourtOrderStoreClass.Register, "CourtOrders"),
        // Which letters went, when and how (PR 10a): kept when the order is reduced.
        new("CourtOrderLetters", CourtOrderStoreClass.Register, "CourtOrders"),
        // What carrying an order out leaves on it (1.20 PR 4b): the rows cleared per table (D27), the copies that left the
        // agency (D30), which name an incident only while it is there to be opened, and the files still to delete (D31).
        new("CourtOrderStoreCounts", CourtOrderStoreClass.Register, "CourtOrders"),
        Row("CourtOrderCopiesLeft", CourtOrderStoreClass.Register, "CourtOrders").Empties("OfIncidentId", null, Incidents).StaysClosedBy("IsOfSealedRecord"),
        new("CourtOrderPendingFiles", CourtOrderStoreClass.Register, "CourtOrders"),
        // What was decided about each text of a record that stays (PR 5a): ids and positions, never a text.
        new("CourtOrderTextReviews", CourtOrderStoreClass.Register, "CourtOrders"),

        // ---- Nothing about a subject ----
        new("Charges", CourtOrderStoreClass.NoPersonData),
        new("PicklistItems", CourtOrderStoreClass.NoPersonData),
        // One row, which says when this database began to keep past values (roadmap 1.29, D5).
        new("IndexFactState", CourtOrderStoreClass.NoPersonData),
        // An agency's own opening and closing of each kind of letter to a requester (roadmap 3.4): its wording, of no person.
        new("ReleaseLetterWordings", CourtOrderStoreClass.NoPersonData),
        new("PicklistSettings", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionPicklists", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionPicklistItems", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionPicklistCopies", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionConfigurations", CourtOrderStoreClass.NoPersonData),
        new("JurisdictionSettings", CourtOrderStoreClass.NoPersonData),
        new("AgencyConfigurations", CourtOrderStoreClass.NoPersonData),
        new("AgencyRoles", CourtOrderStoreClass.NoPersonData),
        new("AgencyRoleSettings", CourtOrderStoreClass.NoPersonData),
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
        // An agency's "What happened?" list (4.13 entry by type): an administrator's words on a list of choices, no fact of a record.
        new("ReportEntryTypes", CourtOrderStoreClass.NoPersonData),
        // A region's, a role's and a person's (3.11, D32), under the same rule, and which of them each hides (ids alone).
        new("LayerNarrativeTemplates", CourtOrderStoreClass.NoPersonData),
        new("HiddenNarrativeTemplates", CourtOrderStoreClass.NoPersonData),
        // An agency's shorthand for charges and the charges it moved up (post-MVP item 11): words, statute sections and codes
        // of the charge catalog, never a record. How often a charge is used is counted in memory and stored nowhere.
        new("ChargeSearchEntries", CourtOrderStoreClass.NoPersonData),
        // The fields an agency added to its reports (4.11) and their wordings: what each asks, never an answer. The page asks the
        // administrator who types a name or a line of help to keep people out of both.
        new("AddedFields", CourtOrderStoreClass.NoPersonData),
        new("AddedFieldVersions", CourtOrderStoreClass.NoPersonData),
        // The geofile (1.12, D14, D30): an agency's beats and districts, their boundaries and the street numbers in them. Places the
        // agency drew, never a record or who lives there; which location is in which is a table of its own, classed as the location's.
        new("AreaLayers", CourtOrderStoreClass.NoPersonData),
        new("AreaLayerVersions", CourtOrderStoreClass.NoPersonData),
        // That reports were given their areas of a layer, and of which days (D21, D22): no report, and why it was asked for is in the audit log alone.
        new("AreaStampRuns", CourtOrderStoreClass.NoPersonData),
        new("Areas", CourtOrderStoreClass.NoPersonData),
        new("AreaAddressRanges", CourtOrderStoreClass.NoPersonData),
        // An issued statistics table's figures (1.21, D40, D43): row and column keys and counts, never a record.
        new("IssuedPublicOutputCells", CourtOrderStoreClass.NoPersonData),
        // The one-time data steps the application has run at start-up (1.3 PR 4c, fourth part): a key and a time.
        new("CompletedDataSteps", CourtOrderStoreClass.NoPersonData),
        // The interface engine's connections and their history (roadmap 1G.0, D36): an agency's set-up of a connector, its
        // status and agreement, and who changed it when. The other party's name and who confirmed its kind are typed text
        // about an organization and an agency employee, never a record or a person in one.
        new("InterfaceConnections", CourtOrderStoreClass.NoPersonData),
        new("InterfaceConnectionChanges", CourtOrderStoreClass.NoPersonData),
        // What a connection accepts by itself, per kind of data (roadmap 1G.0 PR 22): positions, options and who set them.
        new("InterfaceConnectionAcceptances", CourtOrderStoreClass.NoPersonData),
        new("InterfaceAcceptanceBatches", CourtOrderStoreClass.NoPersonData),
        // The keys outside systems call in with (1G.0 PR 3): identifiers, hashes and dates of a system's credential, and who made it.
        new("InterfaceKeys", CourtOrderStoreClass.NoPersonData),
        // The interface engine's message store (1G.0, D8, D9, D32, D36): every message's row and its tries are a log, cleared
        // by their own rules (a test message after 7 days); the content of a received message is a log too, encrypted and
        // deleted after the agency's content period. What is sent keeps its content in a table of its own, class Sent (PR 12b).
        // The records a message is about are named in a table of their own, by type and id (InterfaceMessageRecords, D36, from
        // PR 5a): a log too, by which an order finds every message, and so every stored content, about a record it reaches. A
        // message's summary counts items and names our fields, and quotes nothing.
        Row("InterfaceMessages", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.LeftAlone),
        Row("InterfaceMessageAttempts", CourtOrderStoreClass.Log).GoesWith("MessageId", "InterfaceMessages"),
        Row("InterfaceMessageContents", CourtOrderStoreClass.Log).GoesWith("MessageId", "InterfaceMessages"),
        Row("InterfaceMessageRecords", CourtOrderStoreClass.Log).GoesWith("MessageId", "InterfaceMessages").Stops("RecordId", Subjects),
        // The rules that say what a connection is sent (1G.0 PR 12b): a trigger, a jail and names of our fields.
        new("InterfaceRules", CourtOrderStoreClass.NoPersonData),
        // Whether a connection's other system answers (1G.0 PR 12b, D27): counts, a cause and dates.
        new("InterfaceConnectionHealth", CourtOrderStoreClass.NoPersonData),
        new("InterfaceSigningSecrets", CourtOrderStoreClass.NoPersonData),
        // Where a record stands with a connection (1G.0 PR 12b, D21): ids, dates, a keyed digest of what was sent and the number the
        // other system answered with (one with a digit and no space, as SignedHttpsClient keeps it). It goes with the record.
        Row("InterfaceSendStates", CourtOrderStoreClass.Log).GoesWith("RecordId", Subjects),
        // State and national lookups (roadmap 1G.1, D7, D11, D20): the operators are employees of the agency. A lookup is a log of an employee's act: what was asked is
        // encrypted, each identifier in it is a keyed token, and nothing of an answer is there. An order leaves the row, which says who asked what kind of thing and when;
        // the emptying of what was asked about a person an order removes, found by the tokens, comes with the lookup log (D20), before anything can be asked.
        new("LookupOperators", CourtOrderStoreClass.NoPersonData),
        new("LookupOperatorChanges", CourtOrderStoreClass.NoPersonData),
        Row("Lookups", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.LeftAlone),
        Row("LookupSources", CourtOrderStoreClass.Log).GoesWith("LookupId", "Lookups"),
        Row("LookupTokens", CourtOrderStoreClass.Log).GoesWith("LookupId", "Lookups"),
        // The interface engine's mappings and crosswalks (1G.0 PR 4, D36): set-up. A mapping names fields and changes, with
        // constants an administrator typed; a crosswalk entry is a code of theirs and its answer, held only up to 100
        // characters (a longer value is not listed). An officer crosswalk (a later message type's) names users, as other
        // reference data does. Neither names a record or a person in one.
        new("InterfaceMappings", CourtOrderStoreClass.NoPersonData),
        new("InterfaceCrosswalkEntries", CourtOrderStoreClass.NoPersonData),
        // A mapping's sample (D32): a real export of the other system, a log of set-up: encrypted, and deleted when a mapping of
        // its type goes live or after 30 days. It names no record of ours.
        Row("InterfaceMappingSamples", CourtOrderStoreClass.Log).By(CourtOrderStoreEffect.LeftAlone),
    ];

    private static readonly IReadOnlyDictionary<string, CourtOrderStore> ByTable =
        All.ToDictionary(s => s.Table, StringComparer.Ordinal);

    /// <summary>The catalog row of <paramref name="table"/>, or null for a table that is not classified.</summary>
    public static CourtOrderStore? Find(string table) => ByTable.GetValueOrDefault(table);

    /// <summary>
    /// The changes whose audit message is the application's own words, statuses, counts and dates, and quotes nothing a person typed
    /// or that comes from a name. When a person is taken out of a record that stays, the record's change rows from before then lose
    /// their contents, and keep their message only when it is one of these (roadmap 3.3, "What each disposition does to every
    /// store"). Any other loses it too, so an event added later is safe before anybody lists it.
    /// </summary>
    public static readonly IReadOnlySet<string> PlainAuditMessages = new HashSet<string>(StringComparer.Ordinal)
    {
        "IncidentCreated", "IncidentDetailsUpdated", "IncidentStatusChanged", "IncidentReopened", "IncidentSoftDeleted", "IncidentRestored",
        "IncidentAmended", "IncidentRecordContentChanged", "IncidentLockAcquired", "IncidentLockReleased",
        "IncidentReviewSubmitted", "IncidentReviewWithdrawn", "IncidentReviewReturned", "IncidentReviewApproved",
        "IncidentReopenRequestApproved", "IncidentReopenRequestDeclined", "IncidentReopenRequestWithdrawn",
        "CallLinkedToIncident", "InterfaceSuggestionApplied", "InterfaceSuggestionUndone",
        "IncidentChargeLinked", "IncidentChargeUnlinked", "IncidentArrestLinkReportingChanged", "IncidentCitationLinkReportingChanged",
        "SupplementReviewSubmitted", "SupplementReviewWithdrawn", "SupplementReviewReturned", "SupplementReviewApproved",
        "ArrestCreated", "ArrestDetailsUpdated", "ArrestFinalized", "ArrestAmended", "ArrestSoftDeleted", "ArrestRestored",
        "ArrestReviewSubmitted", "ArrestReviewWithdrawn", "ArrestReviewReturned", "ArrestReviewApproved",
        "ArrestChargeLinked", "ArrestChargeChanged", "ArrestChargeUnlinked", "ArrestLinkedToIncident", "ArrestUnlinkedFromIncident",
        "CitationCreated", "CitationDetailsUpdated", "CitationIssued", "CitationSoftDeleted", "CitationRestored",
        "CitationChargeLinked", "CitationChargeUnlinked", "CitationLinkedToIncident", "CitationUnlinkedFromIncident",
        "CaseOpened", "CaseAssigned", "CaseUnassigned", "CaseScreened", "CaseActivityStruck", "CaseTaskChanged", "CaseTaskCompleted", "CaseTaskCancelled",
        "CaseFilingDrafted", "CaseFilingChanged", "CaseFilingDiscarded", "CaseFilingDisclosed", "CaseFilingPacketExported",
        "InvolvementLinked", "InvolvementUpdated", "InvolvementUnlinked", "PropertyInvolvementDetailsUpdated", "VehicleInvolvementDetailsUpdated",
        "ReportPersonDetailsUpdated", "ReportPersonSnapshotRefreshed", "ReportPropertySnapshotRefreshed", "ReportVehicleSnapshotRefreshed",
        "NarrativeCreated", "NarrativeContentUpdated", "NarrativeLinkedToOwner", "NarrativeUnlinkedFromOwner", "NarrativeSoftDeleted", "NarrativeRestored",
        "AttachmentDetailsChanged", "AttachmentRestored",
        "PropertyItemCreated", "PropertyItemDetailsUpdated", "PropertyItemSoftDeleted", "PropertyItemRestored",
        "VehicleCreated", "VehicleDetailsUpdated", "VehicleSoftDeleted", "VehicleRestored",
        "FieldContactCreated", "FieldContactSubmitted", "FieldContactReturned", "FieldContactReviewed", "FieldContactSoftDeleted", "FieldContactRestored",
        "FieldContactHoldPlaced", "FieldContactHoldReleased",
        "FieldContactDisposalProposed", "FieldContactDisposalConfirmed", "FieldContactDisposalWithdrawn",
    };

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
