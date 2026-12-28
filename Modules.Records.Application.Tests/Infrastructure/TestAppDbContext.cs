using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Infrastructure;

/// <summary>
/// Minimal EF InMemory DbContext for application-layer tests.
/// Only implements the DbSets needed by Location-related handlers.
/// All other members throw <see cref="NotImplementedException"/>.
/// </summary>
internal sealed class TestAppDbContext : DbContext, IApplicationDbContext
{
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

    public TestAppDbContext(DbContextOptions<TestAppDbContext> options) : base(options) { }

    public DbSet<Location>          Locations          { get; set; } = null!;
    public DbSet<LocationPlaceName> LocationPlaceNames { get; set; } = null!;
    public DbSet<PremiseNote> PremiseNotes { get; set; } = null!;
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

    // ---- unused members (stubs) ----
    public DbSet<Incident>                      Incidents                      => throw new NotImplementedException();
    public IQueryable<Incident>                 AllIncidentsWithDeleted        => throw new NotImplementedException();
    public DbSet<Arrest>                        Arrests                        => throw new NotImplementedException();
    public DbSet<ArrestNameSnapshot>            ArrestNameSnapshots            => throw new NotImplementedException();
    public DbSet<Citation>                      Citations                      => throw new NotImplementedException();
    public DbSet<CitationNameSnapshot>          CitationNameSnapshots          => throw new NotImplementedException();
    public DbSet<CitationOfficerProfile>        CitationOfficerProfiles        => throw new NotImplementedException();
    public DbSet<CitationTexasDetails>          CitationTexasDetails           => throw new NotImplementedException();
    public DbSet<CitationOffenseDetails>        CitationOffenseDetails         => throw new NotImplementedException();
    public DbSet<CitationViolationFlag>         CitationViolationFlags         => throw new NotImplementedException();
    public DbSet<CitationVehicle>               CitationVehicles               => throw new NotImplementedException();
    public DbSet<Charge>                        Charges                        => throw new NotImplementedException();
    public DbSet<Name>                          Names                          => throw new NotImplementedException();
    public DbSet<Mugshot>                       Mugshots                       => throw new NotImplementedException();
    public DbSet<MugshotLink>                   MugshotLinks                   => throw new NotImplementedException();
    public DbSet<Attachment>                    Attachments                    => throw new NotImplementedException();
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks => throw new NotImplementedException();
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentArrestLink>            IncidentArrestLinks            => throw new NotImplementedException();
    public DbSet<IncidentCitationLink>          IncidentCitationLinks          => throw new NotImplementedException();
    public DbSet<ArrestChargeLink>              ArrestChargeLinks              => throw new NotImplementedException();
    public DbSet<ArrestTracking>                ArrestTrackings                => throw new NotImplementedException();
    public DbSet<ArrestCustody>                 ArrestCustodies                => throw new NotImplementedException();
    public DbSet<ArrestAffidavit>               ArrestAffidavits               => throw new NotImplementedException();
    public DbSet<ArrestAffidavitFile>           ArrestAffidavitFiles           => throw new NotImplementedException();
    public DbSet<IncidentFamilyViolence>        IncidentFamilyViolences        => throw new NotImplementedException();
    public DbSet<CitationChargeLink>            CitationChargeLinks            => throw new NotImplementedException();
    public DbSet<IncidentChargeLink>            IncidentChargeLinks            => throw new NotImplementedException();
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
    public DbSet<VictimPseudonym> VictimPseudonyms => throw new NotImplementedException();
    public DbSet<CourtOrder> CourtOrders => throw new NotImplementedException();
    public DbSet<ReleaseCopy> ReleaseCopies => throw new NotImplementedException();
    public DbSet<ReleaseCopyFile> ReleaseCopyFiles => throw new NotImplementedException();
    public DbSet<CaseReadModel> CaseReadModels => throw new NotImplementedException();
    public DbSet<IncidentReadModel>             IncidentReadModels             => throw new NotImplementedException();
    public DbSet<ArrestReadModel>               ArrestReadModels               => throw new NotImplementedException();
    public DbSet<CitationReadModel>             CitationReadModels             => throw new NotImplementedException();
    public DbSet<NameReadModel>                 NameReadModels                 => throw new NotImplementedException();
    public DbSet<MugshotReadModel>              MugshotReadModels              => throw new NotImplementedException();
    public DbSet<MugshotLinkReadModel>          MugshotLinkReadModels          => throw new NotImplementedException();
    public DbSet<IncidentArrestLinkReadModel>   IncidentArrestLinkReadModels   => throw new NotImplementedException();
    public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => throw new NotImplementedException();
    public DbSet<AuditLogReadModel>             AuditLogReadModels             => throw new NotImplementedException();
    public DbSet<AgencyConfiguration>           AgencyConfigurations           => throw new NotImplementedException();
    public DbSet<AgencyRole> AgencyRoles => throw new NotImplementedException();
    public DbSet<AgencyModule> AgencyModules => throw new NotImplementedException();
    public DbSet<PermissionConflict> PermissionConflicts => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Organization.OrgUnit> OrgUnits => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventory> EvidenceInventories => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine> EvidenceInventoryLines => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Organization.Shift> Shifts => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.Organization.Personnel> Personnel => throw new NotImplementedException();
    public DbSet<AgencySequenceCounter>         AgencySequenceCounters         => throw new NotImplementedException();
    public DbSet<IncidentContributor> IncidentContributors => throw new NotImplementedException();
    public DbSet<OfficerOfRecord> OfficersOfRecord => throw new NotImplementedException();
    public DbSet<ArrestContributor> ArrestContributors => throw new NotImplementedException();
    public IQueryable<UserRecordChange> UserRecordChanges => Enumerable.Empty<UserRecordChange>().AsQueryable();
    public DbSet<PinnedRecord> PinnedRecords { get; set; } = null!;
    public DbSet<RecentRecord> RecentRecords { get; set; } = null!;
    public DbSet<WorkNotice> WorkNotices { get; set; } = null!;
    public DbSet<UserSetting> UserSettings { get; set; } = null!;
    public IQueryable<RestrictedRecord> RestrictedRecords => Enumerable.Empty<RestrictedRecord>().AsQueryable();
    public IQueryable<RecordAccessGrant> RecordAccessGrants => Enumerable.Empty<RecordAccessGrant>().AsQueryable();
    public DbSet<PicklistItem>                  PicklistItems                  => throw new NotImplementedException();
    public DbSet<JurisdictionPicklist> JurisdictionPicklists => throw new NotImplementedException();
    public DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies => throw new NotImplementedException();
    public DbSet<PicklistSetting>               PicklistSettings               => throw new NotImplementedException();
    public DbSet<NameInvolvement> NameInvolvements => throw new NotImplementedException();
    public DbSet<LocationInvolvement> LocationInvolvements => throw new NotImplementedException();
    public DbSet<InvolvementReadModel> InvolvementReadModels => throw new NotImplementedException();
    public DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels => throw new NotImplementedException();
    public DbSet<NameNickname> NameNicknames => throw new NotImplementedException();
    public DbSet<NameDuplicateCandidate> NameDuplicateCandidates => throw new NotImplementedException();
    public DbSet<NameProposedUpdate> NameProposedUpdates => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Common.JurisdictionConfiguration> JurisdictionConfigurations => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.JurisdictionSetting> JurisdictionSettings => throw new NotImplementedException();
    public DbSet<Modules.Records.Domain.Entities.AgencyRoleSetting> AgencyRoleSettings => throw new NotImplementedException();
    public DbSet<NameDuplicateScanState> NameDuplicateScanStates => throw new NotImplementedException();
    public DbSet<NameMerge> NameMerges => throw new NotImplementedException();

    public void Detach<TEntity>(TEntity entity) where TEntity : class
        => Entry(entity!).State = EntityState.Detached;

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
        modelBuilder.Entity<Location>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.StreetAddress).IsRequired();
            b.Property(l => l.City).IsRequired();
            b.Property(l => l.RecordNumber).ValueGeneratedOnAdd();
            b.Ignore(l => l.DomainEvents);
            b.Ignore(l => l.AllPlaceNames);
            b.HasMany(l => l.PlaceNames).WithOne().HasForeignKey(n => n.LocationId);
        });

        modelBuilder.Entity<LocationReadModel>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.StreetAddress).IsRequired();
            b.Property(l => l.City).IsRequired();
        });
    }
}

/// <summary>Builds a fresh InMemory TestAppDbContext for each test.</summary>
internal static class TestDbContextFactory
{
    public static TestAppDbContext Create()
    {
        var options = new DbContextOptionsBuilder<TestAppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestAppDbContext(options);
    }
}
