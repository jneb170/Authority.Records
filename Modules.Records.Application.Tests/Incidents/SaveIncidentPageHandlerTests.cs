using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Incidents;

public sealed class SaveIncidentPageHandlerTests
{
    [Fact]
    public async Task Handle_UpdatesIncidentAndChargeLinks_WithSingleSaveCall()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();

        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var tenantProvider = new TestTenantProvider(jurisdictionId, agencyId, userId);
        var modificationContext = new UserModificationContext(userId);
        // The save reads the agency's victim pseudonyms (roadmap 1.27), which needs the agency.
        db.Access = RecordAccess.AllOf(agencyId);
        var handler = new SaveIncidentPageHandler(db, tenantProvider, modificationContext, new Modules.Records.Application.Common.Behaviors.NullCurrentUserContext());

        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Details = new IncidentDetails
            {
                Description = "Original incident",
                IncidentNum = "INC-ORIG",
                LocalNum = "LOC-ORIG"
            }
        });

        var chargeToRemove = new Charge(jurisdictionId, agencyId, UsStates.Texas, "Remove", "Cat", "Group", "Person", "001", OffenseLevel.MisdemeanorUnspecified, false);
        var chargeToAdd = new Charge(jurisdictionId, agencyId, UsStates.Texas, "Add", "Cat", "Group", "Person", "002", OffenseLevel.FelonyUnspecified, false);

        // The place a save names is one of the jurisdiction's (IncidentLocationRules).
        var location = new LocationFactory().Create(jurisdictionId, "Main St", "Austin", streetNumber: "100");
        var locationId = location.Id;
        db.Locations.Add(location);
        db.Incidents.Add(incident);
        db.Charges.AddRange(chargeToRemove, chargeToAdd);
        db.IncidentChargeLinks.Add(new IncidentChargeLink(jurisdictionId, incident.Id, chargeToRemove.Id, userId));
        await db.SaveChangesAsync(CancellationToken.None);
        db.ResetSaveChangesCallCount();

        var command = new SaveIncidentPageCommand(
            incident.Id,
            new IncidentDetails
            {
                Description = "Updated incident",
                IncidentNum = "INC-ORIG",
                LocalNum = "LOC-1",
                CFSNum = "CFS-1"
            },
            locationId,
            new DateTime(2026, 3, 18, 8, 30, 0, DateTimeKind.Utc),
            [chargeToAdd.Id],
            [chargeToRemove.Id]);

        await handler.Handle(command, CancellationToken.None);

        Assert.Equal(1, db.SaveChangesCallCount);

        var savedIncident = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
        Assert.Equal("Updated incident", savedIncident.Description);
        Assert.Equal("INC-ORIG", savedIncident.IncidentNum);
        Assert.Equal(locationId, savedIncident.LocationId);

        var chargeLinks = await db.IncidentChargeLinks
            .Where(link => link.IncidentId == incident.Id)
            .Select(link => link.ChargeId)
            .ToListAsync();

        Assert.Single(chargeLinks);
        Assert.Contains(chargeToAdd.Id, chargeLinks);
    }
}
