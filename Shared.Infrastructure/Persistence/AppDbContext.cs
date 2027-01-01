using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Values;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;

namespace Shared.Infrastructure.Persistence;

public partial class AppDbContext : DbContext, IApplicationDbContext
{
    protected readonly ITenantProvider _tenantProvider;
    protected readonly IDomainEventDispatcher _domainEventDispatcher;
    private readonly ILogger<AppDbContext> _logger;
    private readonly IUserLookupService? _userLookupService;

    public Guid CurrentTenantId => _tenantProvider.GetJurisdictionId();

    /// <summary>
    /// True when a signed-in user is executing this context's work, or an outside system with its key
    /// (<see cref="ITenantProvider.WorksForOneAgency"/>), so agency-owned aggregates are limited to
    /// <see cref="CurrentAgencyId"/>. False for background work with no user (startup seeding, lock cleanup, the outbox
    /// processor), which is jurisdiction-wide.
    /// </summary>
    public bool IsAgencyScoped => ResolveAgencyScope().IsScoped;

    /// <summary>
    /// The signed-in user's active agency. <see cref="Guid.Empty"/> for a signed-in user with no
    /// agency, which matches no agency-owned record.
    /// </summary>
    public Guid CurrentAgencyId => ResolveAgencyScope().AgencyId;

    private (bool IsScoped, Guid AgencyId)? _agencyScope;

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<DeadLetterMessage> DeadLetterMessages => Set<DeadLetterMessage>();
    public DbSet<AuditLogReadModel> AuditLogReadModels => Set<AuditLogReadModel>();

    // Read models
    public DbSet<IncidentReadModel> IncidentReadModels => Set<IncidentReadModel>();
    public DbSet<ArrestReadModel> ArrestReadModels => Set<ArrestReadModel>();
    public DbSet<CitationReadModel> CitationReadModels => Set<CitationReadModel>();
    public DbSet<NameReadModel> NameReadModels => Set<NameReadModel>();
    public DbSet<LocationReadModel> LocationReadModels => Set<LocationReadModel>();
    public DbSet<PropertyItemReadModel> PropertyItemReadModels => Set<PropertyItemReadModel>();
    public DbSet<VehicleReadModel> VehicleReadModels => Set<VehicleReadModel>();
    public DbSet<FieldContactReadModel> FieldContactReadModels => Set<FieldContactReadModel>();
    public DbSet<MugshotReadModel> MugshotReadModels => Set<MugshotReadModel>();
    public DbSet<MugshotLinkReadModel> MugshotLinkReadModels => Set<MugshotLinkReadModel>();
    public DbSet<NarrativeReadModel> NarrativeReadModels => Set<NarrativeReadModel>();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => Set<NarrativeLinkReadModel>();
    public DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels => Set<IncidentArrestLinkReadModel>();
    public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => Set<IncidentCitationLinkReadModel>();
    public DbSet<CaseReadModel> CaseReadModels => Set<CaseReadModel>();
    public DbSet<InvolvementReadModel> InvolvementReadModels => Set<InvolvementReadModel>();
    public DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels => Set<NameMatchKeyReadModel>();
    public DbSet<NameNickname> NameNicknames => Set<NameNickname>();
    public DbSet<NameDuplicateCandidate> NameDuplicateCandidates => Set<NameDuplicateCandidate>();
    public DbSet<NameProposedUpdate> NameProposedUpdates => Set<NameProposedUpdate>();
    public DbSet<NameDuplicateScanState> NameDuplicateScanStates => Set<NameDuplicateScanState>();
    public DbSet<NameMerge> NameMerges => Set<NameMerge>();

    // Report facts (roadmap 1.21, D33 and D34).
    public DbSet<IncidentFact> IncidentFacts => Set<IncidentFact>();
    public DbSet<OffenseFact> OffenseFacts => Set<OffenseFact>();
    public DbSet<VictimFact> VictimFacts => Set<VictimFact>();
    public DbSet<ArrestFact> ArrestFacts => Set<ArrestFact>();
    public DbSet<ArrestChargeFact> ArrestChargeFacts => Set<ArrestChargeFact>();
    public DbSet<CitationFact> CitationFacts => Set<CitationFact>();
    public DbSet<ViolationFact> ViolationFacts => Set<ViolationFact>();
    public DbSet<ClearanceFact> ClearanceFacts => Set<ClearanceFact>();
    public DbSet<CaseFact> CaseFacts => Set<CaseFact>();
    public DbSet<ReportFactArea> ReportFactAreas => Set<ReportFactArea>();
    public DbSet<ReportFactsQueueEntry> ReportFactsQueue => Set<ReportFactsQueueEntry>();
    public DbSet<ReportFactsState> ReportFactsStates => Set<ReportFactsState>();

    // Records module
    public DbSet<Incident> Incidents => Set<Incident>();
    public IQueryable<Incident> AllIncidentsWithDeleted => Set<Incident>().IgnoreQueryFilters();
    public DbSet<Arrest> Arrests => Set<Arrest>();
    public DbSet<ArrestNameSnapshot> ArrestNameSnapshots => Set<ArrestNameSnapshot>();
    public DbSet<Citation> Citations => Set<Citation>();
    public DbSet<CitationNameSnapshot> CitationNameSnapshots => Set<CitationNameSnapshot>();
    public DbSet<CitationOfficerProfile> CitationOfficerProfiles => Set<CitationOfficerProfile>();
    public DbSet<CitationTexasDetails> CitationTexasDetails => Set<CitationTexasDetails>();
    public DbSet<CitationOffenseDetails> CitationOffenseDetails => Set<CitationOffenseDetails>();
    public DbSet<CitationViolationFlag> CitationViolationFlags => Set<CitationViolationFlag>();
    public DbSet<CitationVehicle> CitationVehicles => Set<CitationVehicle>();
    public DbSet<Charge> Charges => Set<Charge>();
    public DbSet<Name> Names => Set<Name>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<LocationPlaceName> LocationPlaceNames => Set<LocationPlaceName>();
    public DbSet<PremiseNote> PremiseNotes => Set<PremiseNote>();
    public DbSet<PropertyItem> PropertyItems => Set<PropertyItem>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<VehiclePlate> VehiclePlates => Set<VehiclePlate>();
    public DbSet<VehiclePersonLink> VehiclePersonLinks => Set<VehiclePersonLink>();
    public DbSet<VehicleStatusEntry> VehicleStatusEntries => Set<VehicleStatusEntry>();
    public DbSet<CitationVehicleLink> CitationVehicleLinks => Set<CitationVehicleLink>();
    public DbSet<ProtectionOrder> ProtectionOrders => Set<ProtectionOrder>();
    public DbSet<Warrant> Warrants => Set<Warrant>();
    public DbSet<FieldContact> FieldContacts => Set<FieldContact>();
    public DbSet<FieldContactHold> FieldContactHolds => Set<FieldContactHold>();
    public DbSet<FieldContactDisposal> FieldContactDisposals => Set<FieldContactDisposal>();
    public DbSet<Mugshot> Mugshots => Set<Mugshot>();
    public DbSet<MugshotLink> MugshotLinks => Set<MugshotLink>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Narrative> Narratives => Set<Narrative>();
    public DbSet<NarrativeLink> NarrativeLinks => Set<NarrativeLink>();
    public DbSet<IncidentArrestLink> IncidentArrestLinks => Set<IncidentArrestLink>();
    public DbSet<IncidentCitationLink> IncidentCitationLinks => Set<IncidentCitationLink>();
    public DbSet<ArrestChargeLink> ArrestChargeLinks => Set<ArrestChargeLink>();
    public DbSet<ArrestTracking> ArrestTrackings => Set<ArrestTracking>();
    public DbSet<ArrestCustody> ArrestCustodies => Set<ArrestCustody>();
    public DbSet<ArrestAffidavit> ArrestAffidavits => Set<ArrestAffidavit>();
    public DbSet<ArrestAffidavitFile> ArrestAffidavitFiles => Set<ArrestAffidavitFile>();
    public DbSet<IncidentFamilyViolence> IncidentFamilyViolences => Set<IncidentFamilyViolence>();
    public DbSet<CitationChargeLink> CitationChargeLinks => Set<CitationChargeLink>();
    public DbSet<IncidentChargeLink> IncidentChargeLinks => Set<IncidentChargeLink>();
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<CaseActivity> CaseActivities => Set<CaseActivity>();
    public DbSet<CaseTask> CaseTasks => Set<CaseTask>();
    public DbSet<CaseSolvabilityAssessment> CaseSolvabilityAssessments => Set<CaseSolvabilityAssessment>();
    public DbSet<CaseFiling> CaseFilings => Set<CaseFiling>();
    public DbSet<CaseFilingPacket> CaseFilingPackets => Set<CaseFilingPacket>();
    public DbSet<CaseFilingExport> CaseFilingExports => Set<CaseFilingExport>();
    public DbSet<RecordOutput> RecordOutputs => Set<RecordOutput>();
    public DbSet<RecordOutputSubject> RecordOutputSubjects => Set<RecordOutputSubject>();
    public DbSet<NibrsReportState> NibrsReportStates => Set<NibrsReportState>();
    public DbSet<NibrsSubmission> NibrsSubmissions => Set<NibrsSubmission>();
    public DbSet<NibrsSubmissionStoredFile> NibrsSubmissionFiles => Set<NibrsSubmissionStoredFile>();
    public DbSet<NibrsSubmissionResponse> NibrsSubmissionResponses => Set<NibrsSubmissionResponse>();
    public DbSet<NibrsSubmissionResult> NibrsSubmissionResults => Set<NibrsSubmissionResult>();
    public DbSet<Modules.Records.Application.Nibrs.Reports.NibrsRecheckQueueEntry> NibrsRecheckQueue
        => Set<Modules.Records.Application.Nibrs.Reports.NibrsRecheckQueueEntry>();
    public DbSet<AgencyPrintLogo> AgencyPrintLogos => Set<AgencyPrintLogo>();
    public DbSet<ReleaseRequest> ReleaseRequests => Set<ReleaseRequest>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<NarrativeTemplate> NarrativeTemplates => Set<NarrativeTemplate>();
    public DbSet<LayerNarrativeTemplate> LayerNarrativeTemplates => Set<LayerNarrativeTemplate>();
    public DbSet<HiddenNarrativeTemplate> HiddenNarrativeTemplates => Set<HiddenNarrativeTemplate>();
    public DbSet<ReportEntryType> ReportEntryTypes => Set<ReportEntryType>();
    public DbSet<AddedField> AddedFields => Set<AddedField>();
    public DbSet<AddedFieldVersion> AddedFieldVersions => Set<AddedFieldVersion>();
    public DbSet<ChargeSearchEntry> ChargeSearchEntries => Set<ChargeSearchEntry>();
    public DbSet<Modules.Records.Domain.Entities.Areas.AreaLayer> AreaLayers => Set<Modules.Records.Domain.Entities.Areas.AreaLayer>();
    public DbSet<Modules.Records.Domain.Entities.Areas.AreaLayerVersion> AreaLayerVersions
        => Set<Modules.Records.Domain.Entities.Areas.AreaLayerVersion>();
    public DbSet<Modules.Records.Domain.Entities.Areas.Area> Areas => Set<Modules.Records.Domain.Entities.Areas.Area>();
    public DbSet<Modules.Records.Domain.Entities.Areas.AreaAddressRange> AreaAddressRanges
        => Set<Modules.Records.Domain.Entities.Areas.AreaAddressRange>();
    public DbSet<Modules.Records.Domain.Entities.Areas.LocationAreaAssignment> LocationAreaAssignments
        => Set<Modules.Records.Domain.Entities.Areas.LocationAreaAssignment>();
    public DbSet<Modules.Records.Application.Geofile.AreaWorkQueueEntry> AreaWorkQueue
        => Set<Modules.Records.Application.Geofile.AreaWorkQueueEntry>();
    public DbSet<Modules.Records.Domain.Entities.Areas.ReportAreaStamp> ReportAreaStamps => Set<Modules.Records.Domain.Entities.Areas.ReportAreaStamp>();
    public DbSet<Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory> ReportAreaStampHistory
        => Set<Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory>();
    public DbSet<Modules.Records.Domain.Entities.Areas.AreaStampRun> AreaStampRuns => Set<Modules.Records.Domain.Entities.Areas.AreaStampRun>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceConnection> InterfaceConnections => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceConnection>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionChange> InterfaceConnectionChanges => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionChange>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionAcceptance> InterfaceConnectionAcceptances => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionAcceptance>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceDecision> InterfaceAcceptanceDecisions => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceDecision>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceBatch> InterfaceAcceptanceBatches => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceBatch>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceMessage> InterfaceMessages => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceMessage>();
    public DbSet<Modules.Records.Domain.Entities.Interfaces.InterfaceMessageContent> InterfaceMessageContents => Set<Modules.Records.Domain.Entities.Interfaces.InterfaceMessageContent>();
    public DbSet<ReportCodeGroup> ReportCodeGroups => Set<ReportCodeGroup>();
    public DbSet<PreparedPublicOutput> PreparedPublicOutputs => Set<PreparedPublicOutput>();
    public DbSet<IssuedPublicOutput> IssuedPublicOutputs => Set<IssuedPublicOutput>();
    public DbSet<IssuedPublicOutputFile> IssuedPublicOutputFiles => Set<IssuedPublicOutputFile>();
    public DbSet<VictimPseudonym> VictimPseudonyms => Set<VictimPseudonym>();
    public DbSet<CourtOrder> CourtOrders => Set<CourtOrder>();
    public DbSet<CourtOrderStoreCount> CourtOrderStoreCounts => Set<CourtOrderStoreCount>();
    public DbSet<CourtOrderTextReview> CourtOrderTextReviews => Set<CourtOrderTextReview>();
    public DbSet<CourtOrderCopyLeft> CourtOrderCopiesLeft => Set<CourtOrderCopyLeft>();
    public DbSet<CourtOrderPendingFile> CourtOrderPendingFiles => Set<CourtOrderPendingFile>();
    public DbSet<ReleaseCopy> ReleaseCopies => Set<ReleaseCopy>();
    public DbSet<ReleaseCopyFile> ReleaseCopyFiles => Set<ReleaseCopyFile>();
    public DbSet<ReleaseLetter> ReleaseLetters => Set<ReleaseLetter>();
    public DbSet<ReleaseLetterFile> ReleaseLetterFiles => Set<ReleaseLetterFile>();
    public DbSet<ReleaseLetterWording> ReleaseLetterWordings => Set<ReleaseLetterWording>();
    public DbSet<ReleaseFeeStatement> ReleaseFeeStatements => Set<ReleaseFeeStatement>();
    public DbSet<ReleasePayment> ReleasePayments => Set<ReleasePayment>();
    public DbSet<NameInvolvement> NameInvolvements => Set<NameInvolvement>();
    public DbSet<LocationInvolvement> LocationInvolvements => Set<LocationInvolvement>();
    public DbSet<PropertyInvolvement> PropertyInvolvements => Set<PropertyInvolvement>();
    public DbSet<PropertyReportItemNumber> PropertyReportItemNumbers => Set<PropertyReportItemNumber>();
    public DbSet<VehicleInvolvement> VehicleInvolvements => Set<VehicleInvolvement>();
    public DbSet<ReportVehicleNumber> ReportVehicleNumbers => Set<ReportVehicleNumber>();

    public DbSet<JurisdictionConfiguration> JurisdictionConfigurations => Set<JurisdictionConfiguration>();
    public DbSet<AgencyConfiguration> AgencyConfigurations => Set<AgencyConfiguration>();
    public DbSet<JurisdictionSetting> JurisdictionSettings => Set<JurisdictionSetting>();
    public DbSet<AgencyRole> AgencyRoles => Set<AgencyRole>();
    public DbSet<AgencyRoleSetting> AgencyRoleSettings => Set<AgencyRoleSetting>();
    public DbSet<AgencyModule> AgencyModules => Set<AgencyModule>();
    public DbSet<PermissionConflict> PermissionConflicts => Set<PermissionConflict>();
    public DbSet<OrgUnit> OrgUnits => Set<OrgUnit>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceItem>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventory> EvidenceInventories
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceInventory>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine> EvidenceInventoryLines
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.DigitalEvidenceReference> DigitalEvidenceReferences
        => Set<Modules.Records.Domain.Entities.Evidence.DigitalEvidenceReference>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceHold> EvidenceHolds
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceHold>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease> EvidenceHoldReleases
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionRequest> EvidenceDispositionRequests
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionRequest>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItem> EvidenceDispositionItems
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItem>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionSignOff> EvidenceSignOffs
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionSignOff>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionDecision> EvidenceDispositionDecisions
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionDecision>();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionOutcome> EvidenceDispositionOutcomes
        => Set<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionOutcome>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<Personnel> Personnel => Set<Personnel>();
    public DbSet<AgencySequenceCounter> AgencySequenceCounters => Set<AgencySequenceCounter>();
    public DbSet<RecordNumberInUse> RecordNumbersInUse => Set<RecordNumberInUse>();
    // Read only to the application: the save hook below (RecordNumberList) is what writes it.
    IQueryable<RecordNumberInUse> IApplicationDbContext.RecordNumbersInUse => RecordNumbersInUse;

    public DbSet<IncidentContributor> IncidentContributors => Set<IncidentContributor>();
    public DbSet<IncidentRecordsCheck> IncidentRecordsChecks => Set<IncidentRecordsCheck>();
    public DbSet<OfficerOfRecord> OfficersOfRecord => Set<OfficerOfRecord>();
    public DbSet<ArrestContributor> ArrestContributors => Set<ArrestContributor>();

    /// <inheritdoc />
    public IQueryable<UserRecordChange> UserRecordChanges => Set<UserRecordChange>();

    public DbSet<PinnedRecord> PinnedRecords => Set<PinnedRecord>();
    public DbSet<RecentRecord> RecentRecords => Set<RecentRecord>();
    public DbSet<WorkNotice> WorkNotices => Set<WorkNotice>();

    public DbSet<UserSetting> UserSettings => Set<UserSetting>();

    // Never AsNoTracking here: these sets are read inside other queries' WHERE, and EF Core applies AsNoTracking found
    // anywhere in a query to the whole query, so a command's tracked record would stop being saved.

    /// <inheritdoc />
    public IQueryable<RestrictedRecord> RestrictedRecords => Set<RestrictedRecord>();

    /// <inheritdoc />
    public IQueryable<RecordAccessGrant> RecordAccessGrants => Set<RecordAccessGrant>();

    /// <inheritdoc />
    public DbSet<RecordRestriction> RecordRestrictionLedger => Set<RecordRestriction>();

    /// <inheritdoc />
    public DbSet<RecordAccessListEntry> RecordAccessListEntries => Set<RecordAccessListEntry>();

    /// <inheritdoc />
    public DbSet<Modules.Records.Application.Abstractions.Audit.RestrictedRefusalCheck> RestrictedRefusalChecks
        => Set<Modules.Records.Application.Abstractions.Audit.RestrictedRefusalCheck>();

    /// <inheritdoc />
    public IQueryable<JuvenileOnlyNameRecord> JuvenileOnlyNameRecords => Set<JuvenileOnlyNameRecord>();

    public DbSet<PicklistItem> PicklistItems => Set<PicklistItem>();
    public DbSet<JurisdictionPicklist> JurisdictionPicklists => Set<JurisdictionPicklist>();
    public DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies => Set<JurisdictionPicklistCopy>();
    public DbSet<PicklistSetting> PicklistSettings => Set<PicklistSetting>();

    public void Detach<TEntity>(TEntity entity) where TEntity : class
        => Entry(entity).State = EntityState.Detached;

    /// <inheritdoc />
    public bool CopyValues<TEntity>(TEntity target, TEntity source) where TEntity : class
    {
        var entry = Entry(target);
        entry.CurrentValues.SetValues(source);
        return entry.State == EntityState.Modified;
    }

    /// <inheritdoc />
    public void DetachAllTracked() => ChangeTracker.Clear();

    /// <inheritdoc />
    public async Task SaveReportAreasAsync(
        IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports,
        Func<IReadOnlyCollection<(string OwnerType, Guid OwnerId)>, CancellationToken, Task> stage, CancellationToken cancellationToken)
    {
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        await ReportAreaStamping.LockAsync(this, reports.Select(r => r.OwnerId), cancellationToken);
        await stage(Database.IsNpgsql() ? await ReportRowLock.HoldThoseThereAsync(this, reports, cancellationToken) : reports, cancellationToken);
        await SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<T> InOneTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        if (Database.CurrentTransaction is not null)
            return await work(cancellationToken);
        // What the saves inside raise is dispatched after the commit, as a save's own events are after its own: before it, a
        // handler would bring a read model up to date with the record as it was, and only the outbox's later pass would put it right.
        List<(List<IDomainEvent> Events, Guid? TenantId, List<OutboxMessage> Rows)> held = [];
        _heldForCommit = held;
        T result;
        try
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            result = await work(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _heldForCommit = null;
        }
        foreach (var (events, tenantId, rows) in held)
            await DispatchAndMarkAsync(events, tenantId, rows);
        return result;
    }

    /// <inheritdoc />
    public void SetCommandTimeout(TimeSpan timeout) => Database.SetCommandTimeout(timeout);

    /// <inheritdoc />
    public async Task<bool> AddedRowIsInDatabaseAsync(object row, CancellationToken cancellationToken)
    {
        var entry = Entry(row);
        // By its key, whatever the query filters: the question is whether the insert can succeed.
        return entry.State == EntityState.Added && await entry.GetDatabaseValuesAsync(cancellationToken) is not null;
    }

    /// <inheritdoc />
    public void TouchConcurrencyToken(AggregateRoot entity)
    {
        // The event counter (Version), an ordinary column written back unchanged, is marked too, so the row always takes
        // part in the save, whatever a provider does with a RowVersion-only change. On SQLite and PostgreSQL RowVersion is
        // an application-filled token (UseApplicationRowVersions), so the save is one UPDATE ... WHERE RowVersion =
        // @original carrying the new value UpdateRowVersions gives it. Both are concurrency columns, so the content
        // version, "modified by" (AuditInterceptor.IsConcurrencyOnlyChange) and events stay.
        var entry = Entry(entity);
        entry.Property(nameof(AggregateRoot.Version)).IsModified = true;
        entry.Property(nameof(AggregateRoot.RowVersion)).IsModified = true;
    }

    public AppDbContext(
        DbContextOptions<AppDbContext> options, 
        ITenantProvider tenantProvider, 
        IDomainEventDispatcher domainEventDispatcher,
        ILogger<AppDbContext>? logger = null,
        IUserLookupService? userLookupService = null,
        IRecordAccessContext? recordAccess = null,
        IUserOrganization? organization = null,
        IOptions<ApplicationMaintenanceOptions>? maintenanceOptions = null,
        IAuditIdentifierTokenizer? identifierTokenizer = null,
        Audit.Integrity.AuditCustodyKeyRing? custodyKeys = null)
        : base(options)
    {
        _tenantProvider = tenantProvider;
        _domainEventDispatcher = domainEventDispatcher;
        _logger = logger ?? NullLogger<AppDbContext>.Instance;
        _userLookupService = userLookupService;
        _recordAccess = recordAccess;
        _organization = organization;
        _identifierTokenizer = identifierTokenizer;
        _custodyKeys = custodyKeys;
        _immediateDispatchTimeout = ImmediateDispatchTimeoutOrDefault(maintenanceOptions?.Value);
    }

    private readonly IRecordAccessContext? _recordAccess;
    private readonly IUserOrganization? _organization;

    /// <summary>
    /// The host's identifier tokenizer (roadmap 1.4 PR 5b): an SSN- or phone-shaped run in a reason typed into a change is
    /// written in its change row as its token. Null where a context is built by hand (tests): the run is then [SSN] or [PHONE].
    /// </summary>
    private readonly IAuditIdentifierTokenizer? _identifierTokenizer;

    /// <summary>
    /// The custody key (roadmap 1.11, D21): each custody event's change row carries the event's keyed digest, made in the save
    /// that inserts the event. Null where a context is built by hand (tests) without one: such a context refuses to save a
    /// custody event, as there is no unkeyed mode (<see cref="StampCustodyDigestAsync"/>).
    /// </summary>
    private readonly Audit.Integrity.AuditCustodyKeyRing? _custodyKeys;

    /// <summary>
    /// Stamps each new agency record with its author's primary unit today (roadmap 1.3), once, before it is first
    /// saved. Saves with no signed-in user (seeding, background work) and contexts without the structure service
    /// leave it unset.
    /// </summary>
    private void StampOwningUnits()
    {
        if (_organization is null)
            return;

        var added = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && e.Entity is IUnitOwned { OwningUnitId: null })
            .Select(e => (IUnitOwned)e.Entity)
            .ToList();
        if (added.Count == 0)
            return;

        var scope = ResolveAgencyScope();
        if (!scope.IsScoped || scope.AgencyId == Guid.Empty)
            return;

        Guid userId;
        try
        {
            userId = _tenantProvider.GetUserId();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        foreach (var record in added.Where(r => r.AgencyId == scope.AgencyId))
        {
            if (_organization.For(record.AgencyId, userId).PrimaryUnitId is { } unitId)
                record.StampOwningUnit(unitId);
        }
    }

    /// <summary>
    /// True for a unique-key collision on the restriction tables: the race of two saves stamping the same row first.
    /// </summary>
    internal static bool IsRestrictionRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.Entries.Any(e => e.Entity is RestrictedRecord or RecordAccessGrant or RecordRestriction or RecordAccessListEntry)
        // The violated key must be one of theirs: a save that creates a record of a unit with a default restriction carries
        // ledger and list rows beside it (PR 4c, third part), and its own duplicate (a report number taken) is not a race.
        && OnRestrictionTable(ex.InnerException);

    private static readonly string[] RestrictionTables = ["RestrictedRecords", "RecordAccessGrants", "RecordRestrictionLedger", "RecordAccessListEntries"];

    /// <summary>
    /// True for two acts on one evidence item saved at once (roadmap 1.11, D9): the second's custody event takes a sequence number
    /// the first has just taken. Depending on the order of the statements it shows as this collision or as the item's stale row
    /// version; either is a conflict to read again and retry.
    /// </summary>
    internal static bool IsCustodySequenceRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.Entries.Any(e => e.Entity is Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent)
        && ex.InnerException switch
        {
            Npgsql.PostgresException pg => pg.ConstraintName == CustodySequenceIndex,
            Microsoft.Data.Sqlite.SqliteException lite =>
                lite.Message.Contains("EvidenceCustodyEvents.EvidenceItemId, EvidenceCustodyEvents.Sequence", StringComparison.Ordinal),
            _ => false,
        };

    private const string CustodySequenceIndex = "IX_EvidenceCustodyEvents_EvidenceItemId_Sequence";

    /// <summary>
    /// True for two changes to one evidence count saved at once (roadmap 1.11, D19): the second's line takes a sequence number the
    /// first's has just taken. A conflict to read again and retry, as <see cref="IsCustodySequenceRace"/> is.
    /// </summary>
    internal static bool IsInventorySequenceRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.Entries.Any(e => e.Entity is Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine)
        && ex.InnerException switch
        {
            Npgsql.PostgresException pg => pg.ConstraintName == InventorySequenceIndex,
            Microsoft.Data.Sqlite.SqliteException lite =>
                lite.Message.Contains("EvidenceInventoryLines.EvidenceInventoryId, EvidenceInventoryLines.Sequence", StringComparison.Ordinal),
            _ => false,
        };

    private const string InventorySequenceIndex = "IX_EvidenceInventoryLines_EvidenceInventoryId_Sequence";

    /// <summary>
    /// True for two people lifting one hold on evidence at once (roadmap 1.11, D11): a hold is lifted once, so the second meets the
    /// first's row. A conflict to read again, as <see cref="IsCustodySequenceRace"/> is.
    /// </summary>
    internal static bool IsHoldLiftRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.Entries.Any(e => e.Entity is Modules.Records.Domain.Entities.Evidence.EvidenceHoldRelease)
        && ex.InnerException switch
        {
            Npgsql.PostgresException pg => pg.ConstraintName == HoldLiftIndex,
            Microsoft.Data.Sqlite.SqliteException lite => lite.Message.Contains("EvidenceHoldReleases.EvidenceHoldId", StringComparison.Ordinal),
            _ => false,
        };

    private const string HoldLiftIndex = "IX_EvidenceHoldReleases_EvidenceHoldId";

    /// <summary>
    /// True for two people at once on the disposition of evidence (roadmap 1.11, D14): two requests for one item, which is open on one at a
    /// time, or two changes of one request's terms, each of which is a version of its own. EF writes the new rows before the request's update,
    /// so the second shows as this collision rather than the stale row version, which catches two sign-offs or decisions at once. A conflict
    /// to read again, as <see cref="IsCustodySequenceRace"/> is. By the table alone: of the rows saved together,
    /// <see cref="DbUpdateException.Entries"/> names another on PostgreSQL.
    /// </summary>
    internal static bool IsDispositionRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.InnerException switch
        {
            Npgsql.PostgresException { TableName: { } table } => DispositionTables.Contains(table),
            Microsoft.Data.Sqlite.SqliteException lite => DispositionTables.Any(t => lite.Message.Contains($"failed: {t}.", StringComparison.Ordinal)),
            _ => false,
        };

    private static readonly string[] DispositionTables =
        ["EvidenceDispositionItems", "EvidenceDispositionTerms", "EvidenceDispositionOutcomes"];

    /// <summary>
    /// True for two saves of one arrest's numbers at once (post-MVP item 5, D4): the second's first set of numbers, or a suffix the
    /// first has just taken, or a suffix for a charge line another save has just taken off the arrest; and for two first saves of its
    /// custody record, or two affidavits started with one number. EF writes these rows before the
    /// arrest's own update, so the second shows as this collision rather than the arrest's stale row version. A conflict to read again,
    /// as <see cref="IsCustodySequenceRace"/> is; by the table alone, as <see cref="IsDispositionRace"/> is.
    /// </summary>
    internal static bool IsArrestTrackingRace(DbUpdateException ex) => ex.InnerException switch
    {
        Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation or Npgsql.PostgresErrorCodes.ForeignKeyViolation, TableName: { } table } =>
            ArrestTrackingTables.Contains(table),
        Microsoft.Data.Sqlite.SqliteException lite => IsUniqueViolation(lite)
            && ArrestTrackingTables.Any(t => lite.Message.Contains($"failed: {t}.", StringComparison.Ordinal)),
        _ => false,
    };

    private static readonly string[] ArrestTrackingTables = ["ArrestTrackings", "ArrestChargeSuffixes", "ArrestCustodies", "ArrestAffidavits"];

    /// <summary>
    /// True for two first saves of one incident's family violence section at once (post-MVP item 7): EF writes the row before the incident's
    /// own update, so the second shows as this collision rather than the incident's stale row version, as <see cref="IsArrestTrackingRace"/> does.
    /// </summary>
    internal static bool IsFamilyViolenceRace(DbUpdateException ex) => IsUniqueViolation(ex.InnerException) && ex.InnerException switch
    {
        Npgsql.PostgresException { TableName: { } table } => table == FamilyViolenceTable,
        Microsoft.Data.Sqlite.SqliteException lite => lite.Message.Contains($"failed: {FamilyViolenceTable}.", StringComparison.Ordinal),
        _ => false,
    };

    private const string FamilyViolenceTable = "IncidentFamilyViolences";

    /// <summary>
    /// True for two changes to one interface connection saved at once (roadmap 1G.0, D2): both passed the version check, and
    /// the second's history row takes the connection version the first's has just taken. EF writes the history row before the
    /// connection's update, so this shows as the collision rather than the stale row version; either is a conflict to read
    /// again and retry, as <see cref="IsCustodySequenceRace"/> is.
    /// </summary>
    internal static bool IsInterfaceHistoryRace(DbUpdateException ex) =>
        IsUniqueViolation(ex.InnerException)
        && ex.Entries.Any(e => e.Entity is Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionChange)
        && ex.InnerException switch
        {
            Npgsql.PostgresException pg => pg.ConstraintName == InterfaceHistoryIndex,
            Microsoft.Data.Sqlite.SqliteException lite => lite.Message.Contains(
                "InterfaceConnectionChanges.AgencyId, InterfaceConnectionChanges.ConnectionId, InterfaceConnectionChanges.ConnectionVersion",
                StringComparison.Ordinal),
            _ => false,
        };

    private const string InterfaceHistoryIndex = "IX_InterfaceConnectionChanges_Agency_Connection_Version";

    /// <summary>
    /// True for two first rules of one kind of incoming data on one connection, saved at once (roadmap 1G.0 PR 22): a kind nobody set has no
    /// row, so both read revision 0 and both add one. EF writes the rule before the connection's update, so this shows as the collision
    /// rather than the stale row version, as <see cref="IsInterfaceHistoryRace"/> does.
    /// </summary>
    internal static bool IsAcceptanceRuleRace(DbUpdateException ex) => IsUniqueViolation(ex.InnerException) && ex.InnerException switch
    {
        Npgsql.PostgresException pg => pg.ConstraintName == AcceptanceRuleIndex,
        Microsoft.Data.Sqlite.SqliteException lite => lite.Message.Contains(
            "InterfaceConnectionAcceptances.ConnectionId, InterfaceConnectionAcceptances.Kind", StringComparison.Ordinal),
        _ => false,
    };

    private const string AcceptanceRuleIndex = "IX_InterfaceConnectionAcceptances_ConnectionId_Kind";

    /// <summary>
    /// True when the unique violation names one of the restriction tables (PostgreSQL gives the table; SQLite names it in its
    /// message), or when the provider does not say which table, as before.
    /// </summary>
    private static bool OnRestrictionTable(Exception? inner) => inner switch
    {
        Npgsql.PostgresException { TableName: { } table } => RestrictionTables.Contains(table),
        Microsoft.Data.Sqlite.SqliteException lite when lite.Message.Contains("constraint failed: ", StringComparison.Ordinal) =>
            RestrictionTables.Any(t => lite.Message.Contains($"failed: {t}.", StringComparison.Ordinal)),
        _ => true,
    };

    internal static bool IsUniqueViolation(Exception? inner) => inner switch
    {
        Npgsql.PostgresException pg => pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation,
        // SQLITE_CONSTRAINT_UNIQUE and SQLITE_CONSTRAINT_PRIMARYKEY.
        Microsoft.Data.Sqlite.SqliteException lite => lite.SqliteExtendedErrorCode is 2067 or 1555,
        _ => false,
    };

    /// <summary>
    /// The current user's access to the agency's records. A context built without an access provider (design time,
    /// hand-built test contexts) sees every record type of the tenant's agency; the request guard still applies.
    /// </summary>
    public RecordAccess Access => (_recordAccess?.Current ?? RecordAccess.AllOf(SafeAgencyId()))
        .WithRestrictionSources(Set<RestrictedRecord>(), Set<RecordAccessGrant>(), Set<RecordAccessListEntry>(), Set<JuvenileOnlyNameRecord>(),
            new RecordUnitSources(Set<IncidentReadModel>(), Set<ArrestReadModel>(), Set<CitationReadModel>(),
                Set<FieldContactReadModel>()),
            new FieldContactKeepingSources(Set<FieldContactHold>(), Set<FieldContactLiveLink>()));

    // ---- The Visibility filter's inputs (roadmap 1.3, D18, D19), read by EF Core on each query ----
    //
    // EF Core evaluates all three before every query on a filtered type, whatever the first one answers. So none of them
    // may ask for the user in system mode: the outbox processor, a hosted service, has no signed-in user to ask for, and
    // the Blazor user context throws there, which failed every delivery it made of an incident's events.

    /// <summary>
    /// True in system mode, or for a user who qualifies for every restriction and reads every type agency-wide: the filter
    /// then lets every row through.
    /// </summary>
    public bool VisibilityOff => SystemAccess.IsActive || _recordAccess is null
        || VisibilityAccess() is { QualifiesForEveryRestriction: true, ReadsAgencyWide: true };

    /// <summary>True in system mode, or for a user who qualifies for every restriction: the restriction test lets every row through.</summary>
    public bool VisibilityRestrictionsOff => SystemAccess.IsActive || _recordAccess is null || VisibilityAccess().QualifiesForEveryRestriction;

    // ---- Scopes (roadmap 1.3, PR 5): the scope at which the user reads each type, as a PermissionScope number ----
    //
    // Agency (5) lets every record of the type through. It is what every user whose roles were stored before scopes holds,
    // and what a type the user does not read at all is given (its read permission keeps them out, as before).

    /// <summary>The scope at which the user reads incidents (<see cref="PermissionScope"/> as a number).</summary>
    public int VisibilityIncidentScope => ReadScope(RestrictableRecordTypes.Incident);

    /// <summary>The scope at which the user reads arrests.</summary>
    public int VisibilityArrestScope => ReadScope(RestrictableRecordTypes.Arrest);

    /// <summary>The scope at which the user reads citations.</summary>
    public int VisibilityCitationScope => ReadScope(RestrictableRecordTypes.Citation);

    /// <summary>The scope at which the user reads field contacts (roadmap 1.17, D18).</summary>
    public int VisibilityFieldContactScope => ReadScope(RestrictableRecordTypes.FieldContact);

    /// <summary>The scope at which the user reads cases.</summary>
    public int VisibilityCaseScope => ReadScope(RecordAccess.CaseRecordType);

    /// <summary>
    /// What unit scope covers for the user: their units and those beneath. Read only when a scope can use it: a read, or a
    /// restricted-access permission (PR 5, second part), held at unit or division scope.
    /// </summary>
    public List<Guid> VisibilityUnitSubtree =>
        SystemAccess.IsActive || _recordAccess is null || VisibilityAccess() is not { UsesUnitScopes: true } access ? NoUnits : [.. access.UnitSubtree];

    /// <summary>What division scope covers for the user: their divisions and everything beneath.</summary>
    public List<Guid> VisibilityDivisionSubtree =>
        SystemAccess.IsActive || _recordAccess is null || VisibilityAccess() is not { UsesUnitScopes: true } access ? NoUnits : [.. access.DivisionSubtree];

    /// <summary>
    /// The restriction bits the user qualifies for on a record owned within their unit subtree, or by no unit, beyond those
    /// held agency-wide (PR 5, second part): held at unit or division scope. Zero for everyone who holds none that way.
    /// </summary>
    public int VisibilityUnitQualified =>
        SystemAccess.IsActive || _recordAccess is null ? 0 : (int)VisibilityAccess().QualifiesInUnitSubtree;

    /// <summary>The restriction bits the user qualifies for on a record owned within their division subtree, beyond those held agency-wide.</summary>
    public int VisibilityDivisionQualified =>
        SystemAccess.IsActive || _recordAccess is null ? 0 : (int)VisibilityAccess().QualifiesInDivisionSubtree;

    private int ReadScope(string recordType) =>
        SystemAccess.IsActive || _recordAccess is null ? (int)PermissionScope.Agency : (int)VisibilityAccess().ReadScopeOf(recordType);

    /// <summary>The restriction bits the current user does not qualify for.</summary>
    public int VisibilityUnqualified => SystemAccess.IsActive || _recordAccess is null ? 0 : VisibilityAccess().UnqualifiedRestrictions;

    /// <summary>The mark that hides a record from the user whatever their part in it (<see cref="RecordAccess.HiddenWhateverTheirPart"/>); 0 for none.</summary>
    public int VisibilityHeld => SystemAccess.IsActive || _recordAccess is null ? 0 : VisibilityAccess().HiddenWhateverTheirPart;

    /// <summary>Of <see cref="VisibilityHeld"/>, the one mark that hides a case or a name by itself: held for a court order (roadmap 1.20, D29).</summary>
    public int VisibilityHeldForOrder => VisibilityHeld & (int)RecordRestrictions.HeldForCourtOrder;

    /// <summary>The current user, whose grants let them see a restricted record; <see cref="Guid.Empty"/> takes part in nothing.</summary>
    public Guid VisibilityUserId => SystemAccess.IsActive || _recordAccess is null ? Guid.Empty : VisibilityAccess().UserId;

    /// <summary>
    /// The units whose place on a record's access list covers the current user (PR 4c); none in system mode or for a user
    /// the filter lets through anyway, so the agency's structure is read only when it can decide something.
    /// </summary>
    public List<Guid> VisibilityUnitIds =>
        SystemAccess.IsActive || _recordAccess is null || VisibilityAccess() is not { QualifiesForEveryRestriction: false } access
            ? NoUnits
            : [.. access.CoveringUnitIds];

    private static readonly List<Guid> NoUnits = [];

    // ---- The Visibility filter on names (roadmap 1.3, D15), read by EF Core on each query of the name index ----
    //
    // A name every live record of which is closed to somebody (roadmap 1.20 widened it from a juvenile subject's: 3.3 D18) is
    // hidden from a user to whom they are, unless they can see one of its records. As above, none of these asks for the user in
    // system mode.

    /// <summary>True in system mode: the name filter then lets every row through. A user's names are always tested, a custodian's too.</summary>
    public bool NameVisibilityOff => SystemAccess.IsActive || _recordAccess is null;

    /// <summary>The marks that close a record's names to the user (<see cref="RecordAccess.NameClosingRestrictions"/>).</summary>
    public int NameVisibilityClosing => NameVisibilityOff ? 0 : VisibilityAccess().NameClosingRestrictions;

    /// <summary>The active agency: only its records can show a juvenile-only name to the user.</summary>
    public Guid NameVisibilityAgencyId => NameVisibilityOff ? Guid.Empty : VisibilityAccess().AgencyId;

    /// <summary>The record types the user can read, of which a juvenile-only name's record must be one, and the name itself (<see cref="RecordAccess.NameOpeningTypes"/>).</summary>
    public List<string> NameVisibilityTypes => NameVisibilityOff ? NoTypes : [.. VisibilityAccess().NameOpeningTypes];

    /// <summary>The record types whose deleted records the user may see (D30).</summary>
    public List<string> NameVisibilityDeletedTypes => NameVisibilityOff ? NoTypes : [.. VisibilityAccess().DeletedRestrictableTypesSeen];

    /// <summary>The units whose place on a record's access list covers the user, read only when the name filter can use them.</summary>
    public List<Guid> NameVisibilityUnitIds => NameVisibilityOff ? NoUnits : [.. VisibilityAccess().CoveringUnitIds];

    private static readonly List<string> NoTypes = [];

    // Which of the agency's field contacts are expired (roadmap 1.17, D19), so that they open no name: the cut-offs of WhereNotExpired.

    /// <summary>False in system mode, and where nobody in particular reads: no contact is then past its period.</summary>
    public bool NameVisibilityContactsExpire => ContactCutoffs != FieldContactCutoffs.Never;

    /// <summary>A contact made from this instant on is within the period every contact has.</summary>
    public DateTime NameVisibilityContactsFrom => ContactCutoffs.BeforeUtc;

    /// <summary>The same for a juvenile's contact.</summary>
    public DateTime NameVisibilityJuvenileContactsFrom => ContactCutoffs.JuvenileBeforeUtc;

    /// <summary>Today on the agency's calendar, by which a hold stands or is over.</summary>
    public DateOnly NameVisibilityToday => ContactCutoffs.Today;

    /// <summary>The user is shown expired contacts, in the retention queue (<see cref="RecordAccess.ManagesFieldContactRetention"/>), and so who is on them.</summary>
    public bool NameVisibilityExpiredContacts => !NameVisibilityOff && VisibilityAccess().ManagesFieldContactRetention;

    private FieldContactCutoffs ContactCutoffs => NameVisibilityOff ? FieldContactCutoffs.Never : VisibilityAccess().FieldContactCutoffs;

    /// <summary>
    /// The current user's access, or, when it cannot be read (no user in scope, outside system mode), one that qualifies
    /// for nothing and took part in nothing: such work sees no restricted record (D19, deny), and does not fail.
    /// </summary>
    private RecordAccess VisibilityAccess()
    {
        try
        {
            return _recordAccess!.Current;
        }
        catch (InvalidOperationException)
        {
            return NoAccess;
        }
    }

    private static readonly RecordAccess NoAccess = RecordAccess.For(Guid.Empty, Guid.Empty, static _ => false);

    /// <summary>
    /// What the saving user may see, for the restriction stamper's contributor grants; null when no user is saving or the
    /// context has no access provider. Never asked for in a save with no user (a projection the outbox delivers).
    /// </summary>
    private RecordAccess? SavingUsersAccess(Guid? userId) =>
        userId is null || userId == Guid.Empty || _recordAccess is null ? null : VisibilityAccess();

    private Guid SafeAgencyId()
    {
        try
        {
            return _tenantProvider.GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }

    // Protected overload for derived test contexts (e.g. TestAppDbContext)
    protected AppDbContext(
        DbContextOptions options,
        ITenantProvider tenantProvider,
        IDomainEventDispatcher domainEventDispatcher,
        ILogger<AppDbContext>? logger = null,
        IUserLookupService? userLookupService = null,
        IRecordAccessContext? recordAccess = null,
        IUserOrganization? organization = null,
        IOptions<ApplicationMaintenanceOptions>? maintenanceOptions = null,
        IAuditIdentifierTokenizer? identifierTokenizer = null,
        Audit.Integrity.AuditCustodyKeyRing? custodyKeys = null)
        : base(options)
    {
        _tenantProvider = tenantProvider;
        _domainEventDispatcher = domainEventDispatcher;
        _logger = logger ?? NullLogger<AppDbContext>.Instance;
        _userLookupService = userLookupService;
        _recordAccess = recordAccess;
        _organization = organization;
        _identifierTokenizer = identifierTokenizer;
        _custodyKeys = custodyKeys;
        _immediateDispatchTimeout = ImmediateDispatchTimeoutOrDefault(maintenanceOptions?.Value);
    }

    /// <summary>Saves what the restriction stamper added, without the persistence layer's own steps (roadmap 1.3).</summary>
    internal Task<int> SaveStampsAsync(CancellationToken cancellationToken) => WriteAsync(cancellationToken);

    /// <summary>
    /// Saves field contacts a disposal has emptied (roadmap 1.17, D20), each with its concurrency token moved and checked, and nothing else a
    /// save does: a notice, a change row or a stamp of theirs would write about them again what is being removed. Only
    /// <c>FieldContactRemoval</c> calls it, in its transaction.
    /// </summary>
    internal Task<int> SaveDisposedAsync(CancellationToken cancellationToken)
    {
        if (ChangeTracker.Entries().FirstOrDefault(e => e.State is not EntityState.Unchanged && !e.Metadata.IsOwned()
                && e.Entity is not FieldContact { DisposedAtUtc: not null }) is { } other)
            throw new InvalidOperationException($"A disposal's save holds contacts that are disposed of, and nothing else; found a {other.Metadata.ClrType.Name}.");
        UpdateRowVersions();
        return WriteAsync(cancellationToken);
    }

    /// <summary>
    /// EF Core's own save, with none of this context's steps: the write <see cref="SaveChangesAsync(CancellationToken)"/> ends in,
    /// and the stamps' save. It calls the base class's overload that takes <c>acceptAllChangesOnSuccess</c> directly, because
    /// <see cref="DbContext.SaveChangesAsync(CancellationToken)"/> reaches it through the override below, which refuses.
    /// </summary>
    private Task<int> WriteAsync(CancellationToken cancellationToken) =>
        base.SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override int SaveChanges()
    {
        return SaveChangesAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Refused. EF Core's overloads that take <c>acceptAllChangesOnSuccess</c> would write past every step of
    /// <see cref="SaveChangesAsync(CancellationToken)"/>: the evidence append-only guard, the review freeze, the change and
    /// outbox rows, the custody digests, the restriction stamping and the dispatch. Save with <see cref="SaveChanges()"/> or
    /// <see cref="SaveChangesAsync(CancellationToken)"/>.
    /// </summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) => throw SaveSkippingThePipelineRefused();

    /// <inheritdoc cref="SaveChanges(bool)"/>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        throw SaveSkippingThePipelineRefused();

    private static InvalidOperationException SaveSkippingThePipelineRefused() => new(
        "AppDbContext does not save through EF Core's overloads that take acceptAllChangesOnSuccess: they would skip the "
        + "evidence guard, the review freeze, the change and outbox rows, the custody digests, the restriction stamping and the dispatch. "
        + "Call SaveChanges() or SaveChangesAsync(CancellationToken) instead.");

    private string? _reviewFreezeExemption;

    /// <inheritdoc />
    public void ExemptNextSaveFromReviewFreeze(string exemption)
    {
        if (!ReviewFreezeExemptions.All.Contains(exemption))
            throw new ArgumentException($"Unknown review freeze exemption: {exemption}.", nameof(exemption));
        _reviewFreezeExemption = exemption;
    }

    /// <summary>
    /// Asynchronously saves all changes made in this context to the underlying database, while collecting
    /// domain events from aggregate roots and storing them in the outbox for reliable processing.
    /// </summary>
    /// <remarks>
    /// This method implements the Outbox pattern for handling domain events:
    /// <list type="number">
    /// <item>Updates row versions for optimistic concurrency control.</item>
    /// <item>Collects domain events from tracked aggregate roots that have been added, modified, or deleted.</item>
    /// <item>Persists domain events to the OutboxMessages table for reliable, transactional event processing.</item>
    /// <item>Saves all changes to the database in a single transaction.</item>
    /// <item>Clears domain events from aggregate roots after successful persistence.</item>
    /// </list>
    /// This ensures that domain events are durably stored alongside the entity changes, preventing event loss
    /// and enabling reliable eventual consistency across the system.
    /// </remarks>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the asynchronous save operation.</param>
    /// <returns>A task that represents the asynchronous save operation. The task result contains the number of state entries
    /// written to the database.</returns>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Roadmap 1.11 (D6): the chain of custody is append-only and an evidence item is never deleted, in every save, with no
        // exemption, before anything else so a refused save writes nothing.
        var addedCustodyEvents = EvidenceAppendOnlyGuard.Apply(ChangeTracker);
        // Roadmap 1G.0 (D24): no interface engine worker saves an incident, arrest, citation or case, or a part of a report.
        InterfaceEngineSaveGuard.Apply(ChangeTracker);
        // Roadmap 1.29 (D2): a past value of an index record is not changed once it is written.
        IndexFactGuard.Apply(ChangeTracker);

        // Roadmap 1.1: refuse changes to a report waiting for review and record who changed each report, before
        // anything else so a refused save writes nothing. It does not move the incident's concurrency token (see
        // the spec's "Built differently": a child write committing in the same instant as a submit is a known gap).
        var exemption = _reviewFreezeExemption;
        _reviewFreezeExemption = null;
        await IncidentReviewFreeze.ApplyAsync(this, TryGetCurrentUserId(), exemption, cancellationToken);
        // Roadmap 1.1 PR 7: the same for arrest reports.
        await ArrestReviewFreeze.ApplyAsync(this, TryGetCurrentUserId(), exemption, cancellationToken);

        var contentChanges = UpdateContentVersions();
        // Roadmap 1.11 (D9, D11): a save that starts a hold on evidence moves the token of every active item it reaches, so a
        // disposition completing at the same moment fails and checks its holds again. Before the row versions are written.
        var heldItems = await EvidenceHoldTokens.ApplyAsync(this, cancellationToken);
        // D14: and the open disposition request each is on is told, as it is of an item whose class changes.
        await EvidenceDispositionMarks.ApplyAsync(this, heldItems, cancellationToken);
        UpdateRowVersions();
        AssignSqliteRecordNumbers();
        StampOwningUnits();
        // Roadmap 3.10: the list of numbers in use, by which the database refuses a second use of an incident's, an arrest's or a citation's.
        await RecordNumberList.ApplyAsync(this, cancellationToken);
        // Roadmap 1.29 (D4): what the index records this save changes said before, and say now, as dated facts.
        await KeepIndexHistoryAsync(cancellationToken);
        // Roadmap 1.3, PR 4c: a record created with a unit whose records are Sensitive or Internal from their creation
        // carries it from this save, through the ledger, with the unit on its access list (stamped below with the rest).
        await UnitDefaultRestrictions.ApplyAsync(this, TryGetCurrentUserId(), cancellationToken);
        // Roadmap 1.12 (D19): the reports this save creates or moves, which are given their areas once they are written (below).
        var reportsToStamp = await ReportAreaStamping.CollectAsync(this, TryGetCurrentTenantId(), cancellationToken);
        // Roadmap 2.2: note the records this save changes as the saving user's, for their "My recent work"; a new row is
        // written in this save, and the rest once it has succeeded (below).
        var notedChanges = await UserRecordChangeRecorder.NoteAsync(this, TryGetCurrentUserId(), TryGetActorAgencyId(), cancellationToken);
        Guid? tenantId = null;
        // Roadmap 1.11 (D21): the custody events whose change rows this save stamped with their digests.
        HashSet<Guid> stampedCustodyEvents = [];
        // Roadmap 1.20 PR 7b-2: the change rows that say nothing of who did it (IsAnotherAgencysOrder).
        HashSet<AuditLogReadModel> rowsOfAnotherAgencysOrder = [];
        // The outbox rows of this save's events and notices, in the order they are dispatched below.
        var outboxMessages = new List<OutboxMessage>();

        var domainEntities = ChangeTracker.Entries<AggregateRoot>()
            .Where(e =>
                e.State == EntityState.Added ||
                e.State == EntityState.Modified ||
                e.State == EntityState.Deleted)
            .ToList();

        var domainEvents = domainEntities
            .SelectMany(e => e.Entity.DomainEvents)
            .OfType<IDomainEvent>()
            .ToList();


        //TODO: Find a better way to differentiate between Non-Tenant and Tenant services
        // Only call CurrentTenantId when there are domain events to write.
        // Background services (e.g. LockCleanupService) may call SaveChangesAsync
        // without an HTTP context — those saves carry no domain events and must not
        // attempt to resolve the tenant from the request pipeline.
        if (domainEvents.Count > 0)
        {
            tenantId = CurrentTenantId;

            // The audit row names the user executing this save, never the aggregate's
            // CreatedBy/ModifiedBy: AuditInterceptor stamps those inside EF Core's save (WriteAsync),
            // i.e. after these rows are built, so they still hold the previous modifier (#119).
            var actorUserId = TryGetCurrentUserId();
            var actorDisplayNames = await ResolveActorDisplayNamesAsync(
                domainEvents, actorUserId, cancellationToken);

            var aggregatesById = domainEntities
                .Select(x => x.Entity)
                .GroupBy(x => x.Id)
                .ToDictionary(x => x.Key, x => x.Last());
            var actorAgencyId = TryGetActorAgencyId();
            CustodyEntries? custodyEntries = null;
            var changeRows = new List<(IDomainEvent Event, AuditLogReadModel Row)>();

            foreach (var domainEvent in domainEvents)
            {
                var outboxMessage = new OutboxMessage(domainEvent, tenantId.Value);
                OutboxMessages.Add(outboxMessage);
                outboxMessages.Add(outboxMessage);

                aggregatesById.TryGetValue(domainEvent.AggregateId, out var aggregate);
                var ofAnotherAgencysOrder = IsAnotherAgencysOrder(aggregate, actorAgencyId);
                var changeRow = AuditLogEntryFactory.CreateFromDomainEvent(
                    domainEvent,
                    tenantId.Value,
                    ofAnotherAgencysOrder ? null : actorUserId,
                    actorDisplayNames,
                    // An event about one agency's records raised by a jurisdiction-wide aggregate names its agency (D35).
                    domainEvent is IAgencyAuditedDomainEvent agencyEvent
                        ? agencyEvent.AgencyId
                        : ResolveAuditAgencyId(aggregate, actorAgencyId),
                    _identifierTokenizer);
                // Roadmap 1.11 (D21): a custody event's change row carries its keyed digest, in this save's transaction.
                if (domainEvent is EvidenceCustodyEventRecordedDomainEvent custodyEvent)
                {
                    await StampCustodyDigestAsync(changeRow, custodyEvent, custodyEntries ??= CustodyEntries.Of(ChangeTracker), cancellationToken);
                    stampedCustodyEvents.Add(custodyEvent.CustodyEventId);
                }
                if (ofAnotherAgencysOrder)
                    rowsOfAnotherAgencysOrder.Add(changeRow);
                AuditLogReadModels.Add(changeRow);
                if (!ofAnotherAgencysOrder)
                    changeRows.Add((domainEvent, changeRow));
            }

            KeepValues(changeRows);
        }
        else
        {
            KeepValues([]);
        }

        // Roadmap 1.11 (D21): every custody event this save adds has its change row with its digest, or nothing is written. An
        // event the item recorded without raising its domain event would otherwise be saved with neither.
        if (addedCustodyEvents.Any(id => !stampedCustodyEvents.Contains(id)))
            throw new InvalidOperationException(
                "A custody event is saved only with its change row and keyed digest (roadmap 1.11, D21); one in this save has neither.");

        // Each record given a new content version says so to its read model, through the outbox like a domain event
        // but not as one: nobody did this, so it writes no audit row. The jurisdiction is the record's own, so a save
        // with no signed-in user (background work) needs no tenant either.
        foreach (var (contentChanged, jurisdictionId) in contentChanges)
        {
            var outboxMessage = new OutboxMessage(contentChanged, jurisdictionId);
            OutboxMessages.Add(outboxMessage);
            outboxMessages.Add(outboxMessage);
        }

        // Roadmap 1.3, PR 4c: every audit row added in this save names the restrictable record it is about, read while the
        // parts that lead to it are as the row describes them, so the audit viewers can withhold it for good.
        await Audit.AuditRecordStamp.ApplyAsync(this, cancellationToken);

        // Roadmap 1.4: every change row added in this save, whether built above or added by a handler itself, carries
        // the request it was written in, so its access row and its change rows can be read together.
        var changeRowsAdded = StampChangeRows(rowsOfAnotherAgencysOrder);

        // Roadmap 1.3 (D14): restrictions and access grants are written in the save's own transaction, so no record is
        // committed visible when it should be restricted. A save that touches none of their inputs needs no transaction
        // of its own; one inside the caller's transaction joins it.
        var restrictionsTouched = RecordRestrictionStamper.Collect(this, TryGetCurrentUserId() is not null);
        // Roadmap 1.20 (D31): what is added about evidence holds the report it names, in the same transaction.
        var evidenceReports = EvidenceReportLock.Collect(this);
        var ownTransaction = (restrictionsTouched.Any || evidenceReports.Count > 0 || reportsToStamp.Count > 0) && Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        int result;
        var saved = false;
        try
        {
            await ReportRowLock.HoldAsync(this, evidenceReports, cancellationToken);
            result = await WriteAsync(cancellationToken);
            // Once the write has happened the caller's token no longer stops it (as for the dispatch below): the
            // restrictions and the commit complete it.
            if (restrictionsTouched.Any)
            {
                var savingUserId = TryGetCurrentUserId();
                await RecordRestrictionStamper.ApplyAsync(
                    this, restrictionsTouched, savingUserId, SavingUsersAccess(savingUserId), WriteAsync, CancellationToken.None);
            }
            if (reportsToStamp.Count > 0)
                await ReportAreaStamping.ApplyAsync(this, reportsToStamp, WriteAsync, CancellationToken.None);
            if (ownTransaction is not null)
                await ownTransaction.CommitAsync(CancellationToken.None);
            saved = true;
        }
        catch (DbUpdateException ex) when (RecordNumberList.RefusalOf(this, ex) is { } taken)
        {
            // Not a race to retry: another record has the number, and somebody has to choose another.
            throw taken;
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsCustodySequenceRace(ex))
        {
            throw new DbUpdateConcurrencyException(
                "Someone else recorded an act on this evidence item at the same moment. Read it again and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsInventorySequenceRace(ex))
        {
            throw new DbUpdateConcurrencyException(
                "Someone else scanned or closed this count at the same moment. Read it again and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsHoldLiftRace(ex))
        {
            throw new DbUpdateConcurrencyException("Someone else lifted this hold at the same moment. Read it again.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsDispositionRace(ex))
        {
            throw new DbUpdateConcurrencyException("Someone else acted on the disposition of one of these items at the same moment. Read it again.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsArrestTrackingRace(ex))
        {
            throw new DbUpdateConcurrencyException("Someone else changed this arrest's numbers, charges, custody record or affidavits at the same moment. Read them again and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsFamilyViolenceRace(ex))
        {
            throw new DbUpdateConcurrencyException("Someone else saved this incident's family violence section at the same moment. Read it again and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && (IsInterfaceHistoryRace(ex) || IsAcceptanceRuleRace(ex)))
        {
            throw new DbUpdateConcurrencyException(
                "Someone else changed this interface connection at the same moment. Read it again and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && LookupRace(ex) is { } lookupRace)
        {
            throw new DbUpdateConcurrencyException(lookupRace, ex);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && IsRestrictionRace(ex))
        {
            // Two saves wrote the same record's first restriction, the same grant or the same applied category at once
            // (roadmap 1.3, PR 4c): nothing of this one was committed. A conflict to read again and retry, not a fault.
            throw new DbUpdateConcurrencyException(
                "Someone else changed who may see this record at the same moment. Read it again and retry.", ex);
        }
        finally
        {
            if (!saved)
                KeptDeliveries?.NoteFailedSave();
            if (ownTransaction is not null)
                await ownTransaction.DisposeAsync();
        }

        if (notedChanges is not null)
            await CompleteNotedChangesAsync(notedChanges);

        // A successful command that recorded its change needs no second, access row (D5). Inside the caller's transaction
        // nothing is committed yet: the caller marks it once it is (carrying out a court order, roadmap 1.20 PR 4b), so that
        // the row of a request whose transaction was rolled back does not say that its change was saved.
        if (changeRowsAdded && Database.CurrentTransaction is null)
            AuditScope.Current?.MarkChangeRowsWritten();
        else if (changeRowsAdded)
            KeptDeliveries?.NoteChangeRows();

        // Clear events only after successful save
        foreach (var entity in domainEntities)
        {
            entity.Entity.ClearDomainEvents();
            (entity.Entity as IHasIndexHistory)?.HistoryOrigins.Clear();
        }

        // Dispatch synchronously for immediate in-process consistency, and mark what was delivered, so that the
        // outbox processor delivers only what this could not. An event can still arrive twice (the process stopped
        // between the dispatch and the mark, or the processor took the row meanwhile); projection handlers are
        // idempotent, so that is safe: a record's projection writes its row again from the record as it stands.
        // The content-version notices go last: a record's projection has then already written the row for the
        // record's own events, and the notice finds it current (or brings it up to date where no event did).
        if (contentChanges.Count > 0)
        {
            domainEvents.AddRange(contentChanges.Select(change => change.Event));
            // A save with notices only resolved no tenant above: a failed dispatch then names the records' own
            // jurisdiction in its log line, not none.
            tenantId ??= contentChanges[0].JurisdictionId;
        }
        if (domainEvents.Count > 0 && KeptDeliveries is { } kept)
        {
            // A shared save (roadmap 4.13, E20 step 5): nothing is delivered before its commit. The outbox rows are
            // written with the save; the events are kept and dispatched once, on an ordinary context, after it
            // (DeliverKeptAsync), so no handler runs inside the open transaction or on this context.
            kept.Keep(domainEvents, outboxMessages, tenantId);
        }
        else if (domainEvents.Count > 0)
        {
            // Inside InOneTransactionAsync nothing is committed yet: the handlers, each on a connection of its own, would
            // read the records as they were. Its events are dispatched once it has committed.
            if (_heldForCommit is not null)
                _heldForCommit.Add((domainEvents, tenantId, outboxMessages));
            else
                await DispatchAndMarkAsync(domainEvents, tenantId, outboxMessages);
        }

        return result;
    }

    /// <summary>The saves made inside <see cref="InOneTransactionAsync{T}"/> while it runs: their events wait for its commit.</summary>
    private List<(List<IDomainEvent> Events, Guid? TenantId, List<OutboxMessage> Rows)>? _heldForCommit;

    private async Task DispatchAndMarkAsync(IReadOnlyList<IDomainEvent> domainEvents, Guid? tenantId, IReadOnlyList<OutboxMessage> outboxMessages)
    {
        var delivered = await DispatchCommittedEventsAsync(domainEvents, tenantId);
        // Only an event delivered in the jurisdiction its outbox row names is marked. The handlers read through
        // this scope's jurisdiction filter, so a record of another jurisdiction is one they cannot see, and they
        // leave its row alone without failing: a notice for a record saved from a scope with another tenant, or
        // with none that can be told. The processor delivers each row in the row's own jurisdiction.
        var deliveredIn = TryGetCurrentTenantId();
        await MarkDeliveredAsync(delivered
            .Select(index => outboxMessages[index])
            .Where(message => message.JurisdictionId == deliveredIn)
            .ToList());
    }

    /// <summary>
    /// While this context is a shared save's (<see cref="SharedSaveScope"/>, roadmap 4.13, E20): where its saves keep
    /// their events instead of dispatching them. Null on every other context.
    /// </summary>
    internal SharedSaveScope.KeptDeliveries? KeptDeliveries { get; set; }

    /// <summary>
    /// Delivers the events a shared save kept, after its commit, on this ordinary context: dispatched once and their
    /// outbox rows marked, as a save does for its own. What cannot be delivered is the outbox processor's, as there.
    /// </summary>
    internal Task DeliverKeptAsync(IReadOnlyList<IDomainEvent> domainEvents, IReadOnlyList<OutboxMessage> outboxMessages, Guid? tenantId) =>
        DispatchAndMarkAsync(domainEvents, tenantId, outboxMessages);

    /// <summary>
    /// Moves the saving user's rows forward and prunes them (roadmap 2.2, <see cref="UserRecordChangeRecorder.CompleteAsync"/>)
    /// once the save has succeeded, so a save that failed changes none of them. The caller's token no longer stops it, as
    /// for the dispatch below. Outside a transaction of the caller's (carrying out a court order opens one, and so does a shared save), a failure
    /// is logged and the committed change still returns: the rows are a convenience, and the user's next change puts them
    /// right.
    /// </summary>
    private async Task CompleteNotedChangesAsync(UserRecordChangeRecorder.Noted noted)
    {
        if (Database.CurrentTransaction is not null)
        {
            // Part of the caller's transaction, as the save is.
            await UserRecordChangeRecorder.CompleteAsync(this, noted, CancellationToken.None);
            return;
        }

        try
        {
            await UserRecordChangeRecorder.CompleteAsync(this, noted, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not bring the saving user's recent changes up to date after a save; their home page may list an older time.");
        }
    }

    /// <summary>How long one committed event's in-process handlers may run (<see cref="ApplicationMaintenanceOptions.ImmediateDispatchTimeout"/>).</summary>
    private readonly TimeSpan _immediateDispatchTimeout;

    /// <summary>The longest timeout a <see cref="CancellationTokenSource"/> takes (about 24.8 days).</summary>
    private static readonly TimeSpan LongestDispatchTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// The configured timeout: the default when it is not positive (zero would give up on every dispatch at once), and
    /// at most <see cref="LongestDispatchTimeout"/> (a longer one, meant as "no timeout", would make every
    /// <see cref="CancellationTokenSource"/> throw and leave every event to the outbox).
    /// </summary>
    private static TimeSpan ImmediateDispatchTimeoutOrDefault(ApplicationMaintenanceOptions? options)
    {
        var configured = options?.ImmediateDispatchTimeout;
        if (configured is not { } timeout || timeout <= TimeSpan.Zero)
            return new ApplicationMaintenanceOptions().ImmediateDispatchTimeout;
        return timeout > LongestDispatchTimeout ? LongestDispatchTimeout : timeout;
    }

    /// <summary>
    /// Brings the read models up to date with a save whose transaction has committed. Cancelling the caller's token
    /// cannot stop it: that token (an HTTP request's <c>RequestAborted</c> when a browser aborts its fetch, a navigation,
    /// a closed tab, a proxy timeout) was for the write, and the write has happened, so a search, list or count must show
    /// it when the save returns. Each event has a token of its own that is cancelled after
    /// <see cref="ApplicationMaintenanceOptions.ImmediateDispatchTimeout"/>. The dispatch still awaits its handlers: a
    /// handler ends early only where it observes the token (between database commands; on SQLite a command waiting on a
    /// locked database ends at the provider's command timeout), and a handler's own save starts a dispatch with a
    /// timeout of its own. When an event fails (a handler error, or the cancelled token), it and the events after it
    /// are left to the outbox processor rather than dispatched here out of order: a handler may count on the events
    /// before its own having been handled. The processor delivers them in <c>OccurredOnUtc</c> order. Nothing is
    /// lost: every outbox row was written in the same transaction, and only the rows of the events returned here are
    /// marked processed (<see cref="MarkDeliveredAsync"/>).
    /// </summary>
    /// <returns>
    /// The positions of the events delivered to all their handlers, none of which asked for the outbox's delivery
    /// (<see cref="DomainEventDelivery.LeaveToOutbox"/>: a handler that could not do all of the event's work in the
    /// saving user's scope). Such an event is not a failure, and the events after it are still dispatched.
    /// </returns>
    private async Task<IReadOnlyList<int>> DispatchCommittedEventsAsync(IReadOnlyList<IDomainEvent> domainEvents, Guid? tenantId)
    {
        // Projections keep every record's read model, restricted ones included (roadmap 1.3, D19).
        using var system = SystemAccess.Begin();
        var delivered = new List<int>(domainEvents.Count);
        for (var i = 0; i < domainEvents.Count; i++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(_immediateDispatchTimeout);
                using var delivery = DomainEventDelivery.Begin();
                await _domainEventDispatcher.DispatchAsync(domainEvents[i], timeout.Token);
                if (!delivery.LeftToOutbox)
                    delivered.Add(i);
            }
            catch (Exception ex)
            {
                var leftToOutbox = domainEvents.Skip(i).ToList();
                _logger.LogError(
                    ex,
                    "Immediate domain event dispatch failed after commit. Write model changes succeeded and the outbox will retry asynchronously. TenantId: {TenantId}; AggregateIds: {AggregateIds}; EventTypes: {EventTypes}",
                    tenantId,
                    leftToOutbox.Select(domainEvent => domainEvent.AggregateId).Distinct().ToArray(),
                    leftToOutbox.Select(domainEvent => domainEvent.GetType().Name).Distinct().ToArray());
                return delivered;
            }
        }

        return delivered;
    }

    /// <summary>
    /// Marks the outbox rows of the events the immediate dispatch delivered as processed, so the outbox processor
    /// delivers only what the dispatch could not: the event it failed on and those after it, an event a handler left
    /// to the outbox, an event delivered in another jurisdiction's scope than its row names, and every event of a
    /// save whose process stopped before this point. At-least-once still holds.
    /// Without the mark the processor delivered every event a second time, minutes late under write load.
    /// <para>
    /// One statement, on rows nobody has claimed: a row the processor took in the meantime (it is delivering the
    /// event, or has delivered it or failed it for good) is left to the processor, and a claim the processor makes
    /// with the row as it read it before the mark is refused by the new <c>RowVersion</c>. A row the processor tried
    /// and gave back for a retry is unclaimed, and is marked: this delivery finished what that attempt did not.
    /// The mark never fails the save, whose write has committed: if it cannot be written, the processor delivers the
    /// events again, which is harmless.
    /// </para>
    /// <para>
    /// Nothing is marked for a save inside a transaction its caller opened. That save has not committed: its
    /// handlers, each on a connection of its own, could not see what it wrote and left their rows alone without
    /// failing, and the mark would commit with it. The processor delivers those events once the caller has committed.
    /// </para>
    /// </summary>
    private async Task MarkDeliveredAsync(IReadOnlyList<OutboxMessage> delivered)
    {
        if (delivered.Count == 0)
            return;

        var ids = delivered.Select(message => message.Id).ToList();
        try
        {
            // The caller's own transaction is still open: see above. (Asked in here, since a context disposed during
            // the dispatch answers with an exception, and the mark never fails the save.)
            if (Database.CurrentTransaction is not null)
                return;

            var processedOnUtc = DateTime.UtcNow;
            var rowVersion = Guid.NewGuid().ToByteArray();
            // Not the caller's token: the events are delivered, and this only records that. A token of its own, as
            // each event's dispatch has, so that a database that does not answer cannot hold the save for longer.
            using var timeout = new CancellationTokenSource(_immediateDispatchTimeout);
            // The ids go as one array parameter on PostgreSQL. SQLite, the tests' database, takes one parameter per
            // id and at most about 32,000 of them: a save with more events than that would fail the mark there,
            // which is caught below, and the processor would deliver them.
            await OutboxMessages
                .Where(m => ids.Contains(m.Id)
                            && m.ProcessedOnUtc == null
                            && m.ProcessingStartedOnUtc == null
                            && !m.IsFailedPermanently)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(m => m.ProcessedOnUtc, processedOnUtc)
                        .SetProperty(m => m.Error, (string?)null)
                        .SetProperty(m => m.RowVersion, rowVersion),
                    timeout.Token);

            // The rows were changed past the change tracker: a later read through this context takes them from the
            // database, not from the copies this save added.
            foreach (var message in delivered)
                Entry(message).State = EntityState.Detached;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not mark {Count} delivered outbox messages processed; the outbox processor will deliver them again.",
                delivered.Count);
        }
    }

    /// <summary>
    /// Roadmap 1.11 (D21): adds to a custody event's change row the event's keyed digest, the custody key's id and the format
    /// version (<see cref="Audit.Integrity.CustodyDigest"/>), made from the event and its item as this save inserts them, so the
    /// row and the event commit together and the MAC'd trail vouches for the custody table. A context with no custody key, or a
    /// key that cannot be loaded or made, refuses the save: no custody event is written without its digest.
    /// </summary>
    private async Task StampCustodyDigestAsync(
        AuditLogReadModel changeRow, EvidenceCustodyEventRecordedDomainEvent recorded, CustodyEntries entries,
        CancellationToken cancellationToken)
    {
        if (_custodyKeys is null)
            throw new InvalidOperationException(
                "A custody event is saved only with its keyed digest in its change row (roadmap 1.11, D21), and this context has no custody key.");

        // The guard (first in the save) has checked that each event added is saved with its item, whose state it moves.
        if (!entries.AddedEvents.TryGetValue(recorded.CustodyEventId, out var custodyEvent))
            throw new InvalidOperationException("A custody event's change row is written only in the save that inserts the event (D21).");
        var item = entries.Items[custodyEvent.EvidenceItemId];

        var key = await _custodyKeys.CurrentAsync(cancellationToken);
        var stamp = Audit.Integrity.CustodyDigest.Stamp(key, custodyEvent, item);
        changeRow.ScrubPayload(payload => Audit.Integrity.CustodyDigest.WithStamp(payload, stamp));
    }

    /// <summary>
    /// The custody events this save inserts and the evidence items it tracks, by id: read from the change tracker once per save
    /// (each read runs change detection over every tracked entity), not once per custody event.
    /// </summary>
    private sealed record CustodyEntries(
        IReadOnlyDictionary<Guid, Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> AddedEvents,
        IReadOnlyDictionary<Guid, Modules.Records.Domain.Entities.Evidence.EvidenceItem> Items)
    {
        public static CustodyEntries Of(ChangeTracker tracker) => new(
            tracker.Entries<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent>()
                .Where(e => e.State == EntityState.Added)
                .ToDictionary(e => e.Entity.Id, e => e.Entity),
            tracker.Entries<Modules.Records.Domain.Entities.Evidence.EvidenceItem>()
                .ToDictionary(e => e.Entity.Id, e => e.Entity));
    }

    /// <summary>
    /// Stamps each change row added in this save with the current request's correlation id and origin (roadmap 1.4), masks
    /// the typed text in its payload (PR 5b), and says whether there were any. Access rows (<see cref="AuditLogReadModel.Category"/> other than <c>Change</c>) are
    /// already stamped by their writer. Outside a request (background work) the rows stay <c>System</c>, and in one so do those of <paramref name="withoutOrigin"/>.
    /// </summary>
    private bool StampChangeRows(IReadOnlySet<AuditLogReadModel> withoutOrigin)
    {
        var scope = AuditScope.Current;
        var any = false;
        foreach (var entry in ChangeTracker.Entries<AuditLogReadModel>())
        {
            // An access row names its request; a Change-kind access row (a refused or failed command) shares the
            // Category but is not a change row, and must not mark the scope as having recorded a change.
            if (entry.State != EntityState.Added || entry.Entity.Category != AuditCategories.Change)
                continue;

            // An entry that holds values alone does not say what was asked, so the request's own entry is written beside it.
            any |= entry.Entity.EventType != RecordValueCapture.EntryEventType;
            if (scope is not null && withoutOrigin.Contains(entry.Entity))
                entry.Entity.StampOrigin(scope.CorrelationId, AuditSources.System, clientAddress: null, sessionId: null);
            else if (scope is not null)
                entry.Entity.StampOrigin(scope.CorrelationId, scope.Source, scope.ClientAddress, scope.SessionId);

            // A reason a handler wrote into its own row (a duplicate override's) is typed text, masked as an event's is.
            entry.Entity.ScrubPayload(payload => AuditLogEntryFactory.ScrubTypedTextPayload(payload, _identifierTokenizer));
        }
        return any;
    }

    /// <summary>
    /// Which agency's audit trail a row belongs to (issue #118): the owner of an agency-owned
    /// aggregate or of its settings, picklists and roles (<see cref="IAgencyAudited"/>); none for the shared master index (names, locations, identifiable property items), whose history every
    /// agency in the jurisdiction can see; otherwise the acting user's agency, so that e.g.
    /// narratives and links written while working an incident stay with that agency.
    /// </summary>
    private static Guid? ResolveAuditAgencyId(AggregateRoot? aggregate, Guid? actorAgencyId) => aggregate switch
    {
        IAgencyOwned owned => owned.AgencyId,
        // An agency's settings, picklists and roles: its own trail, even when a jurisdiction admin changed them (1.26).
        IAgencyAudited { AgencyId: var agencyId } when agencyId != Guid.Empty => agencyId,
        // An item that cannot be told apart is its agency's only (roadmap 1.10, D6), and so is its history.
        PropertyItem { IsIdentifiable: false } item => item.AgencyId,
        // An unidentified vehicle is its agency's only (roadmap 1.9, D1), and so is its history.
        Vehicle { IsIdentified: false } vehicle => vehicle.AgencyId,
        Name or Location or PropertyItem or Vehicle => null,
        _ => actorAgencyId
    };

    /// <summary>
    /// The save changes a court order of another agency than the one the user works in. Only the lift of an order that sealed does, and the end of
    /// a record's line that kept it closed (PR 7b-3), when the other order takes over what was kept of a name (<c>CourtOrder.KeepNameField</c>, roadmap 1.20
    /// PR 7b-2). The register is each agency's own (D21), so the row in that agency's trail is the system's: no user, address or session, which would say
    /// whose order was lifted. The correlation id stays, by which the row can be put beside the lift's own, in the trail of the agency that lifted.
    /// </summary>
    private static bool IsAnotherAgencysOrder(AggregateRoot? aggregate, Guid? actorAgencyId) =>
        aggregate is CourtOrder order && actorAgencyId is { } own && order.AgencyId != own;

    private Guid? TryGetActorAgencyId()
    {
        var scope = ResolveAgencyScope();
        return scope.IsScoped && scope.AgencyId != Guid.Empty ? scope.AgencyId : null;
    }

    private (bool IsScoped, Guid AgencyId) ResolveAgencyScope()
    {
        if (_agencyScope.HasValue)
            return _agencyScope.Value;

        // Not cached until a user is known: a context created before sign-in state is
        // available must not stay unscoped for the rest of its life.
        if (TryGetCurrentUserId() is null && !_tenantProvider.WorksForOneAgency)
            return (false, Guid.Empty);

        Guid agencyId;
        try
        {
            agencyId = _tenantProvider.GetAgencyId();
        }
        catch (Exception)
        {
            agencyId = Guid.Empty;
        }

        _agencyScope = (true, agencyId);
        return _agencyScope.Value;
    }

    /// <summary>
    /// The jurisdiction this scope's queries are limited to, or null where there is none to tell (background work
    /// that set no tenant; a principal with no jurisdiction).
    /// </summary>
    private Guid? TryGetCurrentTenantId()
    {
        try
        {
            var tenantId = CurrentTenantId;
            return tenantId == Guid.Empty ? null : tenantId;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Guid? TryGetCurrentUserId()
    {
        try
        {
            var userId = _tenantProvider.GetUserId();
            return userId == Guid.Empty ? null : userId;
        }
        catch (Exception)
        {
            // Background work (startup seeding, maintenance) has no signed-in user, and some
            // tenant providers throw rather than return Guid.Empty when the claim is missing.
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<Guid, string>?> ResolveActorDisplayNamesAsync(
        IReadOnlyList<IDomainEvent> domainEvents,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        if (_userLookupService is null)
            return null;

        var actorIds = domainEvents
            .SelectMany(e => AuditLogEntryFactory.NamedUsers(e, actorUserId))
            .Distinct()
            .ToList();

        if (actorIds.Count == 0)
            return null;

        try
        {
            return await _userLookupService.GetDisplayNamesAsync(actorIds, cancellationToken);
        }
        catch (Exception ex)
        {
            // A display-name lookup failure must never block the write; the row still has the
            // user ID and the viewer resolves the name at read time.
            _logger.LogWarning(ex, "Could not resolve audit actor display names; writing audit rows without them.");
            return null;
        }
    }

    /// <summary>
    /// For the tests only (SQLite, roadmap 1.6D decision D2). SQLite has no identity column outside a key, so
    /// RecordNumber (an identity column on PostgreSQL) is assigned here for newly added aggregates. Mirrors the
    /// PostgreSQL start values in the entity configurations (10000 for most aggregates, 20000 for Location, 30000 for
    /// Narrative, 40000 for PropertyItem, 50000 for Vehicle and for ProtectionOrder, 60000 for Warrant, 70000 for
    /// FieldContact, 80000 for EvidenceInventory, 90000 for EvidenceDispositionRequest) and increments by one, keeping the short, sequential, URL-friendly numbers
    /// users expect. No-op on PostgreSQL.
    /// </summary>
    private void AssignSqliteRecordNumbers()
    {
        if (!Database.IsSqlite())
            return;

        AssignSqliteRecordNumbers<Incident>(seed: 10000);
        AssignSqliteRecordNumbers<Arrest>(seed: 10000);
        AssignSqliteRecordNumbers<Citation>(seed: 10000);
        AssignSqliteRecordNumbers<Name>(seed: 10000);
        AssignSqliteRecordNumbers<Location>(seed: 20000);
        AssignSqliteRecordNumbers<Narrative>(seed: 30000);
        AssignSqliteRecordNumbers<PropertyItem>(seed: 40000);
        AssignSqliteRecordNumbers<Vehicle>(seed: 50000);
        AssignSqliteRecordNumbers<ProtectionOrder>(seed: 50000);
        AssignSqliteRecordNumbers<Warrant>(seed: 60000);
        AssignSqliteRecordNumbers<FieldContact>(seed: 70000);
        AssignSqliteRecordNumbers<Modules.Records.Domain.Entities.Evidence.EvidenceInventory>(seed: 80000);
        AssignSqliteRecordNumbers<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionRequest>(seed: 90000);
    }

    private void AssignSqliteRecordNumbers<T>(long seed) where T : class
    {
        var added = ChangeTracker.Entries<T>()
            .Where(e => e.State == EntityState.Added
                        && (long)e.Property("RecordNumber").CurrentValue! <= 0)
            .ToList();

        if (added.Count == 0)
            return;

        // Highest existing number for this entity, ignoring soft-delete / tenant filters
        // (RecordNumber is unique table-wide).
        var max = Set<T>()
            .IgnoreQueryFilters()
            .Select(x => (long?)EF.Property<long>(x, "RecordNumber"))
            .Max() ?? (seed - 1);

        foreach (var entry in added)
            entry.Property("RecordNumber").CurrentValue = ++max;
    }

    /// <summary>
    /// Columns of a lockable record that are not its content: the lock, the audit stamps, the concurrency tokens and the
    /// event counter. A change to any other column of the record's own row gives it a new content version.
    /// </summary>
    internal static readonly IReadOnlySet<string> NonContentColumns = new HashSet<string>(
        global::Shared.Infrastructure.Audit.AuditInterceptor.LockColumns
            .Concat(global::Shared.Infrastructure.Audit.AuditInterceptor.ConcurrencyColumns)
            .Concat(["CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy"]),
        StringComparer.Ordinal);

    /// <summary>
    /// 1.25 PR 5: a lockable record gets a new content version when it is added or one of its own content columns
    /// changes. Lock steps change only the lock columns, and a read-model rebuild or replay writes read models, not
    /// records, so neither moves it. What a save keeps in other tables (owned NIBRS segments, links, snapshots,
    /// profile items) does not move it here; a save handler that changes such a thing with the record calls
    /// <c>MarkContentChanged</c> itself.
    /// <para>Returns a notice for each record of a type whose read model carries the version its content was copied
    /// with (<see cref="ContentChangedNotice"/>) that this save gives a new version, whoever moved it: this method, or
    /// a handler's own <c>MarkContentChanged</c>. The record's projection writes its row again on it, so the row never
    /// keeps an older version than its record (which would refuse every save made from it). And one for a mark a person put on an
    /// arrest or lifted (roadmap 1G.0 PR 12b), which moves no version.</para>
    /// </summary>
    private List<(IDomainEvent Event, Guid JurisdictionId)> UpdateContentVersions()
    {
        var notices = new List<(IDomainEvent Event, Guid JurisdictionId)>();
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is RecordRestriction { RecordType: RestrictableRecordTypes.Arrest } mark && entry.State is EntityState.Added or EntityState.Modified)
                notices.Add((new RecordRestrictionChangedDomainEvent(mark.RecordId, mark.RecordType), mark.JurisdictionId));
            if (entry.Entity is not IContentVersioned record || entry.Metadata.IsOwned())
                continue;

            var changed = entry.State == EntityState.Added
                ? record.ContentVersion == Guid.Empty
                : entry.State == EntityState.Modified
                  && entry.Properties.Any(p => p.IsModified
                      && !NonContentColumns.Contains(p.Metadata.Name)
                      && !record.IsSavedSeparately(p.Metadata.Name));
            if (changed)
                record.MarkContentChanged();

            // A new record, a version this method just moved, or one a handler moved itself before the save.
            var moved = entry.State == EntityState.Added
                || changed
                || (entry.State == EntityState.Modified && entry.Property(nameof(IContentVersioned.ContentVersion)).IsModified);
            if (moved && ContentChangedNotice(entry.Entity) is { } notice)
                notices.Add(notice);
        }
        return notices;
    }

    /// <summary>
    /// The notice for a record whose read model carries its content version: names, incidents, arrests, citations,
    /// locations, narratives and field contacts. Null for every other versioned record, whose answers take the version from the
    /// record itself (<c>RecordVersionBehavior</c>).
    /// </summary>
    private static (IDomainEvent Event, Guid JurisdictionId)? ContentChangedNotice(object record) => record switch
    {
        Incident incident => (new RecordContentChangedDomainEvent<Incident>(incident.Id), incident.JurisdictionId),
        Name name => (new RecordContentChangedDomainEvent<Name>(name.Id), name.JurisdictionId),
        Arrest arrest => (new RecordContentChangedDomainEvent<Arrest>(arrest.Id), arrest.JurisdictionId),
        Citation citation => (new RecordContentChangedDomainEvent<Citation>(citation.Id), citation.JurisdictionId),
        Location location => (new RecordContentChangedDomainEvent<Location>(location.Id), location.JurisdictionId),
        Narrative narrative => (new RecordContentChangedDomainEvent<Narrative>(narrative.Id), narrative.JurisdictionId),
        // One being disposed of has no row to write again (roadmap 1.17, D20).
        FieldContact { DisposedAtUtc: null } contact => (new RecordContentChangedDomainEvent<FieldContact>(contact.Id), contact.JurisdictionId),
        _ => null,
    };

    private void UpdateRowVersions()
    {
        //var entries = ChangeTracker.Entries<AggregateRoot>()
        //    .Where(e => e.State == EntityState.Modified);
        //changed to below. When AggregateRoot type is specified,
        //  then Entites like OutboxMessage don't populate RowVersion
        // Include Added so SQLite (which lacks server-generated rowversion) gets a seed value.
        var entries = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Modified || e.State == EntityState.Added);

        foreach (var entry in entries)
        {
            if (entry.Metadata.FindProperty("RowVersion") is null)
                continue;

            var prop = entry.Property("RowVersion");
            prop.CurrentValue = Guid.NewGuid().ToByteArray();
        }
    }


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Roadmap 1.14 (D11): trigram indexes serve the search's case-insensitive contains. A trusted extension since
        // PostgreSQL 13, so the database's owner creates it without being a superuser. SQLite ignores the annotation.
        modelBuilder.HasPostgresExtension("pg_trgm");

        ApplyGlobalFilters(modelBuilder);

        ApplyJurisdictionConfiguration(modelBuilder);

        ApplyVisibilityFilters(modelBuilder);
        ApplyNameVisibilityFilter(modelBuilder);

        // Automatically apply all IEntityTypeConfiguration
        // These should be defined in the same assembly as AppDbContext and
        //  implement IEntityTypeConfiguration<T> for each entity type.
        // Store these configurations in Persistence/Configurations folder for better organization.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Every provider: whether each DateTime is a UTC instant or a local value. PostgreSQL enforces
        // it; applying it everywhere keeps the SQLite tests and production reading the same kinds.
        DateTimeKindConvention.Apply(modelBuilder, postgres: Database.IsNpgsql());

        // Every provider: each RowVersion is a concurrency token the application fills, so the tests and
        // production check the same thing.
        UseApplicationRowVersions(modelBuilder);

        // The entity configurations are written for PostgreSQL (roadmap 1.6D). SQLite, the tests' database, needs
        // a few things said differently.
        if (Database.IsSqlite())
            ApplySqliteOverrides(modelBuilder);
    }

    /// <summary>
    /// For the tests only: SQLite is their database (roadmap 1.6D, decision D2), and the demo and every deployment run
    /// PostgreSQL. Restates what the PostgreSQL configurations say in a way SQLite cannot follow.
    /// </summary>
    private static void ApplySqliteOverrides(ModelBuilder modelBuilder)
    {
        // SQLite has no identity column outside a key. On PostgreSQL RecordNumber is an identity column with a start
        // value (UseIdentityByDefaultColumn and HasIdentityOptions in each configuration), giving the short,
        // sequential numbers (10000, 10001, ...) that appear in URLs. The tests get the same numbers from
        // AssignSqliteRecordNumbers() during SaveChanges, so here the column is application-generated
        // (ValueGeneratedNever) rather than left for the database to fill.
        modelBuilder.Entity<Incident>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Arrest>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Citation>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Name>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Location>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Narrative>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<PropertyItem>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Vehicle>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<ProtectionOrder>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Warrant>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<FieldContact>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceInventory>().Property(x => x.RecordNumber).ValueGeneratedNever();
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionRequest>().Property(x => x.RecordNumber).ValueGeneratedNever();

        // The tests have always built this unique index without its filter, so at most one Incident per
        // (Jurisdiction, Agency) may have a blank IncidentNum there. PostgreSQL keeps the filter
        // (PostgresModelTests.TheIncidentNumberIndex_KeepsItsFilter); the sequence counter assigns real numbers quickly.
        modelBuilder.Entity<Incident>()
            .HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.IncidentNum })
            .IsUnique()
            .HasFilter(null);
    }

    /// <summary>
    /// Makes every <c>RowVersion</c> a concurrency token the application fills (<see cref="UpdateRowVersions"/>), on
    /// every provider: neither PostgreSQL nor SQLite generates a row version, and an entity whose configuration does
    /// not mention the property (most aggregates) is covered too.
    /// </summary>
    private static void UseApplicationRowVersions(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var rowVersionProp = entityType.FindProperty("RowVersion");
            if (rowVersionProp is null || rowVersionProp.ClrType != typeof(byte[]))
                continue;

            rowVersionProp.ValueGenerated = ValueGenerated.Never;
            rowVersionProp.IsConcurrencyToken = true;
        }
    }


    /// <summary>
    /// Global query filters, named so a query can switch one off and keep the rest
    /// (see <see cref="QueryFilterNames"/>). <c>IgnoreQueryFilters()</c> with no names still
    /// switches all of them off.
    /// </summary>
    private void ApplyGlobalFilters(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var clrType = entityType.ClrType;
            if (!typeof(AggregateRoot).IsAssignableFrom(clrType))
                continue;

            var entity = modelBuilder.Entity(clrType);
            var context = Expression.Constant(this);

            // Soft delete (IsDeleted)
            {
                var e = Expression.Parameter(clrType, "e");
                var notDeleted = Expression.Equal(
                    Expression.Property(e, nameof(AggregateRoot.IsDeleted)),
                    Expression.Constant(false));
                entity.HasQueryFilter(QueryFilterNames.SoftDelete, Expression.Lambda(notDeleted, e));
            }

            // Jurisdiction (tenant)
            {
                var e = Expression.Parameter(clrType, "e");
                var tenantMatch = Expression.Equal(
                    Expression.Property(e, nameof(IMultiTenant.JurisdictionId)),
                    Expression.Property(context, nameof(CurrentTenantId)));
                entity.HasQueryFilter(QueryFilterNames.Jurisdiction, Expression.Lambda(tenantMatch, e));
            }

            // Agency: incidents, arrests and citations belong to one agency. Names and
            // locations are a shared master index and are visible to every agency in the
            // jurisdiction (issue #118).
            if (typeof(IAgencyOwned).IsAssignableFrom(clrType))
            {
                var e = Expression.Parameter(clrType, "e");
                var unscoped = Expression.Not(Expression.Property(context, nameof(IsAgencyScoped)));
                var agencyMatch = Expression.Equal(
                    Expression.Property(e, nameof(IAgencyOwned.AgencyId)),
                    Expression.Property(context, nameof(CurrentAgencyId)));
                entity.HasQueryFilter(
                    QueryFilterNames.Agency,
                    Expression.Lambda(Expression.OrElse(unscoped, agencyMatch), e));
            }
        }
    }

    private void ApplyReportFactFilters<TFact>(ModelBuilder modelBuilder)
        where TFact : class, IReportFact
    {
        modelBuilder.Entity<TFact>().HasQueryFilter(QueryFilterNames.Jurisdiction, f => f.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<TFact>().HasQueryFilter(QueryFilterNames.Agency, f => !IsAgencyScoped || f.AgencyId == CurrentAgencyId);
    }

    private void ApplyJurisdictionConfiguration(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<JurisdictionConfiguration>(builder =>
        {
            builder.HasKey(x => x.Id);

            builder.HasIndex(x => x.JurisdictionId)
                   .IsUnique();
        });

        // AgencySequenceCounter is not an AggregateRoot so the global filter doesn't apply; add tenant filter manually
        modelBuilder.Entity<AgencySequenceCounter>()
            .HasQueryFilter(c => c.JurisdictionId == CurrentTenantId);

        // The list of numbers in use (roadmap 3.10): not an AggregateRoot, so its two filters by hand, named as theirs are.
        modelBuilder.Entity<RecordNumberInUse>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, n => n.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<RecordNumberInUse>()
            .HasQueryFilter(QueryFilterNames.Agency, n => !IsAgencyScoped || n.AgencyId == CurrentAgencyId);

        // The past values of index records (roadmap 1.29): the jurisdiction's, as the records are, so no agency filter.
        modelBuilder.Entity<IndexFact>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, f => f.JurisdictionId == CurrentTenantId);

        // Not an AggregateRoot either.
        modelBuilder.Entity<NameDuplicateScanState>()
            .HasQueryFilter(c => c.JurisdictionId == CurrentTenantId);

        // An issued release copy's file (roadmap 1.19): not an AggregateRoot, so it gets the jurisdiction and agency
        // filters by hand, named as theirs are.
        modelBuilder.Entity<ReleaseCopyFile>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ReleaseCopyFile>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // A final letter's file (roadmap 3.4): the same, by hand.
        modelBuilder.Entity<ReleaseLetterFile>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ReleaseLetterFile>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // A request's cost statements and payments (roadmap 3.4): not AggregateRoots either, so the same by hand.
        modelBuilder.Entity<ReleaseFeeStatement>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ReleaseFeeStatement>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<ReleasePayment>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ReleasePayment>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // The kept PDF of an affidavit's print (post-MVP item 12, PR 2): not an AggregateRoot, so it gets the jurisdiction and agency
        // filters by hand, named as theirs are.
        modelBuilder.Entity<ArrestAffidavitFile>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ArrestAffidavitFile>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // A NIBRS submission's file, its responses and their result lines (roadmap 1.15, D24): not AggregateRoots, so the
        // same filters by hand. The submission's items are owned, and read only through it.
        modelBuilder.Entity<NibrsSubmissionStoredFile>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<NibrsSubmissionStoredFile>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<NibrsSubmissionResponse>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<NibrsSubmissionResponse>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<NibrsSubmissionResult>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<NibrsSubmissionResult>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // A field contact's holds (roadmap 1.17, D19): rows of their own beside the contact and not AggregateRoots, the same.
        modelBuilder.Entity<FieldContactHold>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, h => h.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<FieldContactHold>()
            .HasQueryFilter(QueryFilterNames.Agency, h => !IsAgencyScoped || h.AgencyId == CurrentAgencyId);

        // A connection's rules by kind of incoming data (roadmap 1G.0 PR 22): part of its connection and not an AggregateRoot, the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionAcceptance>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionAcceptance>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // What the engine decided about each suggestion (PR 23, A9), the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceDecision>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceDecision>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // What is accepted together by its count (PR 23, A28), the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceBatch>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceAcceptanceBatch>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // A suggestion whose kind or status a later release stored is left alone by this one (automatic acceptance, A26): no query that
        // keeps this filter meets it. Each name is compared as stored, because the unknown one does not read as a member to compare with.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceSuggestion>()
            .HasQueryFilter(QueryFilterNames.KnownNames, Modules.Records.Application.Interfaces.Suggestions.SuggestionNames.Known);

        // An outside system's key (roadmap 1G.0, D28): part of its connection and not an AggregateRoot, so the same by hand.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceKey>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, k => k.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceKey>()
            .HasQueryFilter(QueryFilterNames.Agency, k => !IsAgencyScoped || k.AgencyId == CurrentAgencyId);
        // A mapping's sample (D32), the same: it holds a real item of the agency's, encrypted.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceMappingSample>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceMappingSample>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // The ledger of what left and what was held back (D33), the same: rows of a connection's, not an AggregateRoot.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceLedgerEntry>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceLedgerEntry>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // Whether a connection's other system answers, and what it was sent (D27, D32), the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionHealth>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionHealth>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceSentContent>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceSentContent>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        // The secret a connection signs what it sends with (D30), the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceSigningSecret>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, x => x.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Interfaces.InterfaceSigningSecret>()
            .HasQueryFilter(QueryFilterNames.Agency, x => !IsAgencyScoped || x.AgencyId == CurrentAgencyId);
        ApplyLookupFilters(modelBuilder);

        // An evidence item's chain of custody (roadmap 1.11, D6): not an AggregateRoot (its rows are insert-only and move with
        // the item), so the jurisdiction and agency filters by hand. Another agency never sees an item or its chain (D24).
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);
        // The lines of a count (D19): insert-only rows of an agency-owned aggregate, the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, l => l.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine>()
            .HasQueryFilter(QueryFilterNames.Agency, l => !IsAgencyScoped || l.AgencyId == CurrentAgencyId);
        // What is on a disposition request (D14): rows of an agency-owned aggregate, the same.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionTermsVersion>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, t => t.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionTermsVersion>()
            .HasQueryFilter(QueryFilterNames.Agency, t => !IsAgencyScoped || t.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItem>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, i => i.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItem>()
            .HasQueryFilter(QueryFilterNames.Agency, i => !IsAgencyScoped || i.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionSignOff>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, s => s.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionSignOff>()
            .HasQueryFilter(QueryFilterNames.Agency, s => !IsAgencyScoped || s.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionDecision>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, d => d.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionDecision>()
            .HasQueryFilter(QueryFilterNames.Agency, d => !IsAgencyScoped || d.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionOutcome>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, o => o.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceDispositionOutcome>()
            .HasQueryFilter(QueryFilterNames.Agency, o => !IsAgencyScoped || o.AgencyId == CurrentAgencyId);

        // The records a print of several covers (1.11 PR 7a): insert-only rows of an agency-owned aggregate, the same.
        modelBuilder.Entity<RecordOutputSubject>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, s => s.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<RecordOutputSubject>()
            .HasQueryFilter(QueryFilterNames.Agency, s => !IsAgencyScoped || s.AgencyId == CurrentAgencyId);

        // The agencies queued for the NIBRS re-check after a setting change (roadmap 1.15 PR 5a): the same filters by hand.
        modelBuilder.Entity<Modules.Records.Application.Nibrs.Reports.NibrsRecheckQueueEntry>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, q => q.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Application.Nibrs.Reports.NibrsRecheckQueueEntry>()
            .HasQueryFilter(QueryFilterNames.Agency, q => !IsAgencyScoped || q.AgencyId == CurrentAgencyId);

        // An issued public output's file (roadmap 1.21, D40): not an AggregateRoot either, so the same filters by hand.
        modelBuilder.Entity<IssuedPublicOutputFile>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<IssuedPublicOutputFile>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // Who changed each incident report (roadmap 1.1): not an AggregateRoot, so it gets the jurisdiction and
        // agency filters of the incident it belongs to by hand, named as theirs are.
        modelBuilder.Entity<IncidentContributor>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<IncidentContributor>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // Records' check of a report (post-MVP item 14): the same filters by hand, as for its contributors.
        modelBuilder.Entity<IncidentRecordsCheck>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<IncidentRecordsCheck>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // The officers named on a report (post-MVP item 1): the same filters by hand, as for its contributors.
        modelBuilder.Entity<OfficerOfRecord>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<OfficerOfRecord>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // Who changed each arrest report (roadmap 1.1 PR 7): the same filters by hand, as for incidents.
        modelBuilder.Entity<ArrestContributor>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ArrestContributor>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // The records each user changed (roadmap 2.2): not an AggregateRoot either, so the same filters by hand. A row's
        // agency is the one the user was working in.
        modelBuilder.Entity<UserRecordChange>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<UserRecordChange>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // The records each user pinned (roadmap 5.5): not an AggregateRoot either, so the same filters by hand.
        modelBuilder.Entity<PinnedRecord>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<PinnedRecord>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // The records each user opened or used lately (roadmap 5.1): the same.
        modelBuilder.Entity<RecentRecord>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<RecentRecord>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // What the home page tells each user (roadmap 4.4): the same.
        modelBuilder.Entity<WorkNotice>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<WorkNotice>()
            .HasQueryFilter(QueryFilterNames.Agency, c => !IsAgencyScoped || c.AgencyId == CurrentAgencyId);

        // What each person chose for themselves (roadmap 3.11, D25): theirs in every agency, so the jurisdiction's filter alone.
        modelBuilder.Entity<UserSetting>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, c => c.JurisdictionId == CurrentTenantId);

        // The narrative templates of a region, a role or a person, and which of them each hides (roadmap 3.11, D32): a region's
        // and a person's are no one agency's, so the jurisdiction's filter alone; TemplateLayers asks for the rest.
        modelBuilder.Entity<LayerNarrativeTemplate>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, t => t.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<HiddenNarrativeTemplate>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, h => h.JurisdictionId == CurrentTenantId);

        // An agency's shorthand for charges and the charges it moved up (post-MVP item 11): not an AggregateRoot, so by hand.
        modelBuilder.Entity<ChargeSearchEntry>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, e => e.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ChargeSearchEntry>()
            .HasQueryFilter(QueryFilterNames.Agency, e => !IsAgencyScoped || e.AgencyId == CurrentAgencyId);

        // The wordings of the fields an agency added (roadmap 4.11): not an AggregateRoot, so the field's own filters by hand.
        modelBuilder.Entity<AddedFieldVersion>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, v => v.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<AddedFieldVersion>()
            .HasQueryFilter(QueryFilterNames.Agency, v => !IsAgencyScoped || v.AgencyId == CurrentAgencyId);

        // What a boundary version holds (roadmap 1.12, D14): not AggregateRoots either, so the version's own filters by hand. An
        // agency's beats are its own, though it shares its locations.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.Area>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, a => a.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.Area>()
            .HasQueryFilter(QueryFilterNames.Agency, a => !IsAgencyScoped || a.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.AreaAddressRange>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, r => r.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.AreaAddressRange>()
            .HasQueryFilter(QueryFilterNames.Agency, r => !IsAgencyScoped || r.AgencyId == CurrentAgencyId);
        // Which of them a location is in (D18): on a row of the agency's own, because the location is every agency's.
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.LocationAreaAssignment>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, a => a.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.LocationAreaAssignment>()
            .HasQueryFilter(QueryFilterNames.Agency, a => !IsAgencyScoped || a.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Application.Geofile.AreaWorkQueueEntry>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, q => q.JurisdictionId == CurrentTenantId);
        // The areas each report is in and what they were before a re-derive (D19, D22). Who may see the report is asked of the report (D20).
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.ReportAreaStamp>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, s => s.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.ReportAreaStamp>()
            .HasQueryFilter(QueryFilterNames.Agency, s => !IsAgencyScoped || s.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, h => h.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory>()
            .HasQueryFilter(QueryFilterNames.Agency, h => !IsAgencyScoped || h.AgencyId == CurrentAgencyId);

        // The report facts, their queue and their state (roadmap 1.21): not AggregateRoots, so the jurisdiction and agency
        // filters by hand, named as theirs are, so a projection switches the agency filter off as it does for the records.
        ApplyReportFactFilters<IncidentFact>(modelBuilder);
        ApplyReportFactFilters<OffenseFact>(modelBuilder);
        ApplyReportFactFilters<VictimFact>(modelBuilder);
        ApplyReportFactFilters<ArrestFact>(modelBuilder);
        ApplyReportFactFilters<ArrestChargeFact>(modelBuilder);
        ApplyReportFactFilters<CitationFact>(modelBuilder);
        ApplyReportFactFilters<ViolationFact>(modelBuilder);
        ApplyReportFactFilters<ClearanceFact>(modelBuilder);
        ApplyReportFactFilters<CaseFact>(modelBuilder);
        ApplyReportFactFilters<ReportFactArea>(modelBuilder);
        ApplyReportFactFilters<ReportFactsQueueEntry>(modelBuilder);
        ApplyReportFactFilters<ReportFactsState>(modelBuilder);

        // Property items are a shared index, but an item that cannot be told apart from others like
        // it (cash, loose drugs) is the entering agency's only (roadmap 1.10, D6). Named Agency so
        // that the maintenance paths that switch the agency filter off see every item.
        modelBuilder.Entity<PropertyItem>()
            .HasQueryFilter(QueryFilterNames.Agency,
                p => !IsAgencyScoped || p.IsIdentifiable || p.AgencyId == CurrentAgencyId);

        // The read model is not an AggregateRoot, so it gets the same filters by hand: the
        // jurisdiction, and the agency rule for items that cannot be told apart.
        modelBuilder.Entity<PropertyItemReadModel>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, p => p.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<PropertyItemReadModel>()
            .HasQueryFilter(QueryFilterNames.Agency,
                p => !IsAgencyScoped || p.IsIdentifiable || p.AgencyId == CurrentAgencyId);

        // Vehicles are a shared index, but a vehicle with no VIN, plate or owner-applied number is the
        // entering agency's only (roadmap 1.9, D1). Named Agency, as for property items.
        modelBuilder.Entity<Vehicle>()
            .HasQueryFilter(QueryFilterNames.Agency,
                v => !IsAgencyScoped || v.IsIdentified || v.AgencyId == CurrentAgencyId);
        modelBuilder.Entity<VehicleReadModel>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, v => v.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<VehicleReadModel>()
            .HasQueryFilter(QueryFilterNames.Agency,
                v => !IsAgencyScoped || v.IsIdentified || v.AgencyId == CurrentAgencyId);
        // A vehicle's plates are a child with no aggregate filters; they get the jurisdiction's by hand.
        modelBuilder.Entity<VehiclePlate>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, p => p.JurisdictionId == CurrentTenantId);
        // So do a location's names (1.12, D6).
        modelBuilder.Entity<LocationPlaceName>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, n => n.JurisdictionId == CurrentTenantId);
        // So do a vehicle's person links (D5).
        modelBuilder.Entity<VehiclePersonLink>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, l => l.JurisdictionId == CurrentTenantId);
        // The register of vehicle numbers on reports (D13) is not an aggregate either: it gets the jurisdiction and agency
        // filters by hand, named as theirs are, since a report's numbers are its agency's.
        modelBuilder.Entity<ReportVehicleNumber>()
            .HasQueryFilter(QueryFilterNames.Jurisdiction, n => n.JurisdictionId == CurrentTenantId);
        modelBuilder.Entity<ReportVehicleNumber>()
            .HasQueryFilter(QueryFilterNames.Agency, n => !IsAgencyScoped || n.AgencyId == CurrentAgencyId);
    }


    /// <summary>
    /// Combines the specified filter expression with an existing expression using a logical AND operation.
    /// </summary>
    /// <remarks>This method is useful for building composite filter expressions dynamically. The resulting
    /// expression can be used in LINQ queries or expression trees to represent combined filtering logic.</remarks>
    /// <param name="currentExpression">The existing filter expression to which the new expression will be appended. If null, the method returns the
    /// appended expression as the initial filter.</param>
    /// <param name="expressionToAppend">The filter expression to append to the current expression using a logical AND.</param>
    /// <returns>An expression representing the logical AND of the current expression and the appended filter expression. If the
    /// current expression is null, returns the appended expression.</returns>
    private static Expression AppendFilterExpression(Expression? currentExpression, BinaryExpression expressionToAppend)
    {
        currentExpression = currentExpression == null
                            ? expressionToAppend
                            : Expression.AndAlso(currentExpression, expressionToAppend);
        return currentExpression;
    }
}


