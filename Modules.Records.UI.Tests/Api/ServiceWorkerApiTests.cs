using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Endpoints;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The app's service worker and the files beside it (roadmap 3.10, PR 4; <see cref="ServiceWorkerEndpoints"/>), over a temporary web
/// root that stands in for the front end's build: nothing of the trial is there unless the host turned it on, and a device that has a
/// worker loses it when the switch goes off.
/// </summary>
public abstract class ServiceWorkerHost : ApiTestHost
{
    public const string BuiltWorker = "// the build's worker";
    private readonly string _webRoot = Directory.CreateTempSubdirectory("authority-webroot-").FullName;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        var offline = Path.Combine(_webRoot, "app", "offline");
        Directory.CreateDirectory(offline);
        File.WriteAllText(Path.Combine(_webRoot, "app", "index.html"), "<!doctype html><title>app shell</title>");
        // The compressed and the fingerprinted ones are the published app's (MapStaticAssets). Here ordinary files stand in for them.
        foreach (var name in new[] { "worker.js", "worker.js.gz", "worker.fh2nrk5hf5.js" })
            File.WriteAllText(Path.Combine(offline, name), BuiltWorker);
        File.WriteAllText(Path.Combine(offline, "manifest.webmanifest"), """{ "name": "the app" }""");
        builder.UseWebRoot(_webRoot);
        builder.UseSetting(HealthEndpoints.RevisionConfigKey, "abc1234");
    }
}

/// <summary>As every host is unless its owner says otherwise: no setting at all.</summary>
public sealed class ServiceWorkerSwitchedOffTests(ServiceWorkerSwitchedOffTests.Host host) : IClassFixture<ServiceWorkerSwitchedOffTests.Host>
{
    public sealed class Host : ServiceWorkerHost;

    [Fact]
    public async Task TheWorker_IsTheOneThatRemovesItself()
    {
        using var client = host.NewClient();

        var response = await client.GetAsync("/app/sw.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        var script = await response.Content.ReadAsStringAsync();
        Assert.Contains("registration.unregister()", script);
        Assert.DoesNotContain("addEventListener('fetch'", script);
        Assert.DoesNotContain(ServiceWorkerHost.BuiltWorker, script);
    }

    [Theory]
    [InlineData("/app/offline/trial.json")]
    [InlineData("/app/offline/manifest.webmanifest")]
    [InlineData("/app/offline/worker.js")]
    [InlineData("/app/offline/worker.js.gz")]
    [InlineData("/app/offline/worker.fh2nrk5hf5.js")]
    [InlineData("/APP/Offline/Manifest.webmanifest")]
    [InlineData("/app//offline/manifest.webmanifest")]
    [InlineData("/app///offline//worker.js")]
    public async Task NothingElseOfTheTrial_IsThere(string path)
    {
        using var client = host.NewClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("abc1234", body);
        Assert.DoesNotContain("the app", body);
        Assert.DoesNotContain(ServiceWorkerHost.BuiltWorker, body);
    }

    /// <summary>
    /// The browser asks for its worker by itself, with whatever session it has. A redirect to an account page would be refused as a
    /// worker, and the old one would stay.
    /// </summary>
    [Fact]
    public async Task ALockedSession_StillGetsTheWorker()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var session = Assert.Single(await host.SessionsOfAsync(officer.UserId));
        await host.IdleAsync(session.Id, TimeSpan.FromHours(1));

        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/app/incidents")).StatusCode);
        var response = await client.GetAsync("/app/sw.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("registration.unregister()", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheWorker_IsReadOnly()
    {
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/app/sw.js");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }
}

public sealed class ServiceWorkerSwitchedOnTests(ServiceWorkerSwitchedOnTests.Host host) : IClassFixture<ServiceWorkerSwitchedOnTests.Host>
{
    public sealed class Host : ServiceWorkerHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting($"{OfflineOptions.SectionName}:{nameof(OfflineOptions.Trial)}", "true");
        }
    }

    [Fact]
    public async Task TheWorker_IsTheBuilds_AskedForAgainEachTime()
    {
        using var client = host.NewClient();

        var response = await client.GetAsync("/app/sw.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        Assert.Equal(ServiceWorkerHost.BuiltWorker, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Under another name it would have an ordinary file's caching, up to a year.
    /// </summary>
    [Theory]
    [InlineData("/app/offline/worker.js")]
    [InlineData("/app/offline/worker.js/")]
    [InlineData("/app//offline/worker.js")]
    [InlineData("/app/offline/worker.js.gz")]
    [InlineData("/app/offline/worker.fh2nrk5hf5.js")]
    public async Task TheWorker_HasNoOtherName(string path)
    {
        using var client = host.NewClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(ServiceWorkerHost.BuiltWorker, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Asked by anybody, signed in or not, so it says which build runs, as <c>/health</c> does, and nothing else.</summary>
    [Fact]
    public async Task TheTrial_SaysThatItIsOn_AndTheBuild_AndNothingElse()
    {
        using var client = host.NewClient();

        var response = await client.GetAsync("/app/offline/trial.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(["revision"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal("abc1234", body.GetProperty("revision").GetString());
    }

    [Fact]
    public async Task TheManifest_IsServed_AsOne()
    {
        using var client = host.NewClient();

        var response = await client.GetAsync("/app/offline/manifest.webmanifest");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>The app's page stays out of the browser's own cache: what the worker keeps is the only copy, and goes with it.</summary>
    [Theory]
    [InlineData("/app/")]
    [InlineData("/app/index.html")]
    [InlineData("/app/offline-trial")]
    public async Task TheAppsPage_IsStillNeverCached(string path)
    {
        using var client = host.NewClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }
}
