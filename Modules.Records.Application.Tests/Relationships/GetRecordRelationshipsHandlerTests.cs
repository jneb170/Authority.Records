using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Relationships;

public sealed class GetRecordRelationshipsHandlerTests
{
    private static readonly ICurrentUserContext NoUser = new Reader();

    private sealed class Reader : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
    }

    private static RelationshipTestDbContext WithAccess(RelationshipTestDbContext db, Guid agencyId)
    {
        db.Access = RecordAccess.AllOf(agencyId);
        return db;
    }

    [Fact]
    public async Task IncidentQuery_Returns_Location_Arrests_And_Citations()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var locationId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();
        var arrestId = Guid.NewGuid();
        var citationId = Guid.NewGuid();
        var nameId = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, 6001, jurisdictionId, "Central Precinct"));
        db.IncidentReadModels.Add(CreateIncident(incidentId, 1001, jurisdictionId, agencyId, locationId, "INC-1001", "Burglary"));
        db.NameReadModels.Add(CreateName(nameId, 3001, jurisdictionId, "Mills", "Casey"));
        db.ArrestReadModels.Add(CreateArrest(arrestId, 2001, jurisdictionId, agencyId, nameId, "AR-2001"));
        db.CitationReadModels.Add(CreateCitation(citationId, 4001, jurisdictionId, agencyId, "Noise violation", "CT-4001"));
        db.IncidentArrestLinkReadModels.Add(ReadModelRows.IncidentArrestLink(Guid.NewGuid(), jurisdictionId, incidentId, 1001, "INC-1001", arrestId, DateTime.UtcNow));
        db.IncidentCitationLinkReadModels.Add(ReadModelRows.IncidentCitationLink(Guid.NewGuid(), jurisdictionId, incidentId, 1001, "INC-1001", citationId, DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, 1001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("INC-1001", result.Source.Title);
        Assert.Contains(result.Groups, g => g.Title == "Location" && g.Items.Single().NavigationUrl == "/app/locations/by-number/6001");
        Assert.Contains(result.Groups, g => g.Title == "Linked Arrests" && g.Items.Single().NavigationUrl == "/app/arrests/by-number/2001");
        Assert.Contains(result.Groups, g => g.Title == "Linked Citations" && g.Items.Single().NavigationUrl == "/app/citations/by-number/4001");
    }

    [Fact]
    public async Task IncidentQuery_Leaves_Out_Record_Types_The_Reader_Cannot_Read()
    {
        // Roadmap 1.3: an arrests module switched off, or a role without arrest.read or name.read, hides those
        // records from the incident's relationships too, not only from their own pages.
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();
        var arrestId = Guid.NewGuid();
        var citationId = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, 6001, jurisdictionId, "Central Precinct"));
        db.IncidentReadModels.Add(CreateIncident(incidentId, 1001, jurisdictionId, agencyId, locationId, "INC-1001", "Burglary"));
        db.ArrestReadModels.Add(CreateArrest(arrestId, 2001, jurisdictionId, agencyId, null, "AR-2001"));
        db.CitationReadModels.Add(CreateCitation(citationId, 4001, jurisdictionId, agencyId, "Noise violation", "CT-4001"));
        db.IncidentArrestLinkReadModels.Add(ReadModelRows.IncidentArrestLink(Guid.NewGuid(), jurisdictionId, incidentId, 1001, "INC-1001", arrestId, DateTime.UtcNow));
        db.IncidentCitationLinkReadModels.Add(ReadModelRows.IncidentCitationLink(Guid.NewGuid(), jurisdictionId, incidentId, 1001, "INC-1001", citationId, DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        db.Access = RecordAccess.For(agencyId, Guid.Empty, p => p is not (Permissions.ArrestRead or Permissions.LocationRead));
        var handler = new GetRecordRelationshipsHandler(db, new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, 1001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.DoesNotContain(result.Groups, g => g.Items.Any(i => i.NavigationUrl == "/app/arrests/by-number/2001"));
        Assert.DoesNotContain(result.Groups, g => g.Items.Any(i => i.NavigationUrl == "/app/locations/by-number/6001"));
        Assert.Contains(result.Groups, g => g.Title == "Linked Citations" && g.Items.Single().NavigationUrl == "/app/citations/by-number/4001");
    }

    [Fact]
    public async Task ArrestQuery_Is_Not_Found_For_A_Reader_Who_Cannot_Read_Arrests()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, agencyId, null, "AR-2001"));
        await db.SaveChangesAsync(CancellationToken.None);

        db.Access = RecordAccess.For(agencyId, Guid.Empty, p => p != Permissions.ArrestRead);
        var handler = new GetRecordRelationshipsHandler(db, new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        Assert.Null(await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Arrest, 2001),
            CancellationToken.None));
    }

    [Fact]
    public async Task ArrestQuery_Returns_PrimaryIncident_LinkedIncidents_Suspect_And_Location()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var primaryIncidentId = Guid.NewGuid();
        var linkedIncidentId = Guid.NewGuid();
        var arrestId = Guid.NewGuid();
        var nameId = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, 6001, jurisdictionId, "Station"));
        db.IncidentReadModels.Add(CreateIncident(primaryIncidentId, 1001, jurisdictionId, agencyId, null, "INC-1001", "Robbery"));
        db.IncidentReadModels.Add(CreateIncident(linkedIncidentId, 1002, jurisdictionId, agencyId, null, "INC-1002", "Trespassing"));
        db.NameReadModels.Add(CreateName(nameId, 3001, jurisdictionId, "Smith", "John"));
        db.ArrestReadModels.Add(CreateArrest(arrestId, 2001, jurisdictionId, agencyId, nameId, "AR-2001", primaryIncidentId, locationId));
        db.IncidentArrestLinkReadModels.Add(ReadModelRows.IncidentArrestLink(Guid.NewGuid(), jurisdictionId, linkedIncidentId, 1002, "INC-1002", arrestId, DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Arrest, 2001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("AR-2001", result.Source.Title);
        Assert.Contains(result.Groups, g => g.Title == "Primary Incident" && g.Items.Single().NavigationUrl == "/app/incidents/by-number/1001");
        Assert.Contains(result.Groups, g => g.Title == "Linked Incidents" && g.Items.Single().NavigationUrl == "/app/incidents/by-number/1002");
        Assert.Contains(result.Groups, g => g.Title == "Suspect" && g.Items.Single().NavigationUrl == "/app/names/by-number/3001");
        Assert.Contains(result.Groups, g => g.Title == "Location" && g.Items.Single().NavigationUrl == "/app/locations/by-number/6001");
    }

    [Fact]
    public async Task CitationQuery_Returns_LinkedIncidents_And_Location()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var citationId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        db.LocationReadModels.Add(CreateLocation(locationId, 6001, jurisdictionId, "Intersection"));
        db.IncidentReadModels.Add(CreateIncident(incidentId, 1001, jurisdictionId, agencyId, null, "INC-1001", "Traffic stop"));
        db.CitationReadModels.Add(CreateCitation(citationId, 4001, jurisdictionId, agencyId, "Speeding", "CT-4001", locationId));
        db.IncidentCitationLinkReadModels.Add(ReadModelRows.IncidentCitationLink(Guid.NewGuid(), jurisdictionId, incidentId, 1001, "INC-1001", citationId, DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Citation, 4001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("CT-4001", result.Source.Title);
        Assert.Contains(result.Groups, g => g.Title == "Linked Incidents" && g.Items.Single().NavigationUrl == "/app/incidents/by-number/1001");
        Assert.Contains(result.Groups, g => g.Title == "Location" && g.Items.Single().NavigationUrl == "/app/locations/by-number/6001");
    }

    [Fact]
    public async Task UnsupportedRecordType_Throws_ArgumentOutOfRangeException()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            handler.Handle(
                new GetRecordRelationshipsQuery("UnknownType", 1001),
                CancellationToken.None));
    }

    [Fact]
    public async Task NameQuery_Shares_Name_Across_Agencies_But_Hides_Other_Agency_Arrests()
    {
        // Names are the jurisdiction's shared master index (#118): another agency can open the
        // name, but only its own arrests and citations appear under it.
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var tenantAgencyId = Guid.NewGuid();
        var otherAgencyId = Guid.NewGuid();
        var nameId = Guid.NewGuid();

        db.NameReadModels.Add(CreateName(nameId, 3001, jurisdictionId, "Jordan", "Alex", agencyId: otherAgencyId));
        db.ArrestReadModels.AddRange(
            CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, otherAgencyId, nameId, "AR-2001"),
            CreateArrest(Guid.NewGuid(), 2002, jurisdictionId, tenantAgencyId, nameId, "AR-2002"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, tenantAgencyId), new FakeTenantProvider(jurisdictionId, tenantAgencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Name, 3001),
            CancellationToken.None);

        Assert.NotNull(result);
        var arrests = Assert.Single(result!.Groups, g => g.Title == "Related Arrests");
        var arrest = Assert.Single(arrests.Items);
        Assert.Equal(2002, arrest.RecordNumber);
    }

    [Fact]
    public async Task NameQuery_Returns_Citations_Where_Name_Is_Defendant()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var otherAgencyId = Guid.NewGuid();
        var otherJurisdictionId = Guid.NewGuid();
        var nameId = Guid.NewGuid();
        var otherNameId = Guid.NewGuid();

        db.NameReadModels.AddRange(
            CreateName(nameId, 3001, jurisdictionId, "Simmons", "Tyler", agencyId: agencyId),
            CreateName(otherNameId, 3002, jurisdictionId, "Other", "Person", agencyId: agencyId));
        db.CitationReadModels.AddRange(
            CreateCitation(Guid.NewGuid(), 4002, jurisdictionId, agencyId, "Public intoxication", "CT-4002", defendantNameId: nameId),
            CreateCitation(Guid.NewGuid(), 4001, jurisdictionId, agencyId, "Speeding", "CT-4001", defendantNameId: nameId),
            // Excluded: different defendant, no defendant, other agency, other jurisdiction.
            CreateCitation(Guid.NewGuid(), 4003, jurisdictionId, agencyId, "Noise", "CT-4003", defendantNameId: otherNameId),
            CreateCitation(Guid.NewGuid(), 4004, jurisdictionId, agencyId, "Parking", "CT-4004"),
            CreateCitation(Guid.NewGuid(), 4005, jurisdictionId, otherAgencyId, "Littering", "CT-4005", defendantNameId: nameId),
            CreateCitation(Guid.NewGuid(), 4006, otherJurisdictionId, agencyId, "Loitering", "CT-4006", defendantNameId: nameId));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Name, 3001),
            CancellationToken.None);

        Assert.NotNull(result);
        var group = Assert.Single(result.Groups, g => g.Title == "Related Citations");
        Assert.Collection(
            group.Items,
            item =>
            {
                Assert.Equal(RecordRelationshipRecordTypes.Citation, item.RecordType);
                Assert.Equal(4001, item.RecordNumber);
                Assert.Equal("CT-4001", item.Title);
                Assert.Equal("Speeding", item.Subtitle);
                Assert.Equal("/app/citations/by-number/4001", item.NavigationUrl);
                Assert.Equal("Defendant named in citation", item.RelationshipLabel);
            },
            item =>
            {
                Assert.Equal(4002, item.RecordNumber);
                Assert.Equal("/app/citations/by-number/4002", item.NavigationUrl);
                Assert.Equal("Defendant named in citation", item.RelationshipLabel);
            });
    }

    [Fact]
    public async Task NameQuery_Omits_Citations_Group_When_Name_Has_No_Citations()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var nameId = Guid.NewGuid();

        db.NameReadModels.Add(CreateName(nameId, 3001, jurisdictionId, "Jordan", "Alex", agencyId: agencyId));
        db.CitationReadModels.Add(CreateCitation(Guid.NewGuid(), 4001, jurisdictionId, agencyId, "Speeding", "CT-4001"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Name, 3001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.DoesNotContain(result.Groups, g => g.Title == "Related Citations");
    }

    [Fact]
    public async Task NameQuery_Returns_Arrests_Citations_And_Locations()
    {
        await using var db = RelationshipTestDbContext.Create();
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var nameId = Guid.NewGuid();
        var primaryLocationId = Guid.NewGuid();
        var secondaryLocationId = Guid.NewGuid();

        db.LocationReadModels.AddRange(
            CreateLocation(primaryLocationId, 7001, jurisdictionId, "Primary Address"),
            CreateLocation(secondaryLocationId, 7002, jurisdictionId, "Secondary Address"));

        db.NameReadModels.Add(CreateName(nameId, 3001, jurisdictionId, "Jordan", "Alex", primaryLocationId, secondaryLocationId, agencyId));
        db.ArrestReadModels.Add(CreateArrest(Guid.NewGuid(), 2001, jurisdictionId, agencyId, nameId, "AR-2001"));
        db.CitationReadModels.Add(CreateCitation(Guid.NewGuid(), 4001, jurisdictionId, agencyId, "Public intoxication", "CT-4001", defendantNameId: nameId));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, agencyId), new FakeTenantProvider(jurisdictionId, agencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Name, 3001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.Groups, g => g.Title == "Related Arrests" && g.Items.Single().NavigationUrl == "/app/arrests/by-number/2001");
        Assert.Contains(result.Groups, g => g.Title == "Related Citations" && g.Items.Single().NavigationUrl == "/app/citations/by-number/4001");
        Assert.Contains(result.Groups, g => g.Title == "Primary Location" && g.Items.Single().NavigationUrl == "/app/locations/by-number/7001");
        Assert.Contains(result.Groups, g => g.Title == "Secondary Location" && g.Items.Single().NavigationUrl == "/app/locations/by-number/7002");
    }

    [Fact]
    public async Task LocationQuery_Excludes_Relationships_From_Other_Jurisdictions()
    {
        await using var db = RelationshipTestDbContext.Create();
        var tenantJurisdictionId = Guid.NewGuid();
        var tenantAgencyId = Guid.NewGuid();
        var otherJurisdictionId = Guid.NewGuid();
        var locationId = Guid.NewGuid();

        db.LocationReadModels.AddRange(
            CreateLocation(locationId, 8001, tenantJurisdictionId, "Shared Title"),
            CreateLocation(Guid.NewGuid(), 8001, otherJurisdictionId, "Other Location"));

        db.IncidentReadModels.AddRange(
            CreateIncident(Guid.NewGuid(), 1101, tenantJurisdictionId, tenantAgencyId, locationId, "INC-1101", "Tenant incident"),
            CreateIncident(Guid.NewGuid(), 9901, otherJurisdictionId, Guid.NewGuid(), locationId, "INC-9901", "Other incident"));

        db.NameReadModels.AddRange(
            CreateName(Guid.NewGuid(), 3101, tenantJurisdictionId, "Tenant", "Taylor", primaryLocationId: locationId),
            CreateName(Guid.NewGuid(), 3901, otherJurisdictionId, "Other", "Olivia", primaryLocationId: locationId));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetRecordRelationshipsHandler(WithAccess(db, tenantAgencyId), new FakeTenantProvider(tenantJurisdictionId, tenantAgencyId), NoUser);

        var result = await handler.Handle(
            new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Location, 8001),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.Groups, g => g.Title == "Related Incidents" && g.Items.Single().RecordNumber == 1101);
        Assert.Contains(result.Groups, g => g.Title == "Related Names" && g.Items.Single().RecordNumber == 3101);
        Assert.DoesNotContain(result.Groups.SelectMany(g => g.Items), item => item.RecordNumber == 9901 || item.RecordNumber == 3901);
    }

    private static IncidentReadModel CreateIncident(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        Guid? locationId,
        string incidentNum,
        string description)
    {
        var model = ReadModelRows.Incident(
            id,
            recordNumber,
            jurisdictionId,
            agencyId,
            new IncidentDetails
            {
                IncidentNum = incidentNum,
                LocalNum = string.Empty,
                Description = description,
                CFSNum = string.Empty
            },
            RecordStatus.Open,
            DateTime.UtcNow,
            Guid.NewGuid());

        if (locationId.HasValue)
        {
            model.ApplyLocationChanged(locationId.Value);
        }

        return model;
    }

    private static ArrestReadModel CreateArrest(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        Guid? nameId,
        string arrestNumber,
        Guid? primaryIncidentId = null,
        Guid? locationId = null)
    {
        var model = ReadModelRows.Arrest(
            id,
            recordNumber,
            jurisdictionId,
            agencyId,
            nameId,
            DateTime.UtcNow,
            DateTime.UtcNow,
            Guid.NewGuid(),
            arrestNumber,
            primaryIncidentId);

        if (locationId.HasValue)
        {
            model.ApplyLocationChanged(locationId.Value);
        }

        return model;
    }

    private static CitationReadModel CreateCitation(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        string description,
        string citationNumber,
        Guid? locationId = null,
        Guid? defendantNameId = null)
    {
        var model = ReadModelRows.Citation(
            id,
            recordNumber,
            jurisdictionId,
            agencyId,
            description,
            DateTime.UtcNow,
            DateTime.UtcNow,
            Guid.NewGuid(),
            citationNumber);

        if (defendantNameId.HasValue)
        {
            model.ApplyDetailsChanged(description, model.IssueDate, null, citationNumber, defendantNameId);
        }

        if (locationId.HasValue)
        {
            model.ApplyLocationChanged(locationId.Value);
        }

        return model;
    }

    private static NameReadModel CreateName(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        string lastName,
        string firstName,
        Guid? primaryLocationId = null,
        Guid? secondaryLocationId = null,
        Guid? agencyId = null)
    {
        var model = ReadModelRows.Name(
            id,
            recordNumber,
            jurisdictionId,
            agencyId ?? Guid.NewGuid(),
            NameTypes.Person,
            lastName,
            firstName,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            false,
            null,
            DateTime.UtcNow,
            Guid.NewGuid());

        model.ApplyLocationChanged(primaryLocationId, secondaryLocationId);
        return model;
    }

    private static LocationReadModel CreateLocation(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        string commonPlaceName)
    {
        return ReadModelRows.Location(
            id,
            recordNumber,
            jurisdictionId,
            "123",
            null,
            "Main",
            null,
            null,
            "Metro",
            null,
            null,
            "12345",
            null,
            null,
            commonPlaceName,
            null,
            $"123 Main, Metro",
            DateTime.UtcNow,
            Guid.NewGuid());
    }

    private sealed class RelationshipTestDbContext(DbContextOptions<RelationshipTestDbContext> options)
        : DbContext(options), IApplicationDbContext
    {
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

        public DbSet<Incident> Incidents => throw new NotImplementedException();
        public IQueryable<Incident> AllIncidentsWithDeleted => throw new NotImplementedException();
        public DbSet<Arrest> Arrests => throw new NotImplementedException();
        public DbSet<ArrestNameSnapshot> ArrestNameSnapshots => throw new NotImplementedException();
        public DbSet<Citation> Citations => throw new NotImplementedException();
        public DbSet<CitationNameSnapshot> CitationNameSnapshots => throw new NotImplementedException();
        public DbSet<CitationOfficerProfile> CitationOfficerProfiles => throw new NotImplementedException();
        public DbSet<CitationTexasDetails> CitationTexasDetails => throw new NotImplementedException();
        public DbSet<CitationOffenseDetails> CitationOffenseDetails => throw new NotImplementedException();
        public DbSet<CitationViolationFlag> CitationViolationFlags => throw new NotImplementedException();
        public DbSet<CitationVehicle> CitationVehicles => throw new NotImplementedException();
        public DbSet<Charge> Charges => throw new NotImplementedException();
        public DbSet<Name> Names => throw new NotImplementedException();
        public DbSet<Location> Locations => throw new NotImplementedException();
        public DbSet<LocationPlaceName> LocationPlaceNames => throw new NotImplementedException();
        public DbSet<PremiseNote> PremiseNotes => throw new NotImplementedException();
        public DbSet<Mugshot> Mugshots => throw new NotImplementedException();
        public DbSet<MugshotLink> MugshotLinks => throw new NotImplementedException();
        public DbSet<Attachment> Attachments => throw new NotImplementedException();
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks => throw new NotImplementedException();
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
        public DbSet<IncidentArrestLink> IncidentArrestLinks => throw new NotImplementedException();
        public DbSet<IncidentCitationLink> IncidentCitationLinks => throw new NotImplementedException();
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
        public DbSet<VictimPseudonym> VictimPseudonyms { get; set; } = null!;
        public DbSet<CourtOrder> CourtOrders => throw new NotImplementedException();
        public DbSet<ReleaseCopy> ReleaseCopies => throw new NotImplementedException();
        public DbSet<ReleaseCopyFile> ReleaseCopyFiles => throw new NotImplementedException();
        public DbSet<CaseReadModel> CaseReadModels => throw new NotImplementedException();
        public DbSet<IncidentReadModel> IncidentReadModels { get; set; } = null!;
        public DbSet<ArrestReadModel> ArrestReadModels { get; set; } = null!;
        public DbSet<CitationReadModel> CitationReadModels { get; set; } = null!;
        public DbSet<NameReadModel> NameReadModels { get; set; } = null!;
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
        public DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels { get; set; } = null!;
        public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels { get; set; } = null!;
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
        public IQueryable<RestrictedRecord> RestrictedRecords => Enumerable.Empty<RestrictedRecord>().AsQueryable();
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

        public void Detach<TEntity>(TEntity entity) where TEntity : class =>
            Entry(entity).State = EntityState.Detached;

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
            // Victim pseudonyms (roadmap 1.27): read by the incident's screens; mapped as in AppDbContext.
            modelBuilder.Entity<VictimPseudonym>(b =>
            {
                b.HasKey(x => x.Id);
                b.Ignore(x => x.IsInForce);
                b.Ignore(x => x.OutstandingDuties);
                b.OwnsMany(x => x.DutiesDone, d =>
                {
                    d.WithOwner().HasForeignKey(x => x.PseudonymId);
                    d.HasKey(x => x.Id);
                });
                b.Navigation(x => x.DutiesDone).UsePropertyAccessMode(PropertyAccessMode.Field);
            });
            modelBuilder.Entity<IncidentReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<ArrestReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<CitationReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<NameReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<LocationReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<IncidentArrestLinkReadModel>().HasKey(x => x.Id);
            modelBuilder.Entity<IncidentCitationLinkReadModel>().HasKey(x => x.Id);
        }

        public static RelationshipTestDbContext Create()
        {
            var options = new DbContextOptionsBuilder<RelationshipTestDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

            return new RelationshipTestDbContext(options);
        }
    }

    private sealed class FakeTenantProvider(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.NewGuid();
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }
}
