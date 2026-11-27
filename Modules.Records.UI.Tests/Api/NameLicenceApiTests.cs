using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 12b (slice E): the licence barcode read and adding the card's address to a name, over HTTP. The scan
/// travels in a POST body, never a URL or the audit trail; names and address come back in ordinary case, as the page
/// fills them in.
/// </summary>
public sealed class NameLicenceApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Lf = "\n";

    /// <summary>A version 10 Texas licence for an invented person, as a wedge scanner types it.</summary>
    private static string Scan(string number) =>
        "@" + Lf + "\u001e" + "\r" + "ANSI 636015100001DL00310240"
        + "DLDAQ" + number + Lf + "DCSSAMPLE" + Lf + "DACJOHN" + Lf + "DADQUINCY" + Lf
        + "DBB01311990" + Lf + "DBA04152030" + Lf + "DBD04152022" + Lf + "DBC1" + Lf + "DAYBRO" + Lf
        + "DAZBLK" + Lf + "DAU070 IN" + Lf + "DAG123 MAIN ST" + Lf + "DAIAUSTIN" + Lf + "DAJTX" + Lf
        + "DAK787011234  " + Lf + "DCGUSA" + Lf + "DDEN" + Lf + "DDFN" + Lf + "DDGN" + "\r";

    [Fact]
    public async Task AScan_IsReadInOrdinaryCase_MappedToTheAgencysPicklists_AndKeptOutOfTheAuditTrail()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var texas = await host.AddPicklistItemAsync(agency, PicklistTypes.State, "TX", "Texas");
        var number = $"{Random.Shared.Next(10_000_000, 99_999_999)}";

        var scan = await JsonAsync(await officer.PostAsync("/api/v1/names/licence-scan", new { payload = Scan(number) }));
        Assert.True(scan.GetProperty("success").GetBoolean(), scan.GetRawText());
        Assert.Equal(("Sample", "John", "Quincy"),
            (scan.GetProperty("lastName").GetString(), scan.GetProperty("firstName").GetString(), scan.GetProperty("middleName").GetString()));
        Assert.Equal(number, scan.GetProperty("driversLicenseNumber").GetString());
        Assert.Equal(texas, scan.GetProperty("driversLicenseStateId").GetGuid());
        var address = scan.GetProperty("address");
        Assert.Equal(("123 Main St", "Austin"), (address.GetProperty("street1").GetString(), address.GetProperty("city").GetString()));
        Assert.Equal(texas, address.GetProperty("stateId").GetGuid());

        // Nothing of the scan reaches the audit trail.
        Assert.DoesNotContain((await host.AuditRowsForAsync(account.UserId)), r => r.Payload.Contains(number) || r.Message.Contains(number));

        // What cannot be read is said, not thrown.
        var unreadable = await JsonAsync(await officer.PostAsync("/api/v1/names/licence-scan", new { payload = "not a barcode" }));
        Assert.False(unreadable.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(unreadable.GetProperty("error").GetString()));
        // There is no GET to put a scan in a URL.
        Assert.False((await officer.GetAsync("/api/v1/names/licence-scan")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task TheCardsAddress_IsAddedToTheName_InOrdinaryCase_WithTheAgencysState()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var texas = await host.AddPicklistItemAsync(agency, PicklistTypes.State, "TX", "Texas");
        var someoneElses = await host.AddPicklistItemAsync(Guid.NewGuid(), PicklistTypes.State, "OK", "Oklahoma");
        var nameId = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{nameId}/licence-address";
        var street = $"{Random.Shared.Next(100, 9999)} ELM ST";
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await officer.PostAsync(path, new { street1 = street, city = "AUSTIN", stateId = someoneElses }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Contains("state", refused.GetProperty("detail").GetString());

        var added = await JsonAsync(await officer.PostAsync(path, new { street1 = street, city = "AUSTIN", stateId = texas, postalCode = "78701", asOf = "2022-04-15" }));
        Assert.True(added.GetProperty("locationCreated").GetBoolean());
        var row = Assert.Single(added.GetProperty("profile").GetProperty("addresses").EnumerateArray());
        Assert.Equal(added.GetProperty("addressId").GetGuid(), row.GetProperty("id").GetGuid());
        Assert.Equal(new DateTime(2022, 4, 15), row.GetProperty("fromDate").GetDateTime());
        Assert.Contains("Austin", row.GetProperty("addressText").GetString());
        Assert.DoesNotContain("AUSTIN", row.GetProperty("addressText").GetString());

        // The same card again finds the location it made.
        var again = await JsonAsync(await officer.PostAsync(path, new { street1 = street, city = "Austin", stateId = texas, postalCode = "78701" }));
        Assert.False(again.GetProperty("locationCreated").GetBoolean());
        Assert.Equal(added.GetProperty("locationRecordNumber").GetInt64(), again.GetProperty("locationRecordNumber").GetInt64());

        // Only a card's capitals are cased: what someone typed in mixed case is kept as typed.
        var typed = await JsonAsync(await officer.PostAsync(path, new { street1 = $"{Random.Shared.Next(100, 9999)} Elm St", city = "DeSoto", stateId = texas }));
        var typedRow = Assert.Single(typed.GetProperty("profile").GetProperty("addresses").EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == typed.GetProperty("addressId").GetGuid());
        Assert.Contains("DeSoto", typedRow.GetProperty("addressText").GetString());
    }

    /// <summary>
    /// The card's address is found in the location index, or added to it (1.25 PR 12b review): a role without
    /// location.read and location.write is refused before anything is looked up, for any name, and nothing is added.
    /// </summary>
    [Fact]
    public async Task TheCardsAddress_NeedsTheLocationsPermissions()
    {
        var agency = Guid.NewGuid();
        const string withoutWrite = RoleNames.Analyst;
        const string withoutRead = RoleNames.Command;
        await host.SetAgencyRolePermissionsAsync(agency, withoutWrite,
            [Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.NameRead, Permissions.NameWrite, Permissions.LocationRead]);
        await host.SetAgencyRolePermissionsAsync(agency, withoutRead,
            [Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.NameRead, Permissions.NameWrite, Permissions.LocationWrite]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);

        foreach (var role in new[] { withoutWrite, withoutRead })
        {
            using var clerk = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            foreach (var target in new[] { nameId, Guid.NewGuid() })
            {
                var refused = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/names/{target}/licence-address",
                    new { street1 = "123 MAIN ST", city = "AUSTIN" }), HttpStatusCode.Forbidden);
                Assert.Contains(Permissions.LocationWrite, refused.GetProperty("detail").GetString());
            }
        }

        var profile = await JsonAsync(await officer.GetAsync($"/api/v1/names/{nameId}/profile"));
        Assert.Empty(profile.GetProperty("addresses").EnumerateArray());
    }

    [Fact]
    public async Task TheLicenceRoutes_NeedNameWrite_AndTheAntiforgeryToken()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameRead]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
        var nameId = await CreatePersonAsync(officer);

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/v1/names/licence-scan", new { payload = Scan("12345678") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/names/{nameId}/licence-address",
            new { street1 = "1 Main St", city = "Austin" })).StatusCode);
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{Guid.NewGuid()}/licence-address", new { street1 = "1 Main St", city = "Austin" }),
            HttpStatusCode.NotFound);

        officer.AntiforgeryToken = null;
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/names/licence-scan", new { payload = Scan("12345678") }), HttpStatusCode.BadRequest)));
        Assert.DoesNotContain("12345678", new Modules.Records.UI.Api.LicenceScanRequest(Scan("12345678")).ToString());
    }
}
