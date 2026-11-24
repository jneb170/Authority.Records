using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// Issue #135: the location queries resolve the direction and street type picklists, so a location chip reads
/// "4521 Maple Ave, Plano" rather than "4521 Maple Plano".
/// </summary>
public sealed class LocationStreetLineTests : ProjectionHarness
{
    [Fact]
    public async Task Queries_ResolveDirectionsAndStreetType()
    {
        var north = await SeedPicklistItemAsync(PicklistTypes.Direction, "N");
        var avenue = await SeedPicklistItemAsync(PicklistTypes.StreetType, "Ave");

        var recordNumber = await Send(new CreateLocationCommand(
            "Maple", "Plano", StreetNumber: "4521", PreDirectionId: north, StreetTypeId: avenue, Zip: "75074"));

        var byNumber = await Send(new GetLocationByRecordNumberQuery(recordNumber));
        Assert.Equal("4521 N Maple Ave", byNumber!.StreetLine);
        Assert.Equal("4521 N Maple Ave, Plano", LocationAddressFormatter.ShortAddress(byNumber));

        var found = Assert.Single(await Send(new SearchLocationsQuery(AddressContains: "Maple")));
        Assert.Equal("4521 N Maple Ave", found.StreetLine);

        var listed = Assert.Single((await Send(new GetLocationsPageQuery(AddressContains: "Maple"))).Items);
        Assert.Equal("4521 N Maple Ave", listed.StreetLine);
    }

    [Fact]
    public async Task Queries_WithoutPicklistValues_GiveNumberAndStreet()
    {
        var recordNumber = await Send(new CreateLocationCommand("Willow", "Plano", StreetNumber: "1450"));

        var location = await Send(new GetLocationByRecordNumberQuery(recordNumber));

        Assert.Equal("1450 Willow", location!.StreetLine);
    }

    private async Task<Guid> SeedPicklistItemAsync(string type, string value)
    {
        var item = new PicklistItem(JurisdictionId, AgencyId, type, value, value, 1);
        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }
}
