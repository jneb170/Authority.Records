using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api.Systems;

/// <summary>
/// The real host with small limits on the systems routes and a client address a test chooses (the in-memory server gives a
/// request none), so each test counts its refused calls apart from the others'.
/// </summary>
public class SystemsApiHost : ApiTestHost
{
    public const int RefusedPerMinute = 6;
    public const int RequestsPerMinute = 12;

    internal const string AddressHeader = "X-Test-Client-Address";
    private int _addresses;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Interfaces:Systems:RefusedPerMinute", RefusedPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Interfaces:Systems:RequestsPerMinute", RequestsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, ClientAddress>());
    }

    /// <summary>An address no other call of this host has used. This machine's, since a practice connection's key works from nowhere else.</summary>
    public string NextAddress()
    {
        var next = Interlocked.Increment(ref _addresses);
        return $"127.1.{next / 250}.{next % 250 + 1}";
    }

    /// <summary>An address outside this machine, which a real system's key works from.</summary>
    public string NextOutsideAddress() => $"203.0.113.{Interlocked.Increment(ref _addresses) % 250 + 1}";

    /// <summary>A call as an outside system makes it: no cookie, no antiforgery token, and <paramref name="key"/> when it has one.</summary>
    public async Task<HttpResponseMessage> CallAsync(string path, string? key, string from, HttpMethod? method = null, Action<HttpRequestMessage>? change = null)
    {
        using var client = NewClient();
        return await CallAsync(client, path, key, from, method, change);
    }

    public static async Task<HttpResponseMessage> CallAsync(
        ApiClient client, string path, string? key, string from, HttpMethod? method = null, Action<HttpRequestMessage>? change = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        request.Headers.Add(AddressHeader, from);
        if (key is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
        change?.Invoke(request);
        return await client.Http.SendAsync(request);
    }

    /// <summary>An administrator of a new agency, signed in, with a loopback connection in test.</summary>
    public async Task<(ApiClient Admin, Guid Agency, Guid Connection)> WithConnectionAsync()
    {
        var agency = Guid.NewGuid();
        var admin = await SignedInAsync(await CreateUserAsync(RoleNames.Admin, agency));
        return (admin, agency, await ConnectionAsync(admin));
    }

    public static async Task<Guid> ConnectionAsync(ApiClient admin)
    {
        const string connections = "/api/v1/interfaces/connections";
        var created = await JsonAsync(await admin.PostAsync(connections, new { connectorKey = "loopback", name = $"Bench {Guid.NewGuid():N}"[..20] }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        await JsonAsync(await admin.PostAsync($"{connections}/{id}/start-testing", new { expectedVersion = created.GetProperty("version").GetInt64() }));
        return id;
    }

    /// <summary>Gives a request the client address its <see cref="AddressHeader"/> names.</summary>
    internal sealed class ClientAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, following) =>
            {
                if (IPAddress.TryParse(http.Request.Headers[AddressHeader], out var address))
                    http.Connection.RemoteIpAddress = address;
                await following(http);
            });
            next(app);
        };
    }
}
