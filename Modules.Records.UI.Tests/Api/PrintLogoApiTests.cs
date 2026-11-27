using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency's print logo through the HTTP API (roadmap 1.26, from 1.7), over the real host: setting, reading,
/// replacing and removing it, who may, and the refusals.
/// </summary>
public sealed class PrintLogoApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/configuration/print-logo";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 5, 6, 7, 8];

    private static ByteArrayContent Image(byte[] bytes, string contentType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }

    [Fact]
    public async Task AnAdmin_SetsReadsReplacesAndRemovesTheLogo()
    {
        // Agency A, whose audit rows the host's check reads.
        var account = await host.CreateUserAsync(RoleNames.Admin, ApiTestHost.AgencyA);
        using var admin = await host.SignedInAsync(account);

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await admin.GetAsync(Route), HttpStatusCode.NotFound)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Put, Route, Image(Png, "image/png"))).StatusCode);
        var read = await admin.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("image/png", read.Content.Headers.ContentType?.MediaType);
        Assert.True(read.Headers.CacheControl?.NoStore);
        Assert.Equal(Png, await read.Content.ReadAsByteArrayAsync());

        // The bytes decide the stored type, and a new file replaces the old one.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Put, Route, Image(Jpeg, "image/jpeg"))).StatusCode);
        read = await admin.GetAsync(Route);
        Assert.Equal("image/jpeg", read.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Jpeg, await read.Content.ReadAsByteArrayAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Route)).StatusCode);
        await Problem.ReadAsync(await admin.GetAsync(Route), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Route)).StatusCode); // nothing to remove: no error

        // Audited from the API as configuration changes (the request row is folded into them), and the image itself
        // is written into no row of the trail, in any form.
        var rows = await host.AuditRowsForAsync(account.UserId);
        var set = rows.Where(r => r.ActionType == "PrintLogoSet").ToList();
        Assert.Equal(2, set.Count);
        Assert.All(set, r => Assert.Equal(AuditSources.Api, r.Source));
        Assert.Contains(rows, r => r.ActionType == "PrintLogoRemoved" && r.Source == AuditSources.Api);
        foreach (var bytes in new[] { Png, Jpeg })
        {
            var forms = new[] { Convert.ToBase64String(bytes), string.Join(",", bytes), Convert.ToHexString(bytes) };
            Assert.All(rows, r => Assert.All(forms, form =>
                Assert.DoesNotContain(form, (r.Payload ?? "") + (r.Message ?? ""), StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public async Task TheLogo_IsTheCallersAgencys()
    {
        using var first = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NoContent, (await first.SendAsync(HttpMethod.Put, Route, Image(Png, "image/png"))).StatusCode);
        await Problem.ReadAsync(await second.GetAsync(Route), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnOfficer_ReadsTheLogo_ButCannotChangeIt()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Put, Route, Image(Png, "image/png"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync(Route)).StatusCode);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officer.SendAsync(HttpMethod.Put, Route, Image(Jpeg, "image/jpeg")), HttpStatusCode.Forbidden)));
        await Problem.ReadAsync(await officer.DeleteAsync(Route), HttpStatusCode.Forbidden);
        Assert.Equal(Png, await (await admin.GetAsync(Route)).Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Refusals_NameWhatIsWrong()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        // The bytes decide, not the declared type.
        var notAnImage = await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Put, Route, Image("GIF89a"u8.ToArray(), "image/png")), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(notAnImage));
        Assert.Contains("PNG or JPEG", notAnImage.GetProperty("errors").GetProperty("Content")[0].GetString());

        // Another Content-Type never reaches the route: routing answers 415 for what it does not accept, as for JSON routes.
        var json = await Problem.ReadAsync(await admin.PutAsync(Route, new { content = "x" }), HttpStatusCode.UnsupportedMediaType);
        Assert.Equal("unsupported-media-type", Problem.Code(json));

        var empty = await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Put, Route, Image([], "image/png")), HttpStatusCode.BadRequest);
        Assert.Contains("Choose an image file", empty.GetProperty("errors").GetProperty("Content")[0].GetString());

        var tooLarge = new byte[AgencyPrintLogo.MaxBytes + 1];
        Png.CopyTo(tooLarge, 0);
        var large = await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Put, Route, Image(tooLarge, "image/png")), HttpStatusCode.BadRequest);
        Assert.Contains("at most 256 KB", large.GetProperty("errors").GetProperty("Content")[0].GetString());

        // A body that cannot say its length, far over the limit, is cut off and refused the same way.
        var unknownLength = new UnknownLengthContent(tooLarge.Concat(new byte[AgencyPrintLogo.MaxBytes * 3]).ToArray(), "image/png");
        var cut = await Problem.ReadAsync(await admin.SendAsync(HttpMethod.Put, Route, unknownLength), HttpStatusCode.BadRequest);
        Assert.Contains("at most 256 KB", cut.GetProperty("errors").GetProperty("Content")[0].GetString());

        // Nothing was stored by any of them.
        await Problem.ReadAsync(await admin.GetAsync(Route), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnOfficersBadBody_IsRefusedAsForbidden_AndAudited()
    {
        // Agency A, whose audit rows the host's check reads. The permission is checked before the body is judged.
        var account = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        using var officer = await host.SignedInAsync(account);

        await Problem.ReadAsync(await officer.SendAsync(HttpMethod.Put, Route, Image("not an image"u8.ToArray(), "image/png")),
            HttpStatusCode.Forbidden);
        var denied = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.Outcome == AuditOutcomes.Denied);
        Assert.Equal("SetAgencyPrintLogoCommand", denied.RequestName);
        Assert.Equal(AuditSources.Api, denied.Source);
    }

    /// <summary>A body that cannot compute its length, so it reaches the server without a Content-Length.</summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthContent(byte[] bytes, string contentType)
        {
            _bytes = bytes;
            Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task ChangingTheLogo_NeedsTheAntiforgeryToken()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var put = await admin.SendAsync(HttpMethod.Put, Route, Image(Png, "image/png"), withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(put, HttpStatusCode.BadRequest)));
        var delete = await admin.SendAsync(HttpMethod.Delete, Route, null, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(delete, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public void ThePut_DeclaresTheLogosSizeLimit()
    {
        // Kestrel applies it before the endpoint runs; the test server does not, so the limit itself is checked.
        var put = Assert.Single(host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            e => e.RoutePattern.RawText == Route && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("PUT") == true);
        Assert.Equal(AgencyPrintLogo.MaxBytes, put.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
    }
}
