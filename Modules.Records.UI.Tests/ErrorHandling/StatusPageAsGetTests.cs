using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Middleware;

namespace Modules.Records.UI.Tests.ErrorHandling;

/// <summary>
/// A form posted to an address with no endpoint was re-executed as a POST to the not-found page, a
/// component endpoint that checks for an antiforgery token, so the visitor got a 400 instead of the 404
/// page. The re-executed status page is now rendered as a GET. The same middleware order as Program.cs,
/// with a stand-in for the not-found page that says which method it saw. Checked in the running app as
/// well: a form POST and an empty POST to an unknown address both answer 404 with the not-found page.
/// </summary>
public sealed class StatusPageAsGetTests : IAsyncLifetime
{
    private WebApplication _app = default!;
    private HttpClient _client = default!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAntiforgery();

        _app = builder.Build();
        _app.UseStatusCodePagesWithReExecute("/Error/{0}", createScopeForStatusCodePages: true);
        _app.UseMiddleware<StatusPageAsGetMiddleware>();
        _app.UseAntiforgery();
        _app.MapMethods("/Error/404", [HttpMethods.Get, HttpMethods.Post],
                (HttpContext context) => Results.Text($"not found, seen as {context.Request.Method}"))
            .WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
        _app.MapPost("/form", (HttpContext context) => Results.Text($"posted as {context.Request.Method}"))
            .DisableAntiforgery();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task AFormPostedToAnUnknownAddress_GetsTheNotFoundPage()
    {
        var response = await _client.PostAsync("/no-such-page", new FormUrlEncodedContent([new("a", "1")]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not found, seen as GET", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task APostWithoutAForm_GetsTheNotFoundPage()
    {
        var response = await _client.PostAsync("/no-such-page", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not found, seen as GET", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnOrdinaryPost_KeepsItsMethod()
    {
        var response = await _client.PostAsync("/form", new FormUrlEncodedContent([new("a", "1")]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("posted as POST", await response.Content.ReadAsStringAsync());
    }
}
