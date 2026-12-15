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
    public async Task MapSettings_GiveEachJurisdictionItsOwnKey()
    {
        var withKey = Guid.NewGuid();
        await host.SetGoogleMapsApiKeyAsync(withKey, "browser-key-for-this-jurisdiction");
        using var inside = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: withKey));
        using var outside = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));

        Assert.Equal("browser-key-for-this-jurisdiction",
            (await JsonAsync(await inside.GetAsync("/api/v1/locations/map-settings"))).GetProperty("mapsApiKey").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null,
            (await JsonAsync(await outside.GetAsync("/api/v1/locations/map-settings"))).GetProperty("mapsApiKey").ValueKind);
    }

    [Fact]
    public async Task DisplayNames_NameOnlyTheJurisdictionsUsers()
    {
        var colleague = await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB);
        var outsider = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        // An account with no name: the Blazor lookup shows its e-mail address; this answer leaves it out.
        var nameless = await host.CreateUserAsync(RoleNames.Officer);
        await host.ClearUserNamesAsync(nameless.UserId);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var unknown = Guid.NewGuid();

        var names = await JsonAsync(await officer.GetAsync(
            $"/api/v1/users/display-names?ids={colleague.UserId}&ids={outsider.UserId}&ids={nameless.UserId}&ids={unknown}"));

        Assert.Equal(colleague.DisplayName, names.GetProperty(colleague.UserId.ToString()).GetString());
        Assert.False(names.TryGetProperty(outsider.UserId.ToString(), out _));
        Assert.False(names.TryGetProperty(nameless.UserId.ToString(), out _));
        Assert.False(names.TryGetProperty(unknown.ToString(), out _));
        Assert.DoesNotContain("@", names.GetRawText());
    }

    [Fact]
    public async Task DisplayNames_NeedRecordsRead()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Analyst,
            RolePermissions.For(RoleNames.Analyst).Where(p => p != Permissions.RecordsRead).ToArray());
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));

        var problem = await Problem.ReadAsync(
            await analyst.GetAsync($"/api/v1/users/display-names?ids={Guid.NewGuid()}"), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(problem));
    }

    [Fact]
    public async Task ALockHeldByANamelessUser_NamesNoOne_AndNeverTheirEmail()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        await host.ClearUserNamesAsync(holderAccount.UserId);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var id = await CreateLocationAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);

        var problem = await Problem.ReadAsync(await other.PostAsync($"/api/v1/locations/{id}/lock"), HttpStatusCode.Conflict);

        Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.DoesNotContain("@", problem.GetRawText());
    }

    [Fact]
    public async Task ALockTakenByANamelessUser_IsReportedWithoutTheirEmail()
    {
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        await host.ClearUserNamesAsync(supervisorAccount.UserId);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var id = await CreateLocationAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"/api/v1/locations/{id}/lock/take-over", new { reason = "Records review" })).StatusCode);

        var problem = await Problem.ReadAsync(await holder.PostAsync($"/api/v1/locations/{id}/lock/renew"), HttpStatusCode.Conflict);

        Assert.Equal(supervisorAccount.UserId, problem.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.DoesNotContain("@", problem.GetRawText());
    }

    [Fact]
    public async Task DisplayNames_AskForAtMostAHundredAtATime()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var query = string.Join("&", Enumerable.Range(0, 101).Select(_ => $"ids={Guid.NewGuid()}"));

        var problem = await Problem.ReadAsync(await officer.GetAsync($"/api/v1/users/display-names?{query}"), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("UserIds", out _), problem.GetRawText());

        // Repeats and empty ids are not counted: a page of 200 rows may send each row's creator as it is.
        var account = await host.CreateUserAsync(RoleNames.Officer);
        var repeated = string.Join("&", Enumerable.Repeat($"ids={account.UserId}", 150).Append($"ids={Guid.Empty}"));
        var names = await JsonAsync(await officer.GetAsync($"/api/v1/users/display-names?{repeated}"));
        Assert.Equal(account.DisplayName, names.GetProperty(account.UserId.ToString()).GetString());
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
        var save = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/names/{id}",
            new { nameType = "Person", lastOrBusinessName = "Kim", dateOfBirth = tomorrowAndThen }), HttpStatusCode.BadRequest);
        Assert.Equal("Date of birth cannot be in the future.", save.GetProperty("errors").GetProperty("DateOfBirth")[0].GetString());
    }
}
