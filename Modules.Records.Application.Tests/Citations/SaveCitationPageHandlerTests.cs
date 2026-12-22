using Modules.Records.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Violations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Citations;

public sealed class SaveCitationPageHandlerTests
{
    [Theory]
    [InlineData(null, "DKT-NEW")]   // unset: the Texas default, so the form's fields are saved
    [InlineData("TX", "DKT-NEW")]
    [InlineData("CA", "DKT-OLD")]   // outside Texas the Texas-only fields are neither written nor removed
    public async Task Handle_WritesTexasCitationFields_OnlyForATexasAgency(string? state, string expectedDocket)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var (jurisdictionId, agencyId, userId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var citation = new Citation(jurisdictionId, agencyId, "Citation", DateTime.UtcNow.AddDays(-1), "CT-1");
        db.Citations.Add(citation);
        db.CitationTexasDetails.Add(new CitationTexasDetails(jurisdictionId, agencyId, citation.Id, "DKT-OLD", "1"));
        if (state is not null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId, agencyId, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new SaveCitationPageHandler(db, new TestTenantProvider(jurisdictionId, agencyId, userId), new UserModificationContext(userId));
        await handler.Handle(
            new SaveCitationPageCommand(citation.Id, null, "Citation", citation.IssueDate, null, "CT-1",
                TexasDetails: new CitationTexasDetailsInput("DKT-NEW", "2")),
            CancellationToken.None);

        Assert.Equal(expectedDocket, (await db.CitationTexasDetails.SingleAsync(d => d.CitationId == citation.Id)).DocketNumber);
    }

    [Fact]
    public async Task Handle_UpdatesCitationLinksAndCharges_WithSingleSaveCall()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();

        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var defendantNameId = Guid.NewGuid();
        // What the page's pickers offer (1.25 slice C): the agency's picklist items and the jurisdiction's records.
        var location = new LocationFactory().Create(jurisdictionId, "Main St", "Springfield", "100");
        var locationId = location.Id;
        var courtLocation = new LocationFactory().Create(jurisdictionId, "Court St", "Springfield", "1");
        var court = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.Court, "MC", "Municipal Court", sortOrder: 1);
        var plateState = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.State, "TX", "Texas", sortOrder: 1);
        var violationSource = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.ViolationSourceType, "ST", "State Statute", sortOrder: 1);
        var violationGroup = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.ViolationGroup, "SP", "Speed", sortOrder: 1);
        var speedBand = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.SpeedBand, "10", "10-14 over", sortOrder: 1);

        var tenantProvider = new TestTenantProvider(jurisdictionId, agencyId, userId);

        db.Access = RecordAccess.AllOf(agencyId);
        var modificationContext = new UserModificationContext(userId);
        var handler = new SaveCitationPageHandler(db, tenantProvider, modificationContext);

        var citation = new Citation(jurisdictionId, agencyId, "Original citation", DateTime.UtcNow.AddDays(-2), "CT-1");
        var defendantName = new Name(
            jurisdictionId,
            agencyId,
            NameTypes.Person,
            "Driver",
            "Jamie",
            "Q",
            null,
            null,
            new DateTime(1991, 7, 14),
            "TXD123456",
            null,
            68,
            145,
            null,
            null,
            null,
            "Austin",
            "FBI-1",
            "LOCAL-1",
            "111-22-3333",
            true,
            null,
            "555-0100");
        db.Entry(defendantName).Property(nameof(Name.Id)).CurrentValue = defendantNameId;
        var incidentToRemove = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Details = new IncidentDetails
            {
                Description = "Old incident",
                IncidentNum = "INC-OLD",
                LocalNum = "LOC-OLD"
            }
        });
        var incidentToAdd = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Details = new IncidentDetails
            {
                Description = "New incident",
                IncidentNum = "INC-NEW",
                LocalNum = "LOC-NEW"
            }
        });
        var chargeToRemove = new Charge(jurisdictionId, agencyId, UsStates.Texas, "Remove", "Cat", "Group", "Person", "020", OffenseLevel.MisdemeanorUnspecified, true);
        var chargeToAdd = new Charge(jurisdictionId, agencyId, UsStates.Texas, "Add", "Cat", "Group", "Person", "021", OffenseLevel.FelonyUnspecified, true);

        var officerName = new Name(jurisdictionId, agencyId, NameTypes.Person, "Riley", "Sam", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);
        db.Citations.Add(citation);
        db.Names.AddRange(defendantName, officerName);
        db.Entry(officerName).Property(nameof(Name.RecordNumber)).CurrentValue = 8877L;
        db.Locations.AddRange(location, courtLocation);
        db.PicklistItems.AddRange(court, plateState, violationSource, violationGroup, speedBand);
        db.Incidents.AddRange(incidentToRemove, incidentToAdd);
        db.Charges.AddRange(chargeToRemove, chargeToAdd);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(jurisdictionId, incidentToRemove.Id, citation.Id, userId));
        db.CitationChargeLinks.Add(new CitationChargeLink(jurisdictionId, citation.Id, chargeToRemove.Id, userId));
        await db.SaveChangesAsync(CancellationToken.None);
        db.ResetSaveChangesCallCount();

        var command = new SaveCitationPageCommand(
            citation.Id,
            defendantNameId,
            "Updated citation",
            DateTime.UtcNow.AddHours(-3),
            court.Id,
            "CT-200",
            locationId,
            new NameSnapshotInput(
                NameTypes.Person,
                "Updated",
                "Taylor",
                null,
                null,
                null,
                new DateTime(1992, 5, 6),
                "DL-200",
                null,
                71,
                190,
                null,
                null,
                null,
                "Plano",
                "FBI-200",
                "LOCAL-200",
                "555-0100",
                "12",
                "555-0200",
                "34",
                "555-0300",
                "56",
                "222-33-4444",
                true,
                null,
                new NameSnapshotAddressDto(null, null, "New primary address"),
                new NameSnapshotAddressDto(null, null, "New secondary address")),
            new CitationOfficerProfileInput(
                officerName.Id,
                8877,
                "Officer Riley",
                "Officer",
                "B-42",
                "U-7"),
            new CitationTexasDetailsInput(
                "DKT-77",
                "12"),
            new CitationVehicleInput(
                "TX-ABC123",
                plateState.Id,
                2025,
                2022,
                "Ford",
                "SUV",
                "Blue",
                true,
                false),
            OffenseDetails: new CitationOffenseDetailsInput(
                violationSource.Id,
                "545.351",
                violationGroup.Id,
                "Speeding",
                72,
                55,
                speedBand.Id,
                "Unsafe speed for posted conditions",
                "IH-35 frontage road",
                DateTime.UtcNow.AddDays(21),
                courtLocation.Id,
                DateTime.UtcNow.Date,
                "Officer Riley",
                "Jamie Driver",
                "Bond accepted at window 2",
                "RCPT-12"),
            ViolationFlags: [ViolationFlagKey.NoSignal, ViolationFlagKey.Ice],
            IncidentIdsToAdd: [incidentToAdd.Id],
            IncidentIdsToRemove: [incidentToRemove.Id],
            ChargeIdsToAdd: [chargeToAdd.Id],
            ChargeIdsToRemove: [chargeToRemove.Id]);

        await handler.Handle(command, CancellationToken.None);

        Assert.Equal(1, db.SaveChangesCallCount);

        var savedCitation = await db.Citations.SingleAsync(c => c.Id == citation.Id);
        Assert.Equal("Updated citation", savedCitation.Description);
        Assert.Equal("CT-200", savedCitation.CitationNum);
        Assert.Equal(locationId, savedCitation.LocationId);
        Assert.Equal(defendantNameId, savedCitation.DefendantNameId);

        var snapshot = await db.CitationNameSnapshots.SingleAsync(s => s.CitationId == citation.Id);
        Assert.Equal("Updated", snapshot.LastOrBusinessName);
        Assert.Equal("Taylor", snapshot.FirstName);
        Assert.Equal("DL-200", snapshot.DriversLicenseNumber);
        Assert.Equal("Plano", snapshot.PlaceOfBirth);
        Assert.Equal("New primary address", snapshot.PrimaryLocationAddress);
        Assert.Equal("New secondary address", snapshot.SecondaryLocationAddress);
        Assert.True(snapshot.IsCitizen);
        Assert.Equal(userId, snapshot.LastCopiedByUserId);
        Assert.NotNull(snapshot.LastCopiedAtUtc);

        var officerProfile = await db.CitationOfficerProfiles.SingleAsync(p => p.CitationId == citation.Id);
        Assert.Equal("Officer Riley", officerProfile.OfficerName);
        Assert.Equal("Officer", officerProfile.Title);
        Assert.Equal("B-42", officerProfile.BadgeOrIdentifier);
        Assert.Equal("U-7", officerProfile.UnitNumber);
        Assert.Equal(8877, officerProfile.SourceNameRecordNumber);

        var texasDetails = await db.CitationTexasDetails.SingleAsync(d => d.CitationId == citation.Id);
        Assert.Equal("DKT-77", texasDetails.DocketNumber);
        Assert.Equal("12", texasDetails.PageNumber);

        var offenseDetails = await db.CitationOffenseDetails.SingleAsync(d => d.CitationId == citation.Id);
        Assert.Equal("545.351", offenseDetails.ViolationSection);
        Assert.Equal("Speeding", offenseDetails.PrimaryViolationDescription);
        Assert.Equal(72, offenseDetails.SpeedMph);
        Assert.Equal(55, offenseDetails.ZoneMph);
        Assert.Equal("Unsafe speed for posted conditions", offenseDetails.NarrativeOtherViolations);
        Assert.Equal("IH-35 frontage road", offenseDetails.OccurredAtText);
        Assert.Equal("Officer Riley", offenseDetails.ComplainantSignatureText);
        Assert.Equal("Jamie Driver", offenseDetails.DefendantSignatureText);
        Assert.Equal("Bond accepted at window 2", offenseDetails.AcceptedBondNotes);
        Assert.Equal("RCPT-12", offenseDetails.ReceiptNumber);

        var flags = await db.CitationViolationFlags.Where(f => f.CitationId == citation.Id).ToListAsync();
        Assert.Equal(2, flags.Count);
        Assert.Contains(flags, f => f.Key == ViolationFlagKey.NoSignal && f.Source == ViolationFlagSource.Manual);
        Assert.Contains(flags, f => f.Key == ViolationFlagKey.Ice && f.Source == ViolationFlagSource.Manual);

        var vehicle = await db.CitationVehicles.SingleAsync(v => v.CitationId == citation.Id);
        Assert.Equal("TX-ABC123", vehicle.PlateNumber);
        Assert.Equal(2025, vehicle.PlateYear);
        Assert.Equal(2022, vehicle.ModelYear);
        Assert.Equal("Ford", vehicle.Make);
        Assert.Equal("SUV", vehicle.Style);
        Assert.Equal("Blue", vehicle.Color);
        Assert.True(vehicle.IsCommercial);
        Assert.False(vehicle.CarriesHazardousMaterial);

        var linkedIncidentIds = await db.IncidentCitationLinks
            .Where(link => link.CitationId == citation.Id)
            .Select(link => link.IncidentId)
            .ToListAsync();
        Assert.Single(linkedIncidentIds);
        Assert.Contains(incidentToAdd.Id, linkedIncidentIds);

        var chargeLinkIds = await db.CitationChargeLinks
            .Where(link => link.CitationId == citation.Id)
            .Select(link => link.ChargeId)
            .ToListAsync();
        Assert.Single(chargeLinkIds);
        Assert.Contains(chargeToAdd.Id, chargeLinkIds);
    }

    [Fact]
    public async Task Handle_RefusesASaveMadeAgainstAnOlderVersion()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var (jurisdictionId, agencyId, userId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var citation = new Citation(jurisdictionId, agencyId, "Citation", DateTime.UtcNow.AddDays(-1), "CT-1");
        db.Citations.Add(citation);
        await db.SaveChangesAsync(CancellationToken.None);
        var handler = new SaveCitationPageHandler(db, new TestTenantProvider(jurisdictionId, agencyId, userId), new UserModificationContext(userId));

        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.RecordVersionConflictException>(() => handler.Handle(
            new SaveCitationPageCommand(citation.Id, null, "Changed", citation.IssueDate, null, "CT-1", ExpectedVersion: Guid.NewGuid()),
            CancellationToken.None));

        Assert.Equal("Citation", (await db.Citations.AsNoTracking().SingleAsync(c => c.Id == citation.Id)).Description);
    }

    [Fact]
    public async Task Handle_MovesTheVersion_WhenWhatItKeepsBesideTheCitationChanges_AndOnlyThen()
    {
        // 1.25 slice C: the vehicle, flags and the other blocks live in their own tables, so a change to them changes no
        // column of the citation's row; the handler gives the citation a new version itself, and only for a real change.
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var (jurisdictionId, agencyId, userId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var citation = new Citation(jurisdictionId, agencyId, "Citation", DateTime.UtcNow.AddDays(-1), "CT-1");
        db.Citations.Add(citation);
        await db.SaveChangesAsync(CancellationToken.None);
        var handler = new SaveCitationPageHandler(db, new TestTenantProvider(jurisdictionId, agencyId, userId), new UserModificationContext(userId));
        var save = new SaveCitationPageCommand(citation.Id, null, "Citation", citation.IssueDate, null, "CT-1");

        var before = citation.ContentVersion;
        await handler.Handle(save, CancellationToken.None);
        Assert.Equal(before, citation.ContentVersion);

        await handler.Handle(save with { Vehicle = new CitationVehicleInput("ABC123") }, CancellationToken.None);
        var withVehicle = citation.ContentVersion;
        Assert.NotEqual(before, withVehicle);

        await handler.Handle(save with { Vehicle = new CitationVehicleInput("ABC123") }, CancellationToken.None);
        Assert.Equal(withVehicle, citation.ContentVersion);

        await handler.Handle(save with { Vehicle = new CitationVehicleInput("ABC123"), ViolationFlags = [ViolationFlagKey.NoSignal] }, CancellationToken.None);
        var withFlag = citation.ContentVersion;
        Assert.NotEqual(withVehicle, withFlag);

        await handler.Handle(save with { Vehicle = new CitationVehicleInput("ABC123"), ViolationFlags = [ViolationFlagKey.NoSignal] }, CancellationToken.None);
        Assert.Equal(withFlag, citation.ContentVersion);

        await handler.Handle(save, CancellationToken.None); // the vehicle left out is removed
        Assert.NotEqual(withFlag, citation.ContentVersion);
        Assert.False(await db.CitationVehicles.AnyAsync(v => v.CitationId == citation.Id));
    }

    [Fact]
    public async Task Handle_RefusesAChoiceThePagesPickersDoNotOffer_ButKeepsOneItAlreadyHolds()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var (jurisdictionId, agencyId, userId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var otherAgencysCourt = new PicklistItem(jurisdictionId, Guid.NewGuid(), PicklistTypes.Court, "OC", "Other court", sortOrder: 1);
        var retiredCourt = new PicklistItem(jurisdictionId, agencyId, PicklistTypes.Court, "RC", "Retired court", sortOrder: 1);
        var citation = new Citation(jurisdictionId, agencyId, "Citation", DateTime.UtcNow.AddDays(-1), "CT-1");
        db.PicklistItems.AddRange(otherAgencysCourt, retiredCourt);
        db.Citations.Add(citation);
        await db.SaveChangesAsync(CancellationToken.None);
        var handler = new SaveCitationPageHandler(db, new TestTenantProvider(jurisdictionId, agencyId, userId), new UserModificationContext(userId));
        var save = new SaveCitationPageCommand(citation.Id, null, "Citation", citation.IssueDate, retiredCourt.Id, "CT-1");

        await handler.Handle(save, CancellationToken.None);
        retiredCourt.Deactivate();
        await db.SaveChangesAsync(CancellationToken.None);

        // Kept as it was, though since deactivated; a new one must be an active choice of the agency's.
        await handler.Handle(save, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(save with { CourtId = otherAgencysCourt.Id }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(save with { LocationId = Guid.NewGuid() }, CancellationToken.None));
    }
}
