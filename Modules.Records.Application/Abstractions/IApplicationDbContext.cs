using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Abstractions;

public interface IApplicationDbContext
{
    /// <summary>
    /// What the current user may see of the agency's records (roadmap 1.3). Every query over agency-owned records
    /// applies it with <c>WhereVisibleTo</c>; read it once per query.
    /// </summary>
    /// <remarks>
    /// Throws where nobody is signed in (a background service's scope), in system mode too: code that background work can reach asks
    /// <see cref="SystemAccess.IsActive"/> first, on a line of its own.
    /// </remarks>
    RecordAccess Access { get; }

    DbSet<Incident> Incidents { get; }
    /// <summary>Queryable that bypasses the global IsDeleted filter — use for rebuild/admin operations only.</summary>
    IQueryable<Incident> AllIncidentsWithDeleted { get; }
    DbSet<Arrest> Arrests { get; }
    DbSet<ArrestNameSnapshot> ArrestNameSnapshots { get; }
    DbSet<Citation> Citations { get; }
    DbSet<CitationNameSnapshot> CitationNameSnapshots { get; }
    DbSet<CitationOfficerProfile> CitationOfficerProfiles { get; }
    DbSet<CitationTexasDetails> CitationTexasDetails { get; }
    DbSet<CitationOffenseDetails> CitationOffenseDetails { get; }
    DbSet<CitationViolationFlag> CitationViolationFlags { get; }
    DbSet<CitationVehicle> CitationVehicles { get; }
    DbSet<Charge> Charges { get; }
    DbSet<Name> Names { get; }
    DbSet<Location> Locations { get; }

    /// <summary>The names each location is known by (roadmap 1.12, D6), the jurisdiction's; read with the location, whose first name is a column.</summary>
    DbSet<LocationPlaceName> LocationPlaceNames { get; }

    /// <summary>
    /// Each agency's hazard notes on places (roadmap 1.12, D17), behind the agency filter. Another agency's are read through
    /// <see cref="Locations.PremiseNotes.SharedPremiseNotes"/> alone, which asks what that agency shares.
    /// </summary>
    DbSet<PremiseNote> PremiseNotes { get; }
    DbSet<PropertyItem> PropertyItems { get; }
    DbSet<Vehicle> Vehicles { get; }
    DbSet<VehiclePlate> VehiclePlates { get; }
    DbSet<VehiclePersonLink> VehiclePersonLinks { get; }
    DbSet<VehicleStatusEntry> VehicleStatusEntries { get; }

    /// <summary>Which index vehicle each issued citation's vehicle is (roadmap 1.9, D16). Agency-owned.</summary>
    DbSet<CitationVehicleLink> CitationVehicleLinks { get; }
    DbSet<ProtectionOrder> ProtectionOrders { get; }
    DbSet<Warrant> Warrants { get; }
    DbSet<Mugshot> Mugshots { get; }
    DbSet<MugshotLink> MugshotLinks { get; }

    /// <summary>Files on records (roadmap 1.8).</summary>
    DbSet<Attachment> Attachments { get; }
    DbSet<Narrative> Narratives { get; }
    DbSet<NarrativeLink> NarrativeLinks { get; }
    DbSet<IncidentArrestLink> IncidentArrestLinks { get; }
    DbSet<IncidentCitationLink> IncidentCitationLinks { get; }
    DbSet<ArrestChargeLink> ArrestChargeLinks { get; }
    DbSet<ArrestTracking> ArrestTrackings { get; }
    DbSet<ArrestCustody> ArrestCustodies { get; }

    /// <summary>An arrest's probable cause affidavits and the kept PDF of each print (post-MVP item 12, PR 2).</summary>
    DbSet<ArrestAffidavit> ArrestAffidavits { get; }
    DbSet<ArrestAffidavitFile> ArrestAffidavitFiles { get; }
    DbSet<IncidentFamilyViolence> IncidentFamilyViolences { get; }
    DbSet<CitationChargeLink> CitationChargeLinks { get; }
    DbSet<IncidentChargeLink> IncidentChargeLinks { get; }
    DbSet<Case> Cases { get; }
    DbSet<CaseActivity> CaseActivities { get; }
    DbSet<CaseTask> CaseTasks { get; }
    DbSet<CaseSolvabilityAssessment> CaseSolvabilityAssessments { get; }
    DbSet<CaseFiling> CaseFilings { get; }
    DbSet<CaseFilingPacket> CaseFilingPackets { get; }
    DbSet<CaseFilingExport> CaseFilingExports { get; }
    /// <summary>The output log: every print and export (1.7).</summary>
    DbSet<RecordOutput> RecordOutputs { get; }
    /// <summary>The records each print of several covers (roadmap 1.11): labels' items and locations, a receipt's custody events.</summary>
    DbSet<RecordOutputSubject> RecordOutputSubjects => throw new NotSupportedException("This context has no output subjects.");
    /// <summary>What the state program holds of each NIBRS report (roadmap 1.2): accepted, changed since, or to delete.</summary>
    DbSet<NibrsReportState> NibrsReportStates { get; }

    /// <summary>NIBRS submissions (roadmap 1.15), their items owned; files, responses and result lines apart, so a list never reads the bytes.</summary>
    DbSet<NibrsSubmission> NibrsSubmissions => throw new NotSupportedException("This context has no NIBRS submissions.");

    DbSet<NibrsSubmissionStoredFile> NibrsSubmissionFiles => throw new NotSupportedException("This context has no NIBRS submissions.");

    DbSet<NibrsSubmissionResponse> NibrsSubmissionResponses => throw new NotSupportedException("This context has no NIBRS submissions.");

    DbSet<NibrsSubmissionResult> NibrsSubmissionResults => throw new NotSupportedException("This context has no NIBRS submissions.");

    /// <summary>Agencies whose accepted NIBRS reports wait for the background re-check after a setting change (roadmap 1.15 PR 5a).</summary>
    DbSet<Nibrs.Reports.NibrsRecheckQueueEntry> NibrsRecheckQueue => throw new NotSupportedException("This context has no NIBRS re-check queue.");
    /// <summary>The image each agency prints at the top of its reports (1.7).</summary>
    DbSet<AgencyPrintLogo> AgencyPrintLogos { get; }
    /// <summary>Public information requests (1.19).</summary>
    DbSet<ReleaseRequest> ReleaseRequests { get; }
    /// <summary>Custom reports' saved definitions (1.28, D25): never results. The default is for the application tests' contexts.</summary>
    DbSet<SavedReport> SavedReports => throw new NotSupportedException("This context has no saved reports.");
    /// <summary>An agency's narrative templates (2.4).</summary>
    DbSet<NarrativeTemplate> NarrativeTemplates => throw new NotSupportedException("This context has no narrative templates.");
    /// <summary>
    /// The narrative templates of a region, a role or a person (roadmap 3.11, D32). Read through <c>TemplateLayers</c>, which
    /// asks for one holder's: the filter on this table is the jurisdiction's alone.
    /// </summary>
    DbSet<LayerNarrativeTemplate> LayerNarrativeTemplates => throw new NotSupportedException("This context has no narrative templates.");
    /// <summary>Which narrative templates an agency, a role or a person hides (roadmap 3.11, D32), read the same way.</summary>
    DbSet<HiddenNarrativeTemplate> HiddenNarrativeTemplates => throw new NotSupportedException("This context has no narrative templates.");
    /// <summary>An agency's shorthand for charges and the charges it moved up (post-MVP item 11): no record, no person.</summary>
    DbSet<ChargeSearchEntry> ChargeSearchEntries => throw new NotSupportedException("This context has no charge search entries.");

    /// <summary>
    /// An agency's "What happened?" list (roadmap 4.13, entry by type). An aid to entry and nothing else (E5): only the files listed
    /// in <c>EntryTypeAccessTests</c> read it.
    /// </summary>
    DbSet<ReportEntryType> ReportEntryTypes => throw new NotSupportedException("This context has no entry types.");
    /// <summary>The fields an agency added to its reports (roadmap 4.11): their definitions, never an answer.</summary>
    DbSet<AddedField> AddedFields => throw new NotSupportedException("This context has no added fields.");
    /// <summary>Each added field's wordings, written only by the field's own methods.</summary>
    DbSet<AddedFieldVersion> AddedFieldVersions => throw new NotSupportedException("This context has no added fields.");

    /// <summary>The agency's area layers, their boundary versions and what each holds (roadmap 1.12, D14).</summary>
    DbSet<Modules.Records.Domain.Entities.Areas.AreaLayer> AreaLayers => throw new NotSupportedException("This context has no area layers.");

    DbSet<Modules.Records.Domain.Entities.Areas.AreaLayerVersion> AreaLayerVersions => throw new NotSupportedException("This context has no area layers.");

    DbSet<Modules.Records.Domain.Entities.Areas.Area> Areas => throw new NotSupportedException("This context has no area layers.");

    DbSet<Modules.Records.Domain.Entities.Areas.AreaAddressRange> AreaAddressRanges => throw new NotSupportedException("This context has no area layers.");

    /// <summary>Which area of each agency's layers each location is in today (roadmap 1.12, D18), written by <c>AreaWork</c> alone.</summary>
    DbSet<Modules.Records.Domain.Entities.Areas.LocationAreaAssignment> LocationAreaAssignments => throw new NotSupportedException("This context has no area layers.");

    /// <summary>The saved locations whose areas are to be worked out again; ids only, deleted once they are.</summary>
    DbSet<Modules.Records.Application.Geofile.AreaWorkQueueEntry> AreaWorkQueue => throw new NotSupportedException("This context has no area layers.");

    /// <summary>
    /// The area of each layer a report is in (roadmap 1.12, D19), written by <c>ReportAreaStamper</c> alone. It says where the report happened,
    /// so it is read only by the id of a report that the reader was found to see (D20).
    /// </summary>
    DbSet<Modules.Records.Domain.Entities.Areas.ReportAreaStamp> ReportAreaStamps => throw new NotSupportedException("This context has no area layers.");

    /// <summary>What stamps said before a re-derive changed them (roadmap 1.12, D22), read as they are.</summary>
    DbSet<Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory> ReportAreaStampHistory => throw new NotSupportedException("This context has no area layers.");

    /// <summary>The passes that gave an agency's reports their areas: the first of each layer, and the re-derives asked for.</summary>
    DbSet<Modules.Records.Domain.Entities.Areas.AreaStampRun> AreaStampRuns => throw new NotSupportedException("This context has no area layers.");
    /// <summary>The interface engine's connections (roadmap 1G.0, D2). The default is for the application tests' contexts.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceConnection> InterfaceConnections => throw new NotSupportedException("This context has no interface connections.");
    /// <summary>Each connection's history (D2), written only by the connection's own methods.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceConnectionChange> InterfaceConnectionChanges => throw new NotSupportedException("This context has no interface connection history.");

    /// <summary>A connection's rules by kind of incoming data (roadmap 1G.0 PR 22, automatic acceptance): written only by the connection's own methods.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceConnectionAcceptance> InterfaceConnectionAcceptances => throw new NotSupportedException("This context has no interface acceptance rules.");

    /// <summary>What the engine decided about each suggestion it considered (roadmap 1G.0 PR 23, automatic acceptance, A9).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceAcceptanceDecision> InterfaceAcceptanceDecisions => throw new NotSupportedException("This context has no interface acceptance decisions.");

    /// <summary>What came to a connection together and is accepted together (roadmap 1G.0 PR 23, automatic acceptance, A28).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceAcceptanceBatch> InterfaceAcceptanceBatches => throw new NotSupportedException("This context has no interface acceptance batches.");
    /// <summary>The interface engine's messages (1G.0, D8, D9): one row per message, kept after its content is gone.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceMessage> InterfaceMessages => throw new NotSupportedException("This context has no interface messages.");
    /// <summary>A received message's content (D32), encrypted by the field protector, deleted after the agency's content period.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceMessageContent> InterfaceMessageContents => throw new NotSupportedException("This context has no interface message content.");

    DbSet<Domain.Entities.Interfaces.InterfaceMapping> InterfaceMappings => throw new NotSupportedException("This context has no interface mappings.");

    DbSet<Domain.Entities.Interfaces.InterfaceCrosswalkEntry> InterfaceCrosswalkEntries => throw new NotSupportedException("This context has no interface crosswalks.");

    DbSet<Domain.Entities.Interfaces.InterfaceMappingSample> InterfaceMappingSamples => throw new NotSupportedException("This context has no interface mapping samples.");
    /// <summary>The keys outside systems call in with (1G.0 PR 3): their hashes and dates, never a key.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceKey> InterfaceKeys => throw new NotSupportedException("This context has no interface keys.");
    /// <summary>Dispatch's calls for service (1G.0, D10): read through <c>WhereVisibleTo</c> (D11). The default is for the application tests' contexts.</summary>
    DbSet<Domain.Entities.Interfaces.CallForService> CallsForService => throw new NotSupportedException("This context has no calls for service.");
    /// <summary>The calls' callers and remarks (D11), encrypted: opened one call at a time, with <c>call.remarks</c>.</summary>
    DbSet<Domain.Entities.Interfaces.CallRemarks> CallRemarks => throw new NotSupportedException("This context has no calls for service.");
    /// <summary>The reports started from calls (D12).</summary>
    DbSet<Domain.Entities.Interfaces.CallIncidentLink> CallIncidentLinks => throw new NotSupportedException("This context has no calls for service.");
    /// <summary>The records the engine's messages name (D36).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceMessageRecord> InterfaceMessageRecords => throw new NotSupportedException("This context has no interface messages.");
    /// <summary>What the engine's messages propose for our records (1G.0, D14): read through <c>WhereVisibleTo</c>.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceSuggestion> InterfaceSuggestions => throw new NotSupportedException("This context has no interface suggestions.");
    /// <summary>Which message a report, or a change to one, came from (1G.0, D15).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceRecordSource> InterfaceRecordSources => throw new NotSupportedException("This context has no interface suggestions.");
    /// <summary>What the engine sent to another system and what it held back, with why (1G.0, D33, D38): ids and codes, never content.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceLedgerEntry> InterfaceLedgerEntries => throw new NotSupportedException("This context has no interface ledger.");
    /// <summary>What a connection is sent, and when (1G.0 PR 12b, D26).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceRule> InterfaceRules => throw new NotSupportedException("This context has no interface rules.");
    /// <summary>Where each record stands with each connection (1G.0 PR 12b, D21): counted for who reads connections, and a named record's shown only to who carries orders out and reads the register.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceSendState> InterfaceSendStates => throw new NotSupportedException("This context has no interface send states.");
    /// <summary>Whether each connection's other system takes what it is sent (1G.0 PR 12b, D27).</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceConnectionHealth> InterfaceConnectionHealth => throw new NotSupportedException("This context has no interface send states.");
    /// <summary>What the messages sent to other systems said (1G.0 PR 12b, D32), encrypted: opened one at a time, through a line of the ledger.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceSentContent> InterfaceSentContents => throw new NotSupportedException("This context has no interface message content.");
    /// <summary>What other systems say of records they were sent (1G.0 PR 13b, D24): a jail's booking number and custody status. Read with the record, by whoever may see it.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceOutsideReference> InterfaceOutsideReferences => throw new NotSupportedException("This context has no outside references.");
    /// <summary>The secret each connection signs what it sends with (1G.0 PR 13, D30), encrypted.</summary>
    DbSet<Domain.Entities.Interfaces.InterfaceSigningSecret> InterfaceSigningSecrets => throw new NotSupportedException("This context has no interface secrets.");
    /// <summary>The operators of the state's system (roadmap 1G.1, D7), with their history.</summary>
    DbSet<Domain.Entities.Lookups.LookupOperator> LookupOperators => throw new NotSupportedException("This context has no lookups.");
    DbSet<Domain.Entities.Lookups.LookupOperatorChange> LookupOperatorChanges => throw new NotSupportedException("This context has no lookups.");
    /// <summary>The lookup log (roadmap 1G.1, D11): who asked what and how it ended, and nothing of what came back. Every read of it holds D18 and D32.</summary>
    DbSet<Domain.Entities.Lookups.Lookup> Lookups => throw new NotSupportedException("This context has no lookups.");
    DbSet<Domain.Entities.Lookups.LookupSource> LookupSources => throw new NotSupportedException("This context has no lookups.");
    DbSet<Domain.Entities.Lookups.LookupToken> LookupTokens => throw new NotSupportedException("This context has no lookups.");
    /// <summary>Field contacts (roadmap 1.17). The default is for the application tests' contexts.</summary>
    DbSet<FieldContact> FieldContacts => throw new NotSupportedException("This context has no field contacts.");
    /// <summary>What keeps a field contact past its retention period (1.17, D19).</summary>
    DbSet<FieldContactHold> FieldContactHolds => throw new NotSupportedException("This context has no field contacts.");
    /// <summary>The disposals of expired field contacts: proposed, carried out and withdrawn (1.17, D20).</summary>
    DbSet<FieldContactDisposal> FieldContactDisposals => throw new NotSupportedException("This context has no field contacts.");
    DbSet<FieldContactReadModel> FieldContactReadModels => throw new NotSupportedException("This context has no field contacts.");
    /// <summary>Agency code groups for the custom report builder (1.28, D26).</summary>
    DbSet<ReportCodeGroup> ReportCodeGroups => throw new NotSupportedException("This context has no report code groups.");
    /// <summary>Media blotters and public statistics prepared for issue (1.21, D40). The default is for the application tests' contexts.</summary>
    DbSet<PreparedPublicOutput> PreparedPublicOutputs => throw new NotSupportedException("This context has no public outputs.");
    /// <summary>Media blotters and public statistics as issued (1.21, D40), with their records and figures.</summary>
    DbSet<IssuedPublicOutput> IssuedPublicOutputs => throw new NotSupportedException("This context has no public outputs.");
    /// <summary>Issued public outputs' files, stored as issued (1.21, D40).</summary>
    DbSet<IssuedPublicOutputFile> IssuedPublicOutputFiles => throw new NotSupportedException("This context has no public outputs.");
    /// <summary>Victim pseudonyms on incidents (1.19, CCP ch. 58).</summary>
    DbSet<VictimPseudonym> VictimPseudonyms { get; }
    /// <summary>Court orders about the agency's records: expunction, nondisclosure, sealing (1.20, 3.3).</summary>
    DbSet<CourtOrder> CourtOrders { get; }
    /// <summary>What carrying out each scope line cleared, per table (roadmap 1.20, D27).</summary>
    DbSet<CourtOrderStoreCount> CourtOrderStoreCounts => throw new NotSupportedException("This context has no court order carry-outs.");
    DbSet<CourtOrderTextReview> CourtOrderTextReviews => throw new NotSupportedException("This context has no court order carry-outs.");
    /// <summary>The copies that had left the agency when an order was carried out (D30).</summary>
    DbSet<CourtOrderCopyLeft> CourtOrderCopiesLeft => throw new NotSupportedException("This context has no court order carry-outs.");
    /// <summary>The files of removed records still to delete (D31).</summary>
    DbSet<CourtOrderPendingFile> CourtOrderPendingFiles => throw new NotSupportedException("This context has no court order carry-outs.");
    DbSet<ReleaseCopy> ReleaseCopies { get; }
    /// <summary>Issued release copies' files, stored as issued (1.19, D21).</summary>
    DbSet<ReleaseCopyFile> ReleaseCopyFiles { get; }
    /// <summary>Letters to a records request's requester (roadmap 3.4): drafts, final letters and what became of them.</summary>
    DbSet<ReleaseLetter> ReleaseLetters => throw new NotSupportedException("This context has no release letters.");
    /// <summary>Final letters' files, stored as drawn.</summary>
    DbSet<ReleaseLetterFile> ReleaseLetterFiles => throw new NotSupportedException("This context has no release letters.");
    /// <summary>Each agency's own wording of a kind of letter, and its attorney's review of it.</summary>
    DbSet<ReleaseLetterWording> ReleaseLetterWordings => throw new NotSupportedException("This context has no release letters.");
    /// <summary>What a records request costs (roadmap 3.4): estimates, final charges and deposits asked for, with their lines.</summary>
    DbSet<ReleaseFeeStatement> ReleaseFeeStatements => throw new NotSupportedException("This context has no release fees.");
    /// <summary>Money written down on a records request: payments, deposits and refunds. The system takes none.</summary>
    DbSet<ReleasePayment> ReleasePayments => throw new NotSupportedException("This context has no release fees.");
    DbSet<NameInvolvement> NameInvolvements { get; }
    DbSet<LocationInvolvement> LocationInvolvements { get; }
    DbSet<PropertyInvolvement> PropertyInvolvements { get; }
    DbSet<PropertyReportItemNumber> PropertyReportItemNumbers { get; }
    DbSet<VehicleInvolvement> VehicleInvolvements { get; }
    DbSet<ReportVehicleNumber> ReportVehicleNumbers { get; }

    DbSet<IncidentReadModel> IncidentReadModels { get; }
    DbSet<ArrestReadModel> ArrestReadModels { get; }
    DbSet<CitationReadModel> CitationReadModels { get; }
    DbSet<NameReadModel> NameReadModels { get; }
    DbSet<LocationReadModel> LocationReadModels { get; }
    DbSet<PropertyItemReadModel> PropertyItemReadModels { get; }
    DbSet<VehicleReadModel> VehicleReadModels { get; }
    DbSet<MugshotReadModel> MugshotReadModels { get; }
    DbSet<MugshotLinkReadModel> MugshotLinkReadModels { get; }
    DbSet<NarrativeReadModel> NarrativeReadModels { get; }
    DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels { get; }
    DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels { get; }
    DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels { get; }
    DbSet<CaseReadModel> CaseReadModels { get; }
    DbSet<AuditLogReadModel> AuditLogReadModels { get; }

    /// <summary>
    /// Each value that <paramref name="column"/> holds anywhere in the audit log, whoever may see the rows, in the database's order. To decide by,
    /// never to show: see <c>AuditLogFilterLists</c>. <c>AppDbContext</c> reads them from the column's index, one entry a value, so the time follows
    /// how many values there are and not how long the log is. The default reads every row.
    /// </summary>
    /// <param name="column">A column with an index of its own that is never null.</param>
    Task<List<string>> AuditLogValuesAsync(Expression<Func<AuditLogReadModel, string>> column, CancellationToken cancellationToken) =>
        AuditLogReadModels.Select(column).Distinct().OrderBy(v => v).ToListAsync(cancellationToken);
    DbSet<InvolvementReadModel> InvolvementReadModels { get; }
    DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels { get; }
    DbSet<NameNickname> NameNicknames { get; }
    DbSet<NameDuplicateCandidate> NameDuplicateCandidates { get; }
    DbSet<NameProposedUpdate> NameProposedUpdates { get; }
    DbSet<JurisdictionConfiguration> JurisdictionConfigurations { get; }
    /// <summary>A region's values of settings (roadmap 3.11, D11), read through the settings readers only.</summary>
    DbSet<JurisdictionSetting> JurisdictionSettings { get; }
    DbSet<NameDuplicateScanState> NameDuplicateScanStates { get; }
    DbSet<NameMerge> NameMerges { get; }

    DbSet<AgencyConfiguration> AgencyConfigurations { get; }
    /// <summary>Roles an agency changed from the default (roadmap 1.3); one row per changed role.</summary>
    DbSet<AgencyRole> AgencyRoles { get; }

    /// <summary>
    /// What an agency gave the people of a role (roadmap 3.11, D22), one row an agency, role and setting. Read the value in use
    /// through <c>MySettings</c>, never the row.
    /// </summary>
    DbSet<AgencyRoleSetting> AgencyRoleSettings { get; }
    /// <summary>Modules an agency changed from the default (roadmap 1.3); one row per changed module.</summary>
    DbSet<AgencyModule> AgencyModules { get; }
    /// <summary>The pairs of permissions an agency keeps apart (roadmap 1.3 PR 7c, D27); one row per pair.</summary>
    DbSet<PermissionConflict> PermissionConflicts { get; }

    /// <summary>The agency's structure (roadmap 1.3): units, shifts and each user's dated assignments.</summary>
    DbSet<OrgUnit> OrgUnits { get; }

    /// <summary>The agency's evidence storage locations (roadmap 1.11, D10).</summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations { get; }

    /// <summary>The agency's evidence items (roadmap 1.11, D1): never deleted; their state moves only with a custody event.</summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems { get; }

    /// <summary>Evidence items' chains of custody (roadmap 1.11, D6): insert-only; the save refuses a change or a delete.</summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents { get; }

    /// <summary>The agency's inventories and audits of its evidence (roadmap 1.11, D19): never deleted, and never changed once closed.</summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventory> EvidenceInventories { get; }

    /// <summary>The lines of those counts (roadmap 1.11, D19): insert-only; the save refuses a change or a delete.</summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine> EvidenceInventoryLines { get; }

    /// <summary>
    /// The recordings in other systems that incidents name (roadmap 1.11, D22): withdrawn with a reason, never edited or deleted. The
    /// default is for the application tests' contexts.
    /// </summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.DigitalEvidenceReference> DigitalEvidenceReferences
        => throw new NotSupportedException("This context has no digital evidence references.");

    /// <summary>
    /// The holds people placed on evidence (roadmap 1.11, D11) and how holds ended: inserted once, never changed or deleted. Which
    /// holds an item is under is <c>EvidenceHoldFacts</c>'s to say, never read here alone. The defaults are for the application
    /// tests' contexts.
    /// </summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceHold> EvidenceHolds
        => throw new NotSupportedException("This context has no evidence holds.");
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease> EvidenceHoldReleases
        => throw new NotSupportedException("This context has no evidence hold releases.");

    /// <summary>
    /// The requests to dispose of evidence (roadmap 1.11, D14), never deleted, with what is on each: its terms, items, sign-offs and
    /// decisions, written only through the request. The defaults are for the application tests' contexts.
    /// </summary>
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionRequest> EvidenceDispositionRequests
        => throw new NotSupportedException("This context has no evidence disposition requests.");
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItem> EvidenceDispositionItems
        => throw new NotSupportedException("This context has no evidence disposition items.");
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionSignOff> EvidenceSignOffs
        => throw new NotSupportedException("This context has no evidence disposition sign-offs.");
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionDecision> EvidenceDispositionDecisions
        => throw new NotSupportedException("This context has no evidence disposition decisions.");
    DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionOutcome> EvidenceDispositionOutcomes
        => throw new NotSupportedException("This context has no evidence disposition outcomes.");
    DbSet<Shift> Shifts { get; }
    DbSet<Personnel> Personnel { get; }
    DbSet<AgencySequenceCounter> AgencySequenceCounters { get; }

    /// <summary>
    /// The numbers in use by incidents, arrests and citations (roadmap 3.10). Written only by the persistence layer, in the save that numbers the
    /// record; asked through <c>RecordNumbers</c>.
    /// </summary>
    IQueryable<RecordNumberInUse> RecordNumbersInUse => throw new NotSupportedException("This context has no list of numbers in use.");

    /// <summary>
    /// The past values of names, vehicles, property and locations (roadmap 1.29). Written only by the save, and read only for the history of one record,
    /// past what the reader may not see (D15).
    /// </summary>
    IQueryable<IndexFact> IndexFacts => throw new NotSupportedException("This context keeps no past values.");

    /// <summary>
    /// Copies into the history what the old list of descriptions (roadmap 1.29, PR 2b-1) still holds of these names alone, because the last start could not. Asked by
    /// every command that changes a description or merges names, before it changes anything: what a name shows is written as its own first value where its history says
    /// nothing, and what a report gave would stay there, as nobody's, after a court sealed or removed that report. Saved by itself, and nothing where all is copied.
    /// </summary>
    Task CopyOldDescriptionsAsync(Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The day the past values began to be kept (roadmap 1.29, D5): one row, or none where the store is as old as the database.</summary>
    IQueryable<IndexFactState> IndexFactStates => throw new NotSupportedException("This context keeps no past values.");

    /// <summary>Who changed each incident report (roadmap 1.1), written at save time; read to find a report's authors.</summary>
    DbSet<IncidentContributor> IncidentContributors { get; }

    /// <summary>Records' check of approved incident reports (post-MVP item 14): rows beside the report, added and never changed.</summary>
    DbSet<IncidentRecordsCheck> IncidentRecordsChecks
        => throw new NotSupportedException("This context has no records checks.");

    /// <summary>The officers named on incidents (post-MVP item 1): reporting and assisting officers.</summary>
    DbSet<OfficerOfRecord> OfficersOfRecord { get; }
    DbSet<ArrestContributor> ArrestContributors { get; }

    /// <summary>
    /// The records each user changed, and when they last did (roadmap 2.2), for their "My recent work". Written only by
    /// the persistence layer, in the save that changes the record.
    /// </summary>
    IQueryable<UserRecordChange> UserRecordChanges { get; }

    /// <summary>The records each user pinned (roadmap 5.5), one row per user, agency and record. The records themselves are read only through <c>OwnRecordLabels</c>.</summary>
    DbSet<PinnedRecord> PinnedRecords { get; }

    /// <summary>
    /// The records each user opened or used lately (roadmap 5.1), one row per user, agency and record. The records themselves are
    /// read only through <c>OwnRecordLabels</c>, and nobody reads another user's rows.
    /// </summary>
    DbSet<RecentRecord> RecentRecords { get; }

    /// <summary>
    /// What happened to each user's work (roadmap 4.4): ids and codes, one row per user, agency, thing and topic. Added only by
    /// <c>WorkNoticeHandler</c> (and the demo's seed); their user clears them. The records themselves are read only through <c>OwnRecordLabels</c> and the lists' own rules.
    /// </summary>
    DbSet<WorkNotice> WorkNotices { get; }

    /// <summary>
    /// What each person chose for themselves (roadmap 3.11, D25), one row a person and setting. Read the value in use through
    /// <c>MySettings</c>, never the row.
    /// </summary>
    DbSet<UserSetting> UserSettings { get; }

    /// <summary>
    /// The restrictions each restricted record carries (roadmap 1.3). Written only by the persistence layer, in the
    /// transaction of the save that changes them; read through <c>WhereVisibleTo</c>, never to show.
    /// </summary>
    IQueryable<RestrictedRecord> RestrictedRecords { get; }

    /// <summary>Who qualifies to see a restricted record through their part in it (roadmap 1.3). Written by the persistence layer.</summary>
    IQueryable<RecordAccessGrant> RecordAccessGrants { get; }

    /// <summary>
    /// The restrictions people applied and lifted (roadmap 1.3, PR 4c): the ledger. Written by the restriction requests;
    /// the persistence layer adds the active ones to the record's flags in the same save. The default is for the
    /// application tests' contexts, which have none.
    /// </summary>
    DbSet<RecordRestriction> RecordRestrictionLedger => throw new NotSupportedException("This context has no restriction ledger.");

    /// <summary>Restricted records' access lists (roadmap 1.3, PR 4c): users and units who see the record.</summary>
    DbSet<RecordAccessListEntry> RecordAccessListEntries => throw new NotSupportedException("This context has no access lists.");

    /// <summary>
    /// Refused attempts at records whose restricted-record row is still to be decided (roadmap 1.3, D22; #505). Written only
    /// by the audit writer, with the attempt's 1.4 row; read and deleted only by <c>RestrictedRefusalProcessor</c>.
    /// </summary>
    DbSet<Audit.RestrictedRefusalCheck> RestrictedRefusalChecks => throw new NotSupportedException("This context has no refusal checks.");

    /// <summary>
    /// The names that are only a juvenile subject, with the records they are on (roadmap 1.3, D15). Written only by the
    /// persistence layer, in the transaction of the save that changes them; read through <c>WhereVisibleTo</c> and the
    /// Visibility filter on names, never to show. Empty for the application tests' contexts.
    /// </summary>
    IQueryable<JuvenileOnlyNameRecord> JuvenileOnlyNameRecords => Enumerable.Empty<JuvenileOnlyNameRecord>().AsQueryable();

    DbSet<PicklistItem> PicklistItems { get; }
    /// <summary>The picklists a region publishes (roadmap 3.11, D31), read through <c>RegionPicklists</c>: an agency's own list is its <see cref="PicklistItems"/>.</summary>
    DbSet<JurisdictionPicklist> JurisdictionPicklists { get; }
    /// <summary>What a region's list last gave each agency's item, and the agency's own that a lock put aside.</summary>
    DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies { get; }
    DbSet<PicklistSetting> PicklistSettings { get; }

    // ---- Report facts (roadmap 1.21, D33 and D34) ----
    // Written only by ReportFactBuilder and ReportFactsWork; read only through ReportFactVisibility. The defaults are
    // for the application tests' contexts, which have none of them.

    DbSet<Reports.Facts.IncidentFact> IncidentFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.OffenseFact> OffenseFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.VictimFact> VictimFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ArrestFact> ArrestFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ArrestChargeFact> ArrestChargeFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.CitationFact> CitationFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ViolationFact> ViolationFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ClearanceFact> ClearanceFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.CaseFact> CaseFacts => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ReportFactArea> ReportFactAreas => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ReportFactsQueueEntry> ReportFactsQueue => throw new NotSupportedException("This context has no report facts.");
    DbSet<Reports.Facts.ReportFactsState> ReportFactsStates => throw new NotSupportedException("This context has no report facts.");

    /// <summary>
    /// Copies every column of <paramref name="source"/> (an untracked row) onto <paramref name="target"/> (a tracked row
    /// with the same key), so the save updates only the columns that differ. The report facts replace a record's rows
    /// this way, in place, in the save that writes them, and so does the read-model rebuild.
    /// </summary>
    /// <returns>Whether any column differs, so that the save will write the row.</returns>
    bool CopyValues<TEntity>(TEntity target, TEntity source) where TEntity : class =>
        throw new NotSupportedException("This context cannot copy values.");

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction with the saves it makes, and commits when it returns (roadmap 1G.0 PR 22): what it
    /// reads at its start and what it then saves stand or fall together. An exception leaves nothing written. The events those saves
    /// raise reach the read models once it has committed, as a save's own do. Inside a transaction the caller already has, it joins
    /// that one.
    /// </summary>
    Task<T> InOneTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This context runs no transactions.");

    /// <summary>
    /// Saves, in a transaction of its own, what <paramref name="stage"/> stages of these reports' areas (roadmap 1.12, D19). Until it ends, a
    /// save that moves one of them waits to write its areas, and nothing removes one. What <paramref name="stage"/> reads is therefore what
    /// stands, whichever of the two came first.
    /// </summary>
    /// <param name="stage">Given those of the reports that are there and that no court order holds: one it keeps is left out as one it removes.</param>
    Task SaveReportAreasAsync(
        IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports,
        Func<IReadOnlyCollection<(string OwnerType, Guid OwnerId)>, CancellationToken, Task> stage, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This context has no area layers.");

    /// <summary>Stops tracking every entity this context holds: a long-running worker's context between its steps.</summary>
    void DetachAllTracked() => throw new NotSupportedException("This context cannot detach everything.");

    /// <summary>Detaches an entity from the change tracker (used for concurrency retry scenarios).</summary>
    void Detach<TEntity>(TEntity entity) where TEntity : class;

    /// <summary>
    /// Whether a row this context was adding when its save failed is in the database now: another writer added it
    /// first (two first deliveries of one record at once). A failed save writes nothing, so a row found is the other
    /// writer's. A read-model sync asks, rather than read it off the failure, because the failure does not say
    /// reliably which row it was about: a provider that sends a save as one batch (PostgreSQL) names every row of the
    /// batch when it carried more than one command. False for a row that was not being added.
    /// </summary>
    /// <remarks>
    /// The default answers false, for a context that cannot tell (the in-memory test contexts). A sync on such a
    /// context never retries a key conflict: it throws it, and the event is left to the outbox's later delivery. So a
    /// context that projections run on in production must implement this, as <c>AppDbContext</c> does.
    /// </remarks>
    Task<bool> AddedRowIsInDatabaseAsync(object row, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>
    /// Limits how long each command of this context may run (roadmap 1.21, D34: a report's reads stop after 30 seconds
    /// and the report is refused rather than left running). The context is transient, so the limit holds only for the
    /// handler that set it. The default does nothing, for the in-memory test contexts.
    /// </summary>
    void SetCommandTimeout(TimeSpan timeout) { }

    /// <summary>
    /// Lets the next save change children of an incident, or an arrest (1.1 PR 7), that is waiting for review
    /// (roadmap 1.1), without counting as a change to the report. Only for the exemptions listed in <see cref="ReviewFreezeExemptions"/>,
    /// such as a name merge moving a report's links to the surviving record.
    /// </summary>
    void ExemptNextSaveFromReviewFreeze(string exemption) { }

    /// <summary>
    /// Moves a tracked aggregate's concurrency token in the next save without changing anything else of it (no content
    /// version, no "modified by", no event), so another save of that aggregate based on what was read before conflicts
    /// (409). For a write whose rule depends on another record staying as it was read, such as a property item naming a
    /// vehicle that must keep an identifier (roadmap 1.9 D24).
    /// </summary>
    void TouchConcurrencyToken(Modules.Records.Domain.Common.Primitives.AggregateRoot entity) { }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
