using System.Net;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// What every React screen reads beside its records (roadmap 1.25): the location map's settings, the names of the users
/// a record names, and the rules the Names pages' inputs used to hold alone (a date of birth not in the future).
/// </summary>
public sealed class ScreenSupportApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task MapSettings_HaveTheAgencysStartPoint_OrTheDefault_AndNeedLocationRead()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        var defaults = await JsonAsync(await officer.GetAsync("/api/v1/locations/map-settings"));
        Assert.Equal(39.8283, defaults.GetProperty("startLatitude").GetDouble());
        Assert.Equal(-98.5795, defaults.GetProperty("startLongitude").GetDouble());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, defaults.GetProperty("mapsApiKey").ValueKind);

        await host.SetAgencySettingAsync(agency, "MapStartCoordinates", "33.0200,-96.6990");
        var set = await JsonAsync(await officer.GetAsync("/api/v1/locations/map-settings"));
        Assert.Equal(33.02, set.GetProperty("startLatitude").GetDouble());
        Assert.Equal(-96.699, set.GetProperty("startLongitude").GetDouble());

        // Every role reads agency settings; the key goes only to those who may read locations, as on the pages.
        var noLocations = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noLocations, RoleNames.Analyst,
            RolePermissions.For(RoleNames.Analyst).Where(p => p != Permissions.LocationRead).ToArray());
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, noLocations));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await analyst.GetAsync("/api/v1/locations/map-settings"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task DisplayNames_NameOnlyTheJurisdictionsUsers()
    {
        var colleague = await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB);
        var outsider = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var unknown = Guid.NewGuid();

        var names = await JsonAsync(await officer.GetAsync(
            $"/api/v1/users/display-names?ids={colleague.UserId}&ids={outsider.UserId}&ids={unknown}"));

        Assert.Equal(colleague.DisplayName, names.GetProperty(colleague.UserId.ToString()).GetString());
        Assert.False(names.TryGetProperty(outsider.UserId.ToString(), out _));
        Assert.False(names.TryGetProperty(unknown.ToString(), out _));
        Assert.DoesNotContain("@", names.GetRawText()); // a name, never an e-mail address
    }

    [Fact]
    public async Task DisplayNames_AskForAtMostAHundredAtATime()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var query = string.Join("&", Enumerable.Range(0, 101).Select(_ => $"ids={Guid.NewGuid()}"));

        var problem = await Problem.ReadAsync(await officer.GetAsync($"/api/v1/users/display-names?{query}"), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("UserIds", out _), problem.GetRawText());
    }

    [Fact]
    public async Task ADateOfBirthInTheFuture_Is400_OnCreateAndSave()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var tomorrowAndThen = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd");

        var create = await Problem.ReadAsync(await officer.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = $"Future{Guid.NewGuid():N}", firstName = "Kim", dateOfBirth = tomorrowAndThen }),
            HttpStatusCode.BadRequest);
        Assert.Equal("Date of birth cannot be in the future.", create.GetProperty("errors").GetProperty("DateOfBirth")[0].GetString());

        var id = await CreatePersonAsync(officer);
        var save = await Problem.ReadAsync(await officer.PutAsync($"/api/v1/names/{id}",
            new { nameType = "Person", lastOrBusinessName = "Kim", dateOfBirth = tomorrowAndThen }), HttpStatusCode.BadRequest);
        Assert.Equal("Date of birth cannot be in the future.", save.GetProperty("errors").GetProperty("DateOfBirth")[0].GetString());
    }
}
