using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Queries.GetMapMarkers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Common.Queries.GetMapMarkers;

public sealed class GetMapMarkersHandlerTests
{
    private static MapMarkersTestDbContext WithAccess(MapMarkersTestDbContext db, Guid agencyId)
    {
        db.Access = RecordAccess.AllOf(agencyId);
        return db;
    }

    [Fact]
    public async Task Handle_ExcludesIncidents_FromOtherAgencies()
    {
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId  = Guid.NewGuid();
        var agencyId        = Guid.NewGuid();
        var otherAgencyId   = Guid.NewGuid();
        var locationId      = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        db.IncidentReadModels.Add(CreateIncident(Guid.NewGuid(), 1001, jurisdictionId, agencyId,    locationId));
        db.IncidentReadModels.Add(CreateIncident(Guid.NewGuid(), 9001, jurisdictionId, otherAgencyId, locationId));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));

        var result = await handler.Handle(new GetMapMarkersQuery(jurisdictionId, null), CancellationToken.None);

        Assert.Single(result);
        Assert.Equal(1001, result[0].RecordNumber);
        Assert.Equal("Incident", result[0].RecordType);
    }

    [Fact]
    public async Task Handle_ExcludesArrests_FromOtherAgencies()
    {
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId  = Guid.NewGuid();
        var agencyId        = Guid.NewGuid();
        var otherAgencyId   = Guid.NewGuid();
        var locationId      = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, agencyId,    locationId));
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 9002, jurisdictionId, otherAgencyId, locationId));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));

        var result = await handler.Handle(new GetMapMarkersQuery(jurisdictionId, null), CancellationToken.None);

        Assert.Single(result);
        Assert.Equal(2001, result[0].RecordNumber);
        Assert.Equal("Arrest", result[0].RecordType);
    }

    [Fact]
    public async Task Handle_ExcludesCitations_FromOtherAgencies()
    {
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId  = Guid.NewGuid();
        var agencyId        = Guid.NewGuid();
        var otherAgencyId   = Guid.NewGuid();
        var locationId      = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        db.CitationReadModels.Add(CreateCitation(Guid.NewGuid(), 4001, jurisdictionId, agencyId,    locationId));
        db.CitationReadModels.Add(CreateCitation(Guid.NewGuid(), 9004, jurisdictionId, otherAgencyId, locationId));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));

        var result = await handler.Handle(new GetMapMarkersQuery(jurisdictionId, null), CancellationToken.None);

        Assert.Single(result);
        Assert.Equal(4001, result[0].RecordNumber);
        Assert.Equal("Citation", result[0].RecordType);
    }

    [Fact]
    public async Task Handle_ReturnsEmpty_WhenAgencyIdIsEmpty()
    {
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var locationId     = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        db.IncidentReadModels.Add(CreateIncident(Guid.NewGuid(), 1001, jurisdictionId, Guid.NewGuid(), locationId));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, Guid.Empty), new FakeTenantProvider(jurisdictionId, Guid.Empty));

        var result = await handler.Handle(new GetMapMarkersQuery(jurisdictionId, null), CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task Handle_ExcludesRecordsWithoutParseableCoordinates()
    {
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId       = Guid.NewGuid();
        var locationWithCoords    = Guid.NewGuid();
        var locationWithoutCoords = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationWithCoords,    jurisdictionId, "39.0,-95.0"));
        db.LocationReadModels.Add(CreateLocation(locationWithoutCoords, jurisdictionId, null));
        db.IncidentReadModels.Add(CreateIncident(Guid.NewGuid(), 1001, jurisdictionId, agencyId, locationWithCoords));
        db.IncidentReadModels.Add(CreateIncident(Guid.NewGuid(), 1002, jurisdictionId, agencyId, locationWithoutCoords));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));

        var result = await handler.Handle(new GetMapMarkersQuery(jurisdictionId, null), CancellationToken.None);

        Assert.Single(result);
        Assert.Equal(1001, result[0].RecordNumber);
    }

    [Fact]
    public async Task Handle_FiltersArrestsAndCitations_ByUtcInstant()
    {
        // #134 step 4: arrest and issue times are compared as UTC instants. Window start: 20:00 UTC = 15:00 CDT.
        // A 16:00 CDT arrest (21:00 UTC) is inside the window; a 14:00 CDT one (19:00 UTC) is not.
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId       = Guid.NewGuid();
        var locationId     = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        var inside = CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 16, 0, 0));
        inside.ApplyRecordedTime(new DateTime(2026, 5, 24, 21, 0, 0, DateTimeKind.Utc), -300, "America/Chicago", false);
        var outside = CreateArrest(Guid.NewGuid(), 2002, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 14, 0, 0));
        outside.ApplyRecordedTime(new DateTime(2026, 5, 24, 19, 0, 0, DateTimeKind.Utc), -300, "America/Chicago", false);
        var citation = CreateCitation(Guid.NewGuid(), 3001, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 16, 0, 0));
        citation.ApplyRecordedTime(new DateTime(2026, 5, 24, 21, 0, 0, DateTimeKind.Utc), -300, "America/Chicago", "America/Chicago", false);
        db.ArrestReadModels.AddRange(inside, outside);
        db.CitationReadModels.Add(citation);
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));
        var query = new GetMapMarkersQuery(jurisdictionId, Since: new DateTime(2026, 5, 24, 20, 0, 0, DateTimeKind.Utc));

        var result = await handler.Handle(query, CancellationToken.None);

        Assert.Equal(new long[] { 2001, 3001 }, result.Select(r => r.RecordNumber).OrderBy(n => n));
        Assert.All(result, r => Assert.Equal(new DateTime(2026, 5, 24, 21, 0, 0), r.OccurredAt));
    }

    [Fact]
    public async Task Handle_ReadsRowsNotYetBackfilled_InTheAgencysZone()
    {
        // #134: until the startup backfill reaches them, arrests and citations have no instant. The 16:00 legacy
        // arrest is 21:00 UTC in the default zone (Central, CDT in May), so it is inside a window from 20:00 UTC,
        // and its marker carries that instant; the 14:00 one (19:00 UTC) is not.
        await using var db = MapMarkersTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId       = Guid.NewGuid();
        var locationId     = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, jurisdictionId, "39.0,-95.0"));
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 16, 0, 0)));
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 2002, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 14, 0, 0)));
        db.CitationReadModels.Add(CreateCitation(Guid.NewGuid(), 3001, jurisdictionId, agencyId, locationId, new DateTime(2026, 5, 24, 16, 0, 0)));
        await db.SaveChangesAsync();

        var handler = new GetMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId));
        var query = new GetMapMarkersQuery(jurisdictionId, Since: new DateTime(2026, 5, 24, 20, 0, 0, DateTimeKind.Utc));

        var result = await handler.Handle(query, CancellationToken.None);

        Assert.Equal(new long[] { 2001, 3001 }, result.Select(r => r.RecordNumber).OrderBy(n => n));
        Assert.All(result, r => Assert.Equal(new DateTime(2026, 5, 24, 21, 0, 0, DateTimeKind.Utc), r.OccurredAt));
        Assert.All(result, r => Assert.Equal(DateTimeKind.Utc, r.OccurredAt.Kind));

        var count = await new CountMapMarkersHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId)).Handle(
            new CountMapMarkersQuery(jurisdictionId, query.Since), CancellationToken.None);
        Assert.Equal(2, count);
    }

    private static LocationReadModel CreateLocation(Guid id, Guid jurisdictionId, string? coordinates) =>
        ReadModelRows.Location(
            id, 6000, jurisdictionId,
            "100", null, "Main St", null, null, "Springfield",
            null, null, "12345", null,
            coordinates,
            null, null, "100 Main St, Springfield",
            DateTime.UtcNow, Guid.NewGuid());

    private static IncidentReadModel CreateIncident(
        Guid id, long recordNumber, Guid jurisdictionId, Guid agencyId, Guid locationId)
    {
        var model = ReadModelRows.Incident(
            id, recordNumber, jurisdictionId, agencyId,
            new IncidentDetails { IncidentNum = $"INC-{recordNumber}", LocalNum = string.Empty, Description = "Test", CFSNum = string.Empty },
            RecordStatus.Open,
            DateTime.UtcNow,
            Guid.NewGuid());
        model.ApplyLocationChanged(locationId);
        return model;
    }

    private static ArrestReadModel CreateArrest(
        Guid id, long recordNumber, Guid jurisdictionId, Guid agencyId, Guid locationId, DateTime? arrestedAt = null)
    {
        var model = ReadModelRows.Arrest(
            id, recordNumber, jurisdictionId, agencyId,
            null, arrestedAt ?? DateTime.UtcNow, DateTime.UtcNow, Guid.NewGuid(),
            $"AR-{recordNumber}");
        model.ApplyLocationChanged(locationId);
        return model;
    }

    private static CitationReadModel CreateCitation(
        Guid id, long recordNumber, Guid jurisdictionId, Guid agencyId, Guid locationId, DateTime? issueDate = null)
    {
        var model = ReadModelRows.Citation(
            id, recordNumber, jurisdictionId, agencyId,
            "Test violation", issueDate ?? DateTime.UtcNow, DateTime.UtcNow, Guid.NewGuid(),
            $"CT-{recordNumber}");
        model.ApplyLocationChanged(locationId);
        return model;
    }

    private sealed class FakeTenantProvider(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId()       => agencyId;
        public Guid GetUserId()         => Guid.NewGuid();
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }

    private sealed class MapMarkersTestDbContext(DbContextOptions<MapMarkersTestDbContext> options)
        : DbContext(options), IApplicationDbContext
    {
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

        public DbSet<IncidentReadModel>  IncidentReadModels  { get; set; } = null!;
        public DbSet<ArrestReadModel>    ArrestReadModels    { get; set; } = null!;
        public DbSet<CitationReadModel>  CitationReadModels  { get; set; } = null!;
        public DbSet<LocationReadModel>  LocationReadModels  { get; set; } = null!;

        // Unused stubs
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
        public DbSet<Location>                      Locations                      => throw new NotImplementedException();
        public DbSet<PropertyItem> PropertyItems => throw new NotImplementedException();
        public DbSet<Vehicle> Vehicles => throw new NotImplementedException();
        public DbSet<VehiclePlate> VehiclePlates => throw new NotImplementedException();
        public DbSet<VehiclePersonLink> VehiclePersonLinks => throw new NotImplementedException();
        public DbSet<VehicleStatusEntry> VehicleStatusEntries => throw new NotImplementedException();
        public DbSet<VehicleReadModel> VehicleReadModels => throw new NotImplementedException();
        public DbSet<ProtectionOrder> ProtectionOrders => throw new NotImplementedException();
        public DbSet<Warrant> Warrants => throw new NotImplementedException();
        public DbSet<PropertyInvolvement> PropertyInvolvements => throw new NotImplementedException();
        public DbSet<PropertyReportItemNumber> PropertyReportItemNumbers => throw new NotImplementedException();
        public DbSet<VehicleInvolvement> VehicleInvolvements => throw new NotImplementedException();
        public DbSet<ReportVehicleNumber> ReportVehicleNumbers => throw new NotImplementedException();
        public DbSet<PropertyItemReadModel> PropertyItemReadModels => throw new NotImplementedException();
        public DbSet<Mugshot>                       Mugshots                       => throw new NotImplementedException();
        public DbSet<MugshotLink>                   MugshotLinks                   => throw new NotImplementedException();
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks => throw new NotImplementedException();
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
        public DbSet<IncidentArrestLink>            IncidentArrestLinks            => throw new NotImplementedException();
        public DbSet<IncidentCitationLink>          IncidentCitationLinks          => throw new NotImplementedException();
        public DbSet<ArrestChargeLink>              ArrestChargeLinks              => throw new NotImplementedException();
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
        public DbSet<NameReadModel>                 NameReadModels                 => throw new NotImplementedException();
        public DbSet<MugshotReadModel>              MugshotReadModels              => throw new NotImplementedException();
        public DbSet<MugshotLinkReadModel>          MugshotLinkReadModels          => throw new NotImplementedException();
        public DbSet<IncidentArrestLinkReadModel>   IncidentArrestLinkReadModels   => throw new NotImplementedException();
        public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => throw new NotImplementedException();
        public DbSet<AuditLogReadModel>             AuditLogReadModels             => throw new NotImplementedException();
        public DbSet<AgencyConfiguration>           AgencyConfigurations           => throw new NotImplementedException();
        public DbSet<AgencyRole> AgencyRoles => throw new NotImplementedException();
        public DbSet<AgencyModule> AgencyModules => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.OrgUnit> OrgUnits => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.Shift> Shifts => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.Personnel> Personnel => throw new NotImplementedException();
        public DbSet<AgencySequenceCounter>         AgencySequenceCounters         => throw new NotImplementedException();
        public DbSet<IncidentContributor> IncidentContributors => throw new NotImplementedException();
        public DbSet<ArrestContributor> ArrestContributors => throw new NotImplementedException();
        public IQueryable<UserRecordChange> UserRecordChanges => Enumerable.Empty<UserRecordChange>().AsQueryable();
        public DbSet<PinnedRecord> PinnedRecords { get; set; } = null!;
        public DbSet<UserHotkeyOverride> UserHotkeyOverrides { get; set; } = null!;
        public IQueryable<RestrictedRecord> RestrictedRecords => Enumerable.Empty<RestrictedRecord>().AsQueryable();
        public IQueryable<RecordAccessGrant> RecordAccessGrants => Enumerable.Empty<RecordAccessGrant>().AsQueryable();
        public DbSet<PicklistItem>                  PicklistItems                  => throw new NotImplementedException();
        public DbSet<PicklistSetting>               PicklistSettings               => throw new NotImplementedException();
        public DbSet<NameInvolvement> NameInvolvements => throw new NotImplementedException();
        public DbSet<LocationInvolvement> LocationInvolvements => throw new NotImplementedException();
        public DbSet<InvolvementReadModel> InvolvementReadModels => throw new NotImplementedException();
        public DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels => throw new NotImplementedException();
        public DbSet<NameNickname> NameNicknames => throw new NotImplementedException();
        public DbSet<NameDuplicateCandidate> NameDuplicateCandidates => throw new NotImplementedException();
        public DbSet<NameProposedUpdate> NameProposedUpdates => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Common.JurisdictionConfiguration> JurisdictionConfigurations => throw new NotImplementedException();
        public DbSet<NameDuplicateScanState> NameDuplicateScanStates => throw new NotImplementedException();
        public DbSet<NameMerge> NameMerges => throw new NotImplementedException();

        public void Detach<TEntity>(TEntity entity) where TEntity : class =>
            Entry(entity).State = EntityState.Detached;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // The report's copy of a person is an owned value of the involvement, as in AppDbContext.
            modelBuilder.Entity<NameInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<PropertyInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<VehicleInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceItem>().OwnsOne(x => x.IntakeCopy);

            // Unused here, and its JSON-converted values need the production mapping.

            modelBuilder.Ignore<NameProposedUpdate>();
            modelBuilder.Entity<IncidentReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<ArrestReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<CitationReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<LocationReadModel>().HasKey(x => x.Id);
        }

        public static MapMarkersTestDbContext Create()
        {
            var options = new DbContextOptionsBuilder<MapMarkersTestDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            return new MapMarkersTestDbContext(options);
        }
    }
}
