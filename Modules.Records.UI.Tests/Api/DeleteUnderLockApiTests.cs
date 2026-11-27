using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 7 (found by the citations session): a record its own lock holder deletes leaves the lock with the delete.
/// Before, the lock stayed on the deleted record: the holder's release was then a 404, and a restore brought the record
/// back still locked to them, so nobody else could edit it until the lock lapsed.
/// </summary>
public sealed class DeleteUnderLockApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Theory]
    [InlineData("incidents")]
    [InlineData("arrests")]
    [InlineData("citations")]
    [InlineData("names")]
    [InlineData("locations")]
    [InlineData("narratives")]
    [InlineData("property")]
    public async Task ARecordDeletedUnderItsHoldersLock_IsRestoredUnlocked(string area)
    {
        var agency = Guid.NewGuid();
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = area switch
        {
            "incidents" => await CreateIncidentAsync(holder),
            "arrests" => await CreateArrestAsync(holder),
            "citations" => await CreateCitationAsync(holder),
            "names" => await CreatePersonAsync(holder),
            "locations" => await CreateLocationAsync(holder),
            "property" => await CreatePropertyItemAsync(holder),
            _ => await CreateNarrativeAsync(holder),
        };
        var path = $"/api/v1/{area}/{id}";
        var trailBefore = await host.LockAuditCountAsync(id);

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync(path)).StatusCode);

        var restored = await holder.PostAsync($"{path}/restore");
        Assert.True(restored.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, await restored.Content.ReadAsStringAsync());
        var read = await JsonAsync(await holder.GetAsync(path));
        Assert.False(read.GetProperty("isLocked").GetBoolean(), read.GetRawText());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("lockedByUserId").ValueKind);

        // Anyone may take it up again, and the lock trail has the acquire and the release the delete made.
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(trailBefore + 3, await host.LockAuditCountAsync(id));
    }

    private static async Task<Guid> CreateNarrativeAsync(ApiClient client)
    {
        var incidentId = await CreateIncidentAsync(client);
        var narrative = await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incidentId}/narratives", new { title = "Delete me", content = "Text" }),
            HttpStatusCode.Created);
        return narrative.GetProperty("id").GetGuid();
    }
}
