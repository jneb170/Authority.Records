using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.ReadModels;

/// <summary>
/// The record projections write the record as it stands, never what the event carries: the event only names the
/// record. Each test hands the handler an event whose payload is older than the record (what the outbox delivers
/// late), and the row must match the record.
/// </summary>
public sealed class ProjectionUpdateHandlerTests
{
    [Fact]
    public async Task IncidentProjectionUpdate_CopiesTheIncident_NotTheEventPayload()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 10, 30, 0, DateTimeKind.Utc);
        var modifiedBy = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { Description = "Original", IncidentNum = "INC-101", LocalNum = "LOC-101", CFSNum = "CFS-101" },
        });
        var context = new UserModificationContext(modifiedBy);
        incident.UpdateDetails(new IncidentDetails { Description = "Updated", IncidentNum = "INC-101", LocalNum = "LOC-202", CFSNum = "CFS-202" }, now, context);
        incident.CorrectIncidentNumber("INC-202", "Typed wrong at entry", context, TimeSpan.FromMinutes(15));
        incident.SetLocation(locationId, context);
        Stamp(incident, modifiedBy, now);
        db.Incidents.Add(incident);
        db.IncidentReadModels.Add(ReadModelRows.Incident(
            incident.Id,
            101,
            incident.JurisdictionId,
            incident.AgencyId,
            new IncidentDetails { Description = "Original", IncidentNum = "INC-101", LocalNum = "LOC-101", CFSNum = "CFS-101" },
            RecordStatus.Draft,
            now.AddDays(-1),
            Guid.NewGuid()));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new IncidentProjectionHandler(db);
        await handler.Handle(
            new IncidentDetailsUpdatedDomainEvent(
                incident.Id,
                new IncidentDetails { Description = "An older save", IncidentNum = "INC-OLD", LocalNum = "LOC-OLD", CFSNum = "CFS-OLD" },
                now.AddDays(-2),
                Guid.NewGuid(),
                Guid.NewGuid())
            {
                OccurredOnUtc = now.AddMinutes(-5)
            },
            CancellationToken.None);

        var readModel = await db.IncidentReadModels.SingleAsync(i => i.Id == incident.Id);
        Assert.Equal("Updated", readModel.Description);
        Assert.Equal("INC-202", readModel.IncidentNum);
        Assert.Equal(now, readModel.OccurredOn);
        Assert.Equal(locationId, readModel.LocationId);
        Assert.Equal(modifiedBy, readModel.ModifiedBy);
        Assert.Equal(now, readModel.UpdatedAtUtc);
    }

    [Fact]
    public async Task IncidentProjectionStatusChange_UpdatesReadModelStatus()
    {
        // Regression: lifecycle transitions raise LifecycleStatusChangedDomainEvent<Incident>.
        // The projection used to subscribe to never-raised Incident{Opened,Closed,Archived}DomainEvent,
        // so the read-model Status silently never updated and the UI Open button appeared to no-op.
        // The event is raised through the real aggregate so AddDomainEvent stamps AggregateId
        // (the base DomainEvent.AggregateId has an internal setter the test assembly can't reach).
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Utc);

        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { Description = "Draft incident", IncidentNum = "INC-102", LocalNum = "LOC-102", CFSNum = "CFS-102" }
        });
        incident.Open(new UserModificationContext(Guid.NewGuid()), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        var evt = incident.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Incident>>().Single();
        db.Incidents.Add(incident);

        db.IncidentReadModels.Add(ReadModelRows.Incident(
            incident.Id,
            102,
            incident.JurisdictionId,
            incident.AgencyId,
            new IncidentDetails { Description = "Draft incident", IncidentNum = "INC-102", LocalNum = "LOC-102", CFSNum = "CFS-102" },
            RecordStatus.Draft,
            now.AddDays(-1),
            Guid.NewGuid()));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new IncidentProjectionHandler(db);
        await handler.Handle(evt, CancellationToken.None);

        var readModel = await db.IncidentReadModels.SingleAsync(i => i.Id == incident.Id);
        Assert.Equal("Open", readModel.Status);
    }

    [Fact]
    public async Task IncidentProjection_CountsTheIncidentsLinks_NotTheLinkEvents()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { Description = "Linked", IncidentNum = "INC-103", LocalNum = "", CFSNum = "" },
        });
        // The count is of live arrests (roadmap 1.3, D30), so the link names an arrest that is there.
        var arrest = new ArrestFactory().Create(
            incident.JurisdictionId, incident.AgencyId, Guid.NewGuid(), DateTime.UtcNow.AddDays(-1), "AR-103", null);
        var link = new IncidentArrestLink(incident.JurisdictionId, incident.Id, arrest.Id, Guid.NewGuid());
        var linked = link.DomainEvents.OfType<ArrestLinkedToIncidentDomainEvent>().Single();
        db.Incidents.Add(incident);
        db.Arrests.Add(arrest);
        db.IncidentArrestLinks.Add(link);
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new IncidentArrestLinkProjectionHandler(db);
        await handler.Handle(linked, CancellationToken.None);
        await handler.Handle(linked, CancellationToken.None);

        var readModel = await db.IncidentReadModels.SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(1, readModel.ArrestCount);
        Assert.Equal(0, readModel.CitationCount);
    }

    [Fact]
    public async Task ArrestProjectionStatusChange_UpdatesReadModelStatus()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 10, 15, 0, DateTimeKind.Utc);

        var arrest = new ArrestFactory().Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            now.AddDays(-1),
            "AR-202",
            null);
        arrest.Open(new UserModificationContext(Guid.NewGuid()), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        var evt = arrest.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Arrest>>().Single();
        db.Arrests.Add(arrest);

        var readModel = ReadModelRows.Arrest(
            arrest.Id,
            202,
            arrest.JurisdictionId,
            arrest.AgencyId,
            null,
            now.AddDays(-1),
            now.AddDays(-1),
            Guid.NewGuid(),
            "AR-202");
        readModel.ApplyStatusChange("Draft");
        db.ArrestReadModels.Add(readModel);
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new ArrestProjectionHandler(db);
        await handler.Handle(evt, CancellationToken.None);

        var updated = await db.ArrestReadModels.SingleAsync(a => a.Id == arrest.Id);
        Assert.Equal("Open", updated.Status);
    }

    [Fact]
    public async Task ArrestProjectionUpdate_CopiesTheArrest_NotTheEventPayload()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 11, 0, 0, DateTimeKind.Utc);
        var modifiedBy = Guid.NewGuid();
        var locationId = Guid.NewGuid();
        var nameId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();

        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), null, now.AddDays(-1), "AR-201", null);
        var context = new UserModificationContext(modifiedBy);
        arrest.UpdateDetails(nameId, now.AddDays(-1), null, "AR-202", incidentId, context);
        arrest.SetLocation(locationId, context);
        Stamp(arrest, modifiedBy, now);
        db.Arrests.Add(arrest);
        db.ArrestReadModels.Add(ReadModelRows.Arrest(
            arrest.Id,
            201,
            arrest.JurisdictionId,
            arrest.AgencyId,
            null,
            now.AddDays(-1),
            now.AddDays(-1),
            Guid.NewGuid(),
            "AR-201"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new ArrestProjectionHandler(db);
        await handler.Handle(
            new ArrestDetailsUpdatedDomainEvent(arrest.Id, Guid.NewGuid(), now, Guid.NewGuid(), "AR-OLD", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
            {
                OccurredOnUtc = now.AddMinutes(-5)
            },
            CancellationToken.None);

        var readModel = await db.ArrestReadModels.SingleAsync(a => a.Id == arrest.Id);
        Assert.Equal(nameId, readModel.NameId);
        Assert.Equal("AR-202", readModel.ArrestNum);
        Assert.Equal(incidentId, readModel.PrimaryIncidentId);
        Assert.Equal(locationId, readModel.LocationId);
        Assert.Equal(modifiedBy, readModel.ModifiedBy);
        Assert.Equal(now, readModel.UpdatedAtUtc);
    }

    [Fact]
    public async Task ArrestProjectionCreate_CopiesAggregateLocationId()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var arrestId = Guid.NewGuid();
        var nameId = Guid.NewGuid();
        var locationId = Guid.NewGuid();
        var createdAt = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

        var arrest = new ArrestFactory().Create(
            jurisdictionId,
            agencyId,
            nameId,
            createdAt,
            "AR-900",
            null);

        typeof(Arrest).GetProperty(nameof(Arrest.Id))!.SetValue(arrest, arrestId);
        arrest.SetLocation(locationId, new UserModificationContext(Guid.NewGuid()));

        db.Arrests.Add(arrest);
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new ArrestProjectionHandler(db);
        await handler.Handle(
            new ArrestCreatedDomainEvent(arrestId, jurisdictionId, nameId, createdAt, "AR-900", null)
            {
                OccurredOnUtc = createdAt
            },
            CancellationToken.None);

        var readModel = await db.ArrestReadModels.SingleAsync(a => a.Id == arrestId);
        Assert.Equal(locationId, readModel.LocationId);
    }

    [Fact]
    public async Task CitationProjectionUpdate_CopiesTheCitation_NotTheEventPayload()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 11, 30, 0, DateTimeKind.Utc);
        var modifiedBy = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Original citation", now.AddDays(-1), "CT-301");
        var context = new UserModificationContext(modifiedBy);
        citation.UpdateDetails("Updated citation", now.AddDays(-1), null, "CT-302", null, context);
        citation.SetLocation(locationId, context);
        Stamp(citation, modifiedBy, now);
        db.Citations.Add(citation);
        db.CitationReadModels.Add(ReadModelRows.Citation(
            citation.Id,
            301,
            citation.JurisdictionId,
            citation.AgencyId,
            "Original citation",
            now.AddDays(-1),
            now.AddDays(-1),
            Guid.NewGuid(),
            "CT-301"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new CitationProjectionHandler(db);
        await handler.Handle(
            new CitationDetailsUpdatedDomainEvent(citation.Id, "An older save", now, Guid.NewGuid(), "CT-OLD", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
            {
                OccurredOnUtc = now.AddMinutes(-5)
            },
            CancellationToken.None);

        var readModel = await db.CitationReadModels.SingleAsync(c => c.Id == citation.Id);
        Assert.Equal("Updated citation", readModel.Description);
        Assert.Equal("CT-302", readModel.CitationNum);
        Assert.Equal(locationId, readModel.LocationId);
        Assert.Equal(modifiedBy, readModel.ModifiedBy);
        Assert.Equal(now, readModel.UpdatedAtUtc);
    }

    [Fact]
    public async Task CitationProjectionIssue_CopiesTheIssuedCitation()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 11, 45, 0, DateTimeKind.Utc);
        var issuedBy = Guid.NewGuid();

        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Original citation", now.AddDays(-1), "CT-303");
        // Issuing needs the whole charging document; the projection only needs the result.
        typeof(Citation).GetProperty(nameof(Citation.IsIssued))!.SetValue(citation, true);
        Stamp(citation, issuedBy, now);
        db.Citations.Add(citation);
        db.CitationReadModels.Add(ReadModelRows.Citation(
            citation.Id,
            302,
            citation.JurisdictionId,
            citation.AgencyId,
            "Original citation",
            now.AddDays(-1),
            now.AddDays(-1),
            Guid.NewGuid(),
            "CT-303"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new CitationProjectionHandler(db);
        await handler.Handle(
            new CitationIssuedDomainEvent(citation.Id, issuedBy)
            {
                OccurredOnUtc = now
            },
            CancellationToken.None);

        var readModel = await db.CitationReadModels.SingleAsync(c => c.Id == citation.Id);
        Assert.True(readModel.IsIssued);
        Assert.Equal(issuedBy, readModel.ModifiedBy);
        Assert.Equal(now, readModel.UpdatedAtUtc);
    }

    [Fact]
    public async Task NameProjectionUpdate_CopiesTheName_NotTheEventPayload()
    {
        await using var db = ProjectionUpdateTestDbContextFactory.Create();
        var now = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
        var modifiedBy = Guid.NewGuid();
        var primaryLocationId = Guid.NewGuid();
        var secondaryLocationId = Guid.NewGuid();

        var name = new Name(Guid.NewGuid(), Guid.NewGuid(), NameTypes.Person, "Original", "Taylor", null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);
        var context = new UserModificationContext(modifiedBy);
        name.UpdateDetails(NameTypes.Person, "Updated", "Morgan", null, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, false, null, new AgencyCalendar(DateTime.UtcNow, TimeZoneInfo.Utc), context);
        name.SetLocations(primaryLocationId, secondaryLocationId, context);
        Stamp(name, modifiedBy, now);
        db.Names.Add(name);
        db.NameReadModels.Add(ReadModelRows.Name(
            id: name.Id,
            recordNumber: 401,
            jurisdictionId: name.JurisdictionId,
            agencyId: name.AgencyId,
            nameType: NameTypes.Person,
            lastOrBusinessName: "Original",
            firstName: "Taylor",
            middleName: null,
            sexId: null,
            raceId: null,
            dateOfBirth: null,
            driversLicenseNumber: null,
            driversLicenseStateId: null,
            heightInches: null,
            weightLbs: null,
            hairColorId: null,
            eyeColorId: null,
            suffixId: null,
            placeOfBirth: null,
            fbiNumber: null,
            localNumber: null,
            socialSecurityNumber: null,
            isCitizen: false,
            deceasedDate: null,
            createdAtUtc: now.AddDays(-1),
            createdBy: Guid.NewGuid()));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new NameProjectionHandler(db);
        await handler.Handle(
            new NameDetailsUpdatedDomainEvent(
                name.Id,
                NameTypes.Person,
                "An older save",
                "Older",
                null,
                Guid.NewGuid(),
                Guid.NewGuid(),
                new DateTime(1990, 1, 2),
                "DL-100",
                Guid.NewGuid(),
                72,
                190,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Springfield",
                "FBI-100",
                "LOCAL-100",
                "555-1000",
                "12",
                "555-2000",
                "34",
                "555-3000",
                "56",
                false,
                true,
                null,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid())
            {
                OccurredOnUtc = now.AddMinutes(-5)
            },
            CancellationToken.None);

        var readModel = await db.NameReadModels.SingleAsync(n => n.Id == name.Id);
        Assert.Equal("Updated", readModel.LastOrBusinessName);
        Assert.Equal("Morgan", readModel.FirstName);
        Assert.Null(readModel.DriversLicenseNumber);
        Assert.Equal(primaryLocationId, readModel.PrimaryLocationId);
        Assert.Equal(secondaryLocationId, readModel.SecondaryLocationId);
        Assert.Equal(modifiedBy, readModel.ModifiedBy);
        Assert.Equal(now, readModel.UpdatedAtUtc);
    }

    /// <summary>What the audit interceptor stamps at save in the application, which this context has not.</summary>
    private static void Stamp(AggregateRoot aggregate, Guid modifiedBy, DateTime modifiedAt)
    {
        typeof(AggregateRoot).GetProperty(nameof(AggregateRoot.ModifiedBy))!.SetValue(aggregate, modifiedBy);
        typeof(AggregateRoot).GetProperty(nameof(AggregateRoot.ModifiedAt))!.SetValue(aggregate, modifiedAt);
    }
}

internal sealed class ProjectionUpdateTestDbContext(DbContextOptions<ProjectionUpdateTestDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

    public DbSet<IncidentReadModel> IncidentReadModels { get; set; } = null!;
    public DbSet<ArrestReadModel> ArrestReadModels { get; set; } = null!;
    public DbSet<CitationReadModel> CitationReadModels { get; set; } = null!;
    public DbSet<NameReadModel> NameReadModels { get; set; } = null!;
    public DbSet<Arrest> Arrests { get; set; } = null!;

    public DbSet<Incident> Incidents => Set<Incident>();
    public IQueryable<Incident> AllIncidentsWithDeleted => throw new NotImplementedException();
    public DbSet<ArrestNameSnapshot> ArrestNameSnapshots => throw new NotImplementedException();
    public DbSet<Citation> Citations { get; set; } = null!;
    public DbSet<CitationNameSnapshot> CitationNameSnapshots => throw new NotImplementedException();
    public DbSet<CitationOfficerProfile> CitationOfficerProfiles => throw new NotImplementedException();
    public DbSet<CitationTexasDetails> CitationTexasDetails => throw new NotImplementedException();
    public DbSet<CitationOffenseDetails> CitationOffenseDetails => throw new NotImplementedException();
    public DbSet<CitationViolationFlag> CitationViolationFlags => throw new NotImplementedException();
    public DbSet<CitationVehicle> CitationVehicles => throw new NotImplementedException();
    public DbSet<Charge> Charges => throw new NotImplementedException();
    public DbSet<Name> Names { get; set; } = null!;
    public DbSet<Location> Locations => throw new NotImplementedException();
    public DbSet<LocationPlaceName> LocationPlaceNames => throw new NotImplementedException();
    public DbSet<PremiseNote> PremiseNotes => throw new NotImplementedException();
    public DbSet<Mugshot> Mugshots { get; set; } = null!;
    public DbSet<MugshotLink> MugshotLinks { get; set; } = null!;
    public DbSet<Attachment> Attachments { get; set; } = null!;
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks => throw new NotImplementedException();
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentArrestLink> IncidentArrestLinks { get; set; } = null!;
    public DbSet<IncidentCitationLink> IncidentCitationLinks { get; set; } = null!;
    public DbSet<ArrestChargeLink> ArrestChargeLinks => throw new NotImplementedException();
    public DbSet<ArrestTracking> ArrestTrackings => throw new NotImplementedException();
    public DbSet<ArrestCustody> ArrestCustodies => throw new NotImplementedException();
    public DbSet<ArrestAffidavit> ArrestAffidavits => throw new NotImplementedException();
    public DbSet<ArrestAffidavitFile> ArrestAffidavitFiles => throw new NotImplementedException();
    public DbSet<IncidentFamilyViolence> IncidentFamilyViolences => throw new NotImplementedException();
    public DbSet<CitationChargeLink> CitationChargeLinks => throw new NotImplementedException();
    public DbSet<IncidentChargeLink> IncidentChargeLinks => throw new NotImplementedException();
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
    public DbSet<LocationReadModel> LocationReadModels => throw new NotImplementedException();
    public DbSet<PropertyItemReadModel> PropertyItemReadModels => throw new NotImplementedException();
    public DbSet<PropertyItem> PropertyItems => throw new NotImplementedException();
    public DbSet<Vehicle> Vehicles => throw new NotImplementedException();
    public DbSet<VehiclePlate> VehiclePlates => throw new NotImplementedException();
    public DbSet<VehiclePersonLink> VehiclePersonLinks => throw new NotImplementedException();
    public DbSet<VehicleStatusEntry> VehicleStatusEntries => throw new NotImplementedException();
    public DbSet<CitationVehicleLink> CitationVehicleLinks => throw new NotImplementedException();
    public DbSet<VehicleReadModel> VehicleReadModels => throw new NotImplementedException();
    public DbSet<ProtectionOrder> ProtectionOrders => throw new NotImplementedException();
    public DbSet<Warrant> Warrants => throw new NotImplementedException();
    public DbSet<PropertyInvolvement> PropertyInvolvements => throw new NotImplementedException();
    public DbSet<PropertyReportItemNumber> PropertyReportItemNumbers => throw new NotImplementedException();
    public DbSet<VehicleInvolvement> VehicleInvolvements => throw new NotImplementedException();
    public DbSet<ReportVehicleNumber> ReportVehicleNumbers => throw new NotImplementedException();
    public DbSet<MugshotReadModel> MugshotReadModels => throw new NotImplementedException();
    public DbSet<MugshotLinkReadModel> MugshotLinkReadModels => throw new NotImplementedException();
    public DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels { get; set; } = null!;
    public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => throw new NotImplementedException();
    public DbSet<AuditLogReadModel> AuditLogReadModels => throw new NotImplementedException();
    public DbSet<AgencyConfiguration> AgencyConfigurations => throw new NotImplementedException();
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
    public DbSet<AgencySequenceCounter> AgencySequenceCounters => throw new NotImplementedException();
    public DbSet<IncidentContributor> IncidentContributors => throw new NotImplementedException();
    public DbSet<OfficerOfRecord> OfficersOfRecord => throw new NotImplementedException();
    public DbSet<ArrestContributor> ArrestContributors => throw new NotImplementedException();
    public IQueryable<UserRecordChange> UserRecordChanges => Enumerable.Empty<UserRecordChange>().AsQueryable();
    public DbSet<PinnedRecord> PinnedRecords { get; set; } = null!;
    public DbSet<RecentRecord> RecentRecords { get; set; } = null!;
    public DbSet<WorkNotice> WorkNotices { get; set; } = null!;
    public DbSet<UserSetting> UserSettings { get; set; } = null!;
    public IQueryable<RestrictedRecord> RestrictedRecords => Set<RestrictedRecord>().AsNoTracking();
    public IQueryable<RecordAccessGrant> RecordAccessGrants => Enumerable.Empty<RecordAccessGrant>().AsQueryable();
    public DbSet<PicklistItem> PicklistItems => throw new NotImplementedException();
    public DbSet<JurisdictionPicklist> JurisdictionPicklists => throw new NotImplementedException();
    public DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies => throw new NotImplementedException();
    public DbSet<PicklistSetting> PicklistSettings => throw new NotImplementedException();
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
        => Entry(entity).State = EntityState.Detached;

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
        modelBuilder.Entity<RestrictedRecord>().HasKey(x => x.RecordId);
        modelBuilder.Entity<IncidentReadModel>().HasKey(x => x.Id);
        modelBuilder.Entity<ArrestReadModel>().HasKey(x => x.Id);
        modelBuilder.Entity<CitationReadModel>().HasKey(x => x.Id);
        modelBuilder.Entity<NameReadModel>().HasKey(x => x.Id);
        modelBuilder.Entity<IncidentArrestLinkReadModel>().HasKey(x => x.Id);
        modelBuilder.Entity<Arrest>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        // The projections copy the record as it stands, with its links and the photo its lists show.
        modelBuilder.Entity<Citation>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<Name>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<IncidentArrestLink>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<IncidentCitationLink>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<MugshotLink>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<Mugshot>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
        });
        // The projection copies the incident's own columns (its review state too, roadmap 1.1).
        modelBuilder.Entity<Incident>(b =>
        {
            b.HasKey(x => x.Id);
            b.Ignore(x => x.DomainEvents);
            b.Ignore(x => x.Details);
            b.Ignore(x => x.Offenses);
            b.Ignore(x => x.Victims);
            b.Ignore(x => x.Offenders);
            b.Ignore(x => x.Reviews);
            b.Ignore(x => x.PendingReview);
            b.Ignore(x => x.LatestReview);
        });
    }
}

internal static class ProjectionUpdateTestDbContextFactory
{
    public static ProjectionUpdateTestDbContext Create()
    {
        var options = new DbContextOptionsBuilder<ProjectionUpdateTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ProjectionUpdateTestDbContext(options);
    }
}
