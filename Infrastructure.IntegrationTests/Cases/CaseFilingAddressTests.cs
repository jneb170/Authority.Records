using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Issue #135: the screens write an address's direction and street type with the picklist label, which the
/// agency may reword; the filing packet, which leaves the agency, uses the stored code.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task The_filing_packet_writes_addresses_with_picklist_codes_and_the_screens_with_labels()
    {
        var s = await FilingSetupAsync();

        Guid locationId;
        await using (var db = CreateDb())
        {
            // The agency reworded both labels; the codes are the defaults'.
            var north = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Direction, "N", "North", 1);
            var avenue = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.StreetType, "Ave", "Avenue", 1);
            db.PicklistItems.AddRange(north, avenue);
            var home = new LocationFactory().Create(JurisdictionId, "Maple", "Plano", streetNumber: "4521",
                preDirectionId: north.Id, streetTypeId: avenue.Id, zip: "75074");
            db.Locations.Add(home);
            var defendant = await db.Names.SingleAsync(n => n.Id == s.DefendantId);
            defendant.SetLocations(home.Id, null, new UserModificationContext(Sergeant));
            await db.SaveChangesAsync();
            locationId = home.Id;
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        var preview = await Send(new ExportFilingPacketCommand(filingId, null));

        Assert.Equal("4521 N Maple Ave, Plano 75074", preview.Defendant.Address);

        var onScreen = await Send(new GetLocationByIdQuery(locationId));
        Assert.Equal("4521 North Maple Avenue", onScreen!.StreetLine);
    }
}
