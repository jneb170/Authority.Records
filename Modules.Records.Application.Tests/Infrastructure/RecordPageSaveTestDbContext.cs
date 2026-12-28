using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Infrastructure;

internal sealed class RecordPageSaveTestDbContext(DbContextOptions<RecordPageSaveTestDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

    public int SaveChangesCallCount { get; private set; }

    public DbSet<Incident> Incidents { get; set; } = null!;
    public IQueryable<Incident> AllIncidentsWithDeleted => Incidents;
    public DbSet<Arrest> Arrests { get; set; } = null!;
    public DbSet<ArrestNameSnapshot> ArrestNameSnapshots { get; set; } = null!;
    public DbSet<Citation> Citations { get; set; } = null!;
    public DbSet<CitationNameSnapshot> CitationNameSnapshots { get; set; } = null!;
    public DbSet<CitationOfficerProfile> CitationOfficerProfiles { get; set; } = null!;
    public DbSet<CitationTexasDetails> CitationTexasDetails { get; set; } = null!;
    public DbSet<CitationOffenseDetails> CitationOffenseDetails { get; set; } = null!;
    public DbSet<CitationViolationFlag> CitationViolationFlags { get; set; } = null!;
    public DbSet<CitationVehicle> CitationVehicles { get; set; } = null!;
    public DbSet<Charge> Charges { get; set; } = null!;
    public DbSet<Name> Names { get; set; } = null!;
    public DbSet<Location> Locations { get; set; } = null!;
    public DbSet<LocationPlaceName> LocationPlaceNames { get; set; } = null!;
    public DbSet<PremiseNote> PremiseNotes { get; set; } = null!;
    public DbSet<Mugshot> Mugshots => throw new NotImplementedException();
    public DbSet<MugshotLink> MugshotLinks => throw new NotImplementedException();
    // Read with the narratives when an arrest is taken off an incident (roadmap 1.27): none is recorded here.
    public DbSet<Attachment> Attachments { get; set; } = null!;
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks { get; set; } = null!;
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentArrestLink> IncidentArrestLinks { get; set; } = null!;
    public DbSet<IncidentCitationLink> IncidentCitationLinks { get; set; } = null!;
    public DbSet<ArrestChargeLink> ArrestChargeLinks { get; set; } = null!;
    public DbSet<ArrestTracking> ArrestTrackings => throw new NotImplementedException();
    // Read when an arrest or a citation is taken off an incident (roadmap 1.17): none is recorded here.
    public DbSet<FieldContact> FieldContacts { get; set; } = null!;
    // As well (post-MVP item 6): none is recorded here.
    public DbSet<ArrestCustody> ArrestCustodies { get; set; } = null!;
    public DbSet<ArrestAffidavit> ArrestAffidavits { get; set; } = null!;
    public DbSet<ArrestAffidavitFile> ArrestAffidavitFiles { get; set; } = null!;
    public DbSet<IncidentFamilyViolence> IncidentFamilyViolences { get; set; } = null!;
    public DbSet<CitationChargeLink> CitationChargeLinks { get; set; } = null!;
    public DbSet<IncidentChargeLink> IncidentChargeLinks { get; set; } = null!;
    public DbSet<Case> Cases => throw new NotImplementedException();
    public DbSet<CaseActivity> CaseActivities => throw new NotImplementedException();
    public DbSet<CaseTask> CaseTasks => throw new NotImplementedException();
    public DbSet<CaseSolvabilityAssessment> CaseSolvabilityAssessments => throw new NotImplementedException();
    public DbSet<CaseFiling> CaseFilings => throw new NotImplementedException();
    public DbSet<CaseFilingPacket> CaseFilingPackets => throw new NotImplementedException();
    public DbSet<CaseFilingExport> CaseFilingExports => throw new NotImplementedException();
    public DbSet<RecordOutput> RecordOutputs => throw new NotImplementedException();
    public DbSet<NibrsReportState> NibrsReportStates => throw new NotImplementedException();
    public DbSet<AgencyPrintLogo> AgencyPrintLogos => throw new NotImplementedException();
    public DbSet<ReleaseRequest> ReleaseRequests => throw new NotImplementedException();
    // Read by every save of free text (roadmap 1.27): none is recorded here.
    public DbSet<VictimPseudonym> VictimPseudonyms { get; set; } = null!;
    public DbSet<CourtOrder> CourtOrders => throw new NotImplementedException();
    public DbSet<ReleaseCopy> ReleaseCopies => throw new NotImplementedException();
    public DbSet<ReleaseCopyFile> ReleaseCopyFiles => throw new NotImplementedException();
    public DbSet<CaseReadModel> CaseReadModels => throw new NotImplementedException();

    public DbSet<IncidentReadModel> IncidentReadModels => throw new NotImplementedException();
    public DbSet<ArrestReadModel> ArrestReadModels => throw new NotImplementedException();
    public DbSet<CitationReadModel> CitationReadModels => throw new NotImplementedException();
    public DbSet<NameReadModel> NameReadModels => throw new NotImplementedException();
    public DbSet<LocationReadModel> LocationReadModels { get; set; } = null!;
    public DbSet<PropertyItemReadModel> PropertyItemReadModels { get; set; } = null!;
    public DbSet<PropertyItem> PropertyItems { get; set; } = null!;
    public DbSet<Vehicle> Vehicles { get; set; } = null!;
    public DbSet<VehiclePlate> VehiclePlates { get; set; } = null!;
    public DbSet<VehiclePersonLink> VehiclePersonLinks { get; set; } = null!;
    public DbSet<VehicleStatusEntry> VehicleStatusEntries { get; set; } = null!;
    public DbSet<CitationVehicleLink> CitationVehicleLinks { get; set; } = null!;
    public DbSet<VehicleReadModel> VehicleReadModels { get; set; } = null!;
    public DbSet<ProtectionOrder> ProtectionOrders { get; set; } = null!;
    public DbSet<Warrant> Warrants { get; set; } = null!;
    public DbSet<PropertyInvolvement> PropertyInvolvements { get; set; } = null!;
    public DbSet<PropertyReportItemNumber> PropertyReportItemNumbers { get; set; } = null!;
    public DbSet<VehicleInvolvement> VehicleInvolvements { get; set; } = null!;
    public DbSet<ReportVehicleNumber> ReportVehicleNumbers { get; set; } = null!;
    public DbSet<MugshotReadModel> MugshotReadModels => throw new NotImplementedException();
    public DbSet<MugshotLinkReadModel> MugshotLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => throw new NotImplementedException();
    // Read by a save that takes an arrest off an incident (roadmap 1.27), for why its lock was taken over: none is recorded here.
    public DbSet<AuditLogReadModel> AuditLogReadModels { get; set; } = null!;
    public DbSet<AgencyConfiguration> AgencyConfigurations { get; set; } = null!;
    public DbSet<AgencyRole> AgencyRoles { get; set; } = null!;
    public DbSet<AgencyModule> AgencyModules { get; set; } = null!;
    public DbSet<PermissionConflict> PermissionConflicts { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Organization.OrgUnit> OrgUnits { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventory> EvidenceInventories { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine> EvidenceInventoryLines { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Organization.Shift> Shifts { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.Organization.Personnel> Personnel { get; set; } = null!;
    public DbSet<AgencySequenceCounter> AgencySequenceCounters => throw new NotImplementedException();
    public IQueryable<RecordNumberInUse> RecordNumbersInUse => Set<RecordNumberInUse>();
    public DbSet<IncidentContributor> IncidentContributors { get; set; } = null!;
    public DbSet<OfficerOfRecord> OfficersOfRecord { get; set; } = null!;
    public DbSet<ArrestContributor> ArrestContributors { get; set; } = null!;
    public IQueryable<UserRecordChange> UserRecordChanges => Enumerable.Empty<UserRecordChange>().AsQueryable();
    public DbSet<PinnedRecord> PinnedRecords { get; set; } = null!;
    public DbSet<RecentRecord> RecentRecords { get; set; } = null!;
    public DbSet<WorkNotice> WorkNotices { get; set; } = null!;
    public DbSet<UserSetting> UserSettings { get; set; } = null!;
    public IQueryable<RestrictedRecord> RestrictedRecords => Enumerable.Empty<RestrictedRecord>().AsQueryable();
    public IQueryable<RecordAccessGrant> RecordAccessGrants => Enumerable.Empty<RecordAccessGrant>().AsQueryable();
    public DbSet<PicklistItem> PicklistItems { get; set; } = null!;
    public DbSet<JurisdictionPicklist> JurisdictionPicklists { get; set; } = null!;
    public DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies { get; set; } = null!;
    public DbSet<PicklistSetting> PicklistSettings => throw new NotImplementedException();
    public DbSet<NameInvolvement> NameInvolvements => throw new NotImplementedException();
    public DbSet<LocationInvolvement> LocationInvolvements => throw new NotImplementedException();
    public DbSet<InvolvementReadModel> InvolvementReadModels => throw new NotImplementedException();
    public DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels => throw new NotImplementedException();
    public DbSet<NameNickname> NameNicknames => throw new NotImplementedException();
    public DbSet<NameDuplicateCandidate> NameDuplicateCandidates => throw new NotImplementedException();
    public DbSet<NameProposedUpdate> NameProposedUpdates => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Common.JurisdictionConfiguration> JurisdictionConfigurations => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.JurisdictionSetting> JurisdictionSettings { get; set; } = null!;
    public DbSet<Modules.Records.Domain.Entities.AgencyRoleSetting> AgencyRoleSettings { get; set; } = null!;
    public DbSet<NameDuplicateScanState> NameDuplicateScanStates => throw new NotImplementedException();
    public DbSet<NameMerge> NameMerges => throw new NotImplementedException();

    public void Detach<TEntity>(TEntity entity) where TEntity : class
        => Entry(entity).State = EntityState.Detached;

    public void ResetSaveChangesCallCount() => SaveChangesCallCount = 0;

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveChangesCallCount++;
        return base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The report's copy of a person is an owned value of the involvement, as in AppDbContext.
        modelBuilder.Entity<NameInvolvement>().OwnsOne(x => x.Snapshot);
        modelBuilder.Entity<PropertyInvolvement>().OwnsOne(x => x.Snapshot);
        modelBuilder.Entity<VehicleInvolvement>().OwnsOne(x => x.Snapshot);
        modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceItem>().OwnsOne(x => x.IntakeCopy);
        modelBuilder.Entity<CourtOrder>().OwnsOne(x => x.Lift);

        // Unused here, and its JSON-converted values need the production mapping.

        modelBuilder.Ignore<NameProposedUpdate>();
        modelBuilder.Ignore<CourtOrderLineInvolvement>();
        modelBuilder.Ignore<CourtOrderLineRowDecision>();
        modelBuilder.Ignore<CourtOrderLineNameField>();
        modelBuilder.Entity<RecordNumberInUse>().HasKey(n => n.RecordId);
        ConfigureEntity<Incident>(modelBuilder);
        ConfigureEntity<Arrest>(modelBuilder);
        ConfigureEntity<ArrestNameSnapshot>(modelBuilder);
        ConfigureEntity<Citation>(modelBuilder);
        ConfigureEntity<CitationNameSnapshot>(modelBuilder);
        ConfigureEntity<CitationOfficerProfile>(modelBuilder);
        ConfigureEntity<CitationTexasDetails>(modelBuilder);
        ConfigureEntity<CitationOffenseDetails>(modelBuilder);
        ConfigureEntity<CitationViolationFlag>(modelBuilder);
        ConfigureEntity<CitationVehicle>(modelBuilder);
        ConfigureEntity<Charge>(modelBuilder);
        ConfigureEntity<Name>(modelBuilder);
        ConfigureEntity<Location>(modelBuilder);
        modelBuilder.Entity<Location>().Ignore(l => l.AllPlaceNames);
        ConfigureEntity<IncidentArrestLink>(modelBuilder);
        ConfigureEntity<IncidentCitationLink>(modelBuilder);
        ConfigureEntity<IncidentChargeLink>(modelBuilder);
        ConfigureEntity<ArrestChargeLink>(modelBuilder);
        ConfigureEntity<CitationChargeLink>(modelBuilder);
        ConfigureEntity<PicklistItem>(modelBuilder);
        ConfigureEntity<LocationReadModel>(modelBuilder);
        modelBuilder.Entity<VictimPseudonym>().Ignore(x => x.DutiesDone);
        ConfigureEntity<VictimPseudonym>(modelBuilder);
        ConfigureEntity<Attachment>(modelBuilder);
        ConfigureEntity<NarrativeLink>(modelBuilder);
        ConfigureEntity<FieldContact>(modelBuilder);
        modelBuilder.Entity<FieldContact>(contact =>
        {
            contact.OwnsMany(x => x.Links);
            contact.Ignore(x => x.Persons).Ignore(x => x.Vehicles).Ignore(x => x.Actions).Ignore(x => x.StopData);
        });
    }

    private static void ConfigureEntity<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class
    {
        modelBuilder.Entity<TEntity>(builder =>
        {
            builder.HasKey("Id");

            if (typeof(TEntity).GetProperty(nameof(AggregateRoot.DomainEvents)) is not null)
            {
                builder.Ignore(nameof(AggregateRoot.DomainEvents));
            }
        });
    }
}

internal static class RecordPageSaveTestDbContextFactory
{
    public static RecordPageSaveTestDbContext Create()
    {
        var options = new DbContextOptionsBuilder<RecordPageSaveTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new RecordPageSaveTestDbContext(options);
    }
}

internal sealed class TestTenantProvider(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
{
    private Guid _jurisdictionId = jurisdictionId;

    public Guid GetJurisdictionId() => _jurisdictionId;

    public Guid GetAgencyId() => agencyId;

    public Guid GetUserId() => userId;

    public void SetJurisdictionId(Guid jurisdictionId) => _jurisdictionId = jurisdictionId;
}
