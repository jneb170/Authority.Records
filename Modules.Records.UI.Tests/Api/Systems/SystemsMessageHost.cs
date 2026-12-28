using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.UI.Api.Systems;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api.Systems;

/// <summary>
/// The real host as one that takes real traffic (roadmap 1G.0 PR 11): live traffic allowed, room for a test's calls, a message's
/// time to arrive a second, and an HTTPS port, so that the app redirects a page asked for over http://.
/// </summary>
public sealed class SystemsMessageHost : SystemsApiHost
{
    public const string Connections = "/api/v1/interfaces/connections";
    public const string CallsForService = "/api/v1/systems/messages/call-for-service";

    /// <summary>Small, and more than any other test's connection hands in.</summary>
    public const int MegabytesPerDay = 6;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Interfaces:LiveTraffic", "true");
        builder.UseSetting("Interfaces:Systems:RequestsPerMinute", "5000");
        builder.UseSetting("Interfaces:Systems:MessageTimeoutSeconds", "1");
        builder.UseSetting("Interfaces:Systems:MegabytesPerDay", MegabytesPerDay.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("https_port", "443");
    }

    /// <summary>Hands <paramref name="body"/> in as a system does, from an address no other call used.</summary>
    public Task<HttpResponseMessage> HandInAsync(string? key, HttpContent body, string? sourceId = null, string path = CallsForService) =>
        CallAsync(path, key, NextAddress(), HttpMethod.Post, request =>
        {
            request.Content = body;
            if (sourceId is not null)
                request.Headers.TryAddWithoutValidation("Idempotency-Key", sourceId);
        });

    public static HttpContent Json(string text) => Body(text, "application/json");

    public static HttpContent Body(string text, string contentType)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    public static async Task<string> KeyAsync(ApiClient admin, Guid connection, string mode) =>
        (await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/keys", new { mode }), HttpStatusCode.Created)).GetProperty("secret").GetString()!;

    public static async Task MoveAsync(ApiClient client, Guid connection, string act) =>
        await JsonAsync(await client.PostAsync($"{Connections}/{connection}/{act}", new { expectedVersion = await VersionAsync(client, connection) }));

    public static async Task<long> VersionAsync(ApiClient client, Guid connection) =>
        (await JsonAsync(await client.GetAsync($"{Connections}/{connection}"))).GetProperty("version").GetInt64();

    /// <summary>
    /// A connection to a dispatch system over HTTPS, in test, matched by "suggest matches" alone from the contract's own example.
    /// </summary>
    public async Task<Guid> DispatchAsync(ApiClient admin)
    {
        var id = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "cad-https", name = $"Dispatch {Guid.NewGuid():N}"[..20] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var sample = new HttpRequestMessage(HttpMethod.Put, $"{Connections}/{id}/samples/call-for-service/1")
        {
            Content = Json(SystemsContract.ExampleJson().ToJsonString()),
        };
        sample.Headers.Add("RequestVerificationToken", admin.AntiforgeryToken);
        Assert.True((await admin.Http.SendAsync(sample)).IsSuccessStatusCode);
        var suggested = (await JsonAsync(await admin.GetAsync($"{Connections}/{id}/samples/call-for-service/1"))).GetProperty("suggestions");

        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        var mapping = $"{Connections}/{id}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        static long Revision(JsonElement m) => m.GetProperty("version").GetProperty("revision").GetInt64();
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines",
            new { lines = suggested.EnumerateArray().Select(s => s.GetProperty("line")), expectedRevision = Revision(draft) }));
        await JsonAsync(await admin.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved) }));
        await AnswerAsync(admin, id, "call-type", "THEFT", "general");
        foreach (var (list, theirs) in new[] { ("agency-officer", "4471"), ("agency-unit", "214") })
            await JsonAsync(await admin.PutAsync($"{Connections}/{id}/crosswalks/{list}/entries", new { theirValue = theirs, disposition = "NotRecorded" }));
        await MoveAsync(admin, id, "start-testing");
        return id;
    }

    public static async Task AnswerAsync(ApiClient admin, Guid connection, string list, string theirs, string ours) => await JsonAsync(await admin.PutAsync(
        $"{Connections}/{connection}/crosswalks/{list}/entries", new { theirValue = theirs, disposition = "MapTo", ourValue = ours }));

    /// <summary>Records the agreement and puts the connection live, by a second administrator of the agency.</summary>
    public async Task GoLiveAsync(ApiClient admin, Guid agency, Guid connection)
    {
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/agreement", new
        {
            otherParty = "Example County Dispatch", otherPartyOri = "TX0000000", destinationKind = "ReceivesNothing", kindConfirmedBy = "Pat Records",
            signedOn = "2026-06-01", expectedVersion = await VersionAsync(admin, connection),
        }));
        using var second = await SignedInAsync(await CreateUserAsync(RoleNames.Admin, agency));
        await MoveAsync(second, connection, "activate");
    }

    /// <summary>The access rows, newest last, of what a key's requests did (the door's own rows aside).</summary>
    public async Task<List<AuditLogReadModel>> RequestRowsAsync(Guid agency)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Include(r => r.Subjects)
            .Where(r => r.AgencyId == agency && r.Source == AuditSources.Interface && r.RequestName != null && r.RequestName.StartsWith("Receive")
                        || r.AgencyId == agency && r.RequestName == "GetReceivedMessageStatusQuery")
            .OrderBy(r => r.OccurredOnUtc).ToListAsync();
    }
}
