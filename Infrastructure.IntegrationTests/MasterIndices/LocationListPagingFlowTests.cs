using FluentValidation;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The paged Locations list query (issue #130) through the real pipeline on SQLite. Before this,
/// the list loaded every location and its search silently stopped at 100 rows.
/// </summary>
public sealed class LocationListPagingFlowTests : MasterIndexHarness
{
    private async Task<Guid> AddLocationAsync(string number, string street, string city, string? zip = null, string? place = null)
    {
        var location = new LocationFactory().Create(JurisdictionId, street, city, streetNumber: number, zip: zip, commonPlaceName: place);
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    [Fact]
    public async Task LocationsPage_ReturnsThePageAndTheTotal_AndEveryLocationOnce()
    {
        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
            created.Add(await AddLocationAsync($"{100 + i}", "Congress Ave", "Austin"));

        var first = await Send(new GetLocationsPageQuery(PageNumber: 1, PageSize: 2));
        Assert.Equal(5, first.TotalCount);
        Assert.Equal(2, first.Items.Count);

        var all = first.Items.ToList();
        for (var page = 2; page <= first.TotalPages; page++)
            all.AddRange((await Send(new GetLocationsPageQuery(PageNumber: page, PageSize: 2))).Items);

        Assert.Equal(created.OrderBy(x => x), all.Select(l => l.Id).OrderBy(x => x));
        Assert.Equal(all.Select(l => l.RecordNumber).OrderByDescending(x => x), all.Select(l => l.RecordNumber));
    }

    [Fact]
    public async Task LocationsPage_FiltersIgnoringCase_AndSortsByCity()
    {
        await AddLocationAsync("100", "Main St", "Waco", zip: "76701");
        await AddLocationAsync("200", "Main St", "Austin", zip: "78701", place: "City Hall");
        await AddLocationAsync("300", "Lamar Blvd", "Austin", zip: "78704");

        var main = await Send(new GetLocationsPageQuery(AddressContains: "MAIN", SortField: LocationListSortFields.City, SortDescending: false));
        Assert.Equal(["Austin", "Waco"], main.Items.Select(l => l.City));

        var withNumber = await Send(new GetLocationsPageQuery(AddressContains: "200 main"));
        Assert.Equal("200", withNumber.Items.Single().StreetNumber);

        var austin = await Send(new GetLocationsPageQuery(City: "austin", Zip: "787"));
        Assert.Equal(2, austin.TotalCount);

        var hall = await Send(new GetLocationsPageQuery(CommonPlaceName: "city hall"));
        Assert.Equal("200", hall.Items.Single().StreetNumber);
    }

    [Fact]
    public async Task LocationsPage_RejectsAnUnknownSortColumn() =>
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetLocationsPageQuery(SortField: "coordinates")));
}
