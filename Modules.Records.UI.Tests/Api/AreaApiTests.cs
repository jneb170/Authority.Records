using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Geofile;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An agency's area layers over HTTP (roadmap 1.12 PR 5a): a boundary file loaded, put in force and read back, who may do what, whose the
/// layers are, and the refusals with their codes.
/// </summary>
public sealed class AreaApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/area-layers";

    private const string Shape = """{"type":"Polygon","coordinates":[[[-96.8,33],[-96.7,33],[-96.7,33.1],[-96.8,33.1],[-96.8,33]]]}""";

    private static string Beats(params string[] features) => "{\"type\":\"FeatureCollection\",\"features\":[" + string.Join(',', features) + "]}";

    private static string Beat(string code, string geometry = Shape) =>
        "{\"type\":\"Feature\",\"properties\":{\"BEAT\":\"" + code + "\"},\"geometry\":" + geometry + "}";

    private static MultipartFormDataContent Form(
        byte[] file, string? effectiveOn = "2026-01-01", string? format = "GeoJson", string? codeProperty = "BEAT", string fileName = "beats.geojson", string part = "file")
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(file), part, fileName } };
        foreach (var (name, value) in new[] { ("effectiveOn", effectiveOn), ("format", format), ("codeProperty", codeProperty) })
            if (value is not null)
                form.Add(new StringContent(value), name);
        return form;
    }

    private static MultipartFormDataContent Form(string file, string? effectiveOn = "2026-01-01") => Form(Encoding.UTF8.GetBytes(file), effectiveOn);

    private static object Rederive(string? fromDate = "2026-01-01", string? toDate = "2099-12-31", string? reason = "Two beats were swapped.") => new { fromDate, toDate, reason };

    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();

    private async Task<ApiClient> AsAsync(string role, Guid? agencyId = null, bool demoVisitor = false) =>
        await host.SignedInAsync(await host.CreateUserAsync(role, agencyId: agencyId ?? ApiTestHost.AgencyA, demoVisitor: demoVisitor));

    private static async Task<JsonElement> LayerAsync(ApiClient admin, string? name = null) => await JsonAsync(
        await admin.PostAsync(Route, new { kind = "Beat", name = name ?? $"Beats {Guid.NewGuid():N}" }), HttpStatusCode.Created);

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await Problem.ReadAsync(response, status);
        Assert.Equal(code, Problem.Code(problem));
        return problem;
    }

    [Fact]
    public async Task A_boundary_file_is_loaded_put_in_force_and_read_and_the_draft_beside_it_deleted()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = await LayerAsync(admin);
        var versions = $"{Route}/{Id(layer)}/versions";

        var import = await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat("102"), Beat("101"), Beat("103", "null")))));
        var draft = import.GetProperty("version");
        Assert.Equal(("Draft", "2026-01-01", 2, 1), (draft.GetProperty("status").GetString(), draft.GetProperty("effectiveOn").GetString(), draft.GetProperty("areaCount").GetInt32(), draft.GetProperty("refusedCount").GetInt32()));
        var refused = Assert.Single(import.GetProperty("refused").EnumerateArray());
        Assert.Equal((3, "It has no shape."), (refused.GetProperty("number").GetInt32(), refused.GetProperty("message").GetString()));

        // With no body: nothing to replace.
        var active = await JsonAsync(await admin.PostAsync($"{versions}/{Id(draft)}/activate"));
        Assert.Equal(("Active", true), (active.GetProperty("status").GetString(), active.GetProperty("inForceToday").GetBoolean()));

        using var officer = await AsAsync(RoleNames.Officer);
        var listed = (await JsonAsync(await officer.GetAsync(Route))).EnumerateArray().Single(l => Id(l) == Id(layer));
        Assert.Equal(Id(draft), listed.GetProperty("inForceVersionId").GetGuid());
        var areas = (await JsonAsync(await officer.GetAsync($"{versions}/{Id(draft)}/areas"))).EnumerateArray().ToList();
        Assert.Equal(["101", "102"], areas.Select(a => a.GetProperty("code").GetString()));
        Assert.Equal(JsonValueKind.Null, areas[0].GetProperty("geometry").ValueKind);
        var shape = (await JsonAsync(await officer.GetAsync($"{versions}/{Id(draft)}/areas?geometry=true")))[0].GetProperty("geometry");
        Assert.Equal("""{"type":"MultiPolygon","coordinates":[[[[-96.8,33],[-96.7,33],[-96.7,33.1],[-96.8,33.1],[-96.8,33]]]]}""", shape.GetRawText());

        var second = (await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat("101")))))).GetProperty("version");
        await RefusedAsync(await admin.PostAsync($"{versions}/{Id(second)}/activate", new { }), HttpStatusCode.Conflict, "area.version-date-taken");
        await JsonAsync(await admin.PostAsync($"{versions}/{Id(second)}/activate", new { replacesVersionId = Id(draft) }));
        await RefusedAsync(await admin.DeleteAsync($"{versions}/{Id(second)}"), HttpStatusCode.Conflict, "area.version-not-draft");
        await RefusedAsync(await admin.PostAsync($"{versions}/{Id(second)}/activate"), HttpStatusCode.Conflict, "area.version-not-draft");
        var third = (await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat("101")), "2026-06-01")))).GetProperty("version");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{versions}/{Id(third)}")).StatusCode);
        Assert.Equal([Id(second), Id(draft)], (await JsonAsync(await officer.GetAsync(versions))).EnumerateArray().Select(Id));
    }

    [Fact]
    public async Task A_layer_is_changed_from_the_version_read_and_a_name_is_given_once()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var (one, other) = (await LayerAsync(admin), await LayerAsync(admin));
        object Change(string name, long? version, bool? usable = true) => usable is null
            ? new { kind = "Zone", name, version }
            : new { kind = "Zone", name, parentLayerId = Id(other), usableInPublicOutputs = usable, version };
        var (url, read, name) = ($"{Route}/{Id(one)}", one.GetProperty("version").GetInt64(), $"Zones {Guid.NewGuid():N}");

        var changed = await JsonAsync(await admin.PutAsync(url, Change(name, read)));
        Assert.Equal(("Zone", name, Id(other), true), (changed.GetProperty("kind").GetString(), changed.GetProperty("name").GetString(), changed.GetProperty("parentLayerId").GetGuid(), changed.GetProperty("usableInPublicOutputs").GetBoolean()));
        await RefusedAsync(await admin.PutAsync(url, Change("Later", read)), HttpStatusCode.Conflict, "concurrency");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync(url, Change("Unsaid", null))).StatusCode);
        // Whether it may be published by is said each time: left out, it would be switched off unsaid.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync(url, Change("Unsaid", changed.GetProperty("version").GetInt64(), null))).StatusCode);
        await RefusedAsync(await admin.PostAsync(Route, new { kind = "Beat", name }), HttpStatusCode.UnprocessableEntity, "area-layer.name-taken");
        await RefusedAsync(await admin.PostAsync(Route, new { kind = "Patrol", name = "Kind" }), HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task Reading_takes_location_read_and_every_change_admin_geofile()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = await LayerAsync(admin);
        var url = $"{Route}/{Id(layer)}";
        var version = Id((await JsonAsync(await admin.PostAsync($"{url}/versions", Form(Beats(Beat("101")))))).GetProperty("version"));

        // Command and Records supervise much, and hold no geofile either.
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Command, RoleNames.Records })
        {
            using var reader = await AsAsync(role);
            foreach (var get in new[] { Route, $"{url}/versions", $"{url}/versions/{version}/areas" })
                Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(get)).StatusCode);
            foreach (var response in new[]
                     {
                         await reader.PostAsync(Route, new { kind = "Beat", name = "Mine" }),
                         await reader.PutAsync(url, new { kind = "Beat", name = "Mine", usableInPublicOutputs = true, version = 1 }),
                         await reader.PostAsync($"{url}/versions", Form(Beats(Beat("101")))),
                         await reader.PostAsync($"{url}/versions/{version}/activate"),
                         await reader.DeleteAsync($"{url}/versions/{version}"),
                         await reader.PostAsync($"{url}/rederive", Rederive()),
                     })
                await RefusedAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }
    }

    [Fact]
    public async Task Another_agencys_layer_is_a_404_on_every_route()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var url = $"{Route}/{Id(await LayerAsync(admin))}";
        var version = Id((await JsonAsync(await admin.PostAsync($"{url}/versions", Form(Beats(Beat("101")))))).GetProperty("version"));
        using var other = await AsAsync(RoleNames.Admin, ApiTestHost.AgencyB);

        foreach (var response in new[]
                 {
                     await other.GetAsync($"{url}/versions"),
                     await other.GetAsync($"{url}/versions/{version}/areas"),
                     await other.PutAsync(url, new { kind = "Beat", name = "Mine", usableInPublicOutputs = true, version = 1 }),
                     await other.PostAsync($"{url}/versions", Form(Beats(Beat("101")))),
                     await other.PostAsync($"{url}/versions/{version}/activate"),
                     await other.DeleteAsync($"{url}/versions/{version}"),
                     await other.PostAsync($"{url}/rederive", Rederive()),
                 })
            await RefusedAsync(response, HttpStatusCode.NotFound, "not-found");
        Assert.DoesNotContain((await JsonAsync(await other.GetAsync(Route))).EnumerateArray(), l => url.EndsWith(Id(l).ToString(), StringComparison.Ordinal));
    }

    /// <summary>Roadmap 1.12 PR 5b: a location is the jurisdiction's, its areas each agency's own.</summary>
    [Fact]
    public async Task A_locations_areas_are_the_callers_agencys_and_a_location_that_is_not_there_is_a_404()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = Id(await LayerAsync(admin));
        var versions = $"{Route}/{layer}/versions";
        var draft = Id((await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat("101")))))).GetProperty("version"));
        var made = await JsonAsync(await admin.PostAsync("/api/v1/locations", new
        {
            streetAddress = "Main St", city = "Plano", streetNumber = "100", kind = "Address", latitude = 33.05, longitude = -96.75, coordinateSource = "Gps",
        }), HttpStatusCode.Created);
        var url = $"/api/v1/locations/{Id(made)}/areas";

        Assert.DoesNotContain((await JsonAsync(await admin.GetAsync(url))).EnumerateArray(), OfLayer);
        await JsonAsync(await admin.PostAsync($"{versions}/{draft}/activate"));

        // At once, whether or not the background job has come round.
        using var officer = await AsAsync(RoleNames.Officer);
        var area = Assert.Single((await JsonAsync(await officer.GetAsync(url))).EnumerateArray(), OfLayer);
        Assert.Equal(("Beat", "2026-01-01", "Polygon", false, "101", "101"), (area.GetProperty("layerKind").GetString(), area.GetProperty("effectiveOn").GetString(),
            area.GetProperty("method").GetString(), area.GetProperty("addressMatched").GetBoolean(), area.GetProperty("areaCode").GetString(), area.GetProperty("areaName").GetString()));

        // And stored by the job's own pass over the host's services, which finds the jurisdiction by itself and works in its scope.
        await ActivatorUtilities.CreateInstance<AreaWorker>(host.Services).RunOnceAsync(CancellationToken.None);
        using (var scope = host.Services.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().LocationAreaAssignments.IgnoreQueryFilters().SingleAsync(a => a.LayerId == layer && a.LocationId == Id(made));
            Assert.Equal((ApiTestHost.JurisdictionId, ApiTestHost.AgencyA, "Polygon", "101"), (stored.JurisdictionId, stored.AgencyId, stored.Method, stored.AreaCode));
        }

        using var other = await AsAsync(RoleNames.Admin, ApiTestHost.AgencyB);
        Assert.DoesNotContain((await JsonAsync(await other.GetAsync(url))).EnumerateArray(), OfLayer);
        await RefusedAsync(await officer.GetAsync($"/api/v1/locations/{Guid.NewGuid()}/areas"), HttpStatusCode.NotFound, "not-found");
        using var nobody = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(url)).StatusCode);

        bool OfLayer(JsonElement a) => a.GetProperty("layerId").GetGuid() == layer;
    }

    /// <summary>Roadmap 1.12 PR 6a: a report's areas stand when the boundaries change, until an administrator has them worked out again.</summary>
    [Fact]
    public async Task A_reports_areas_are_on_its_view_and_change_with_the_boundaries_only_when_asked()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = Id(await LayerAsync(admin));
        var (versions, rederive) = ($"{Route}/{layer}/versions", $"{Route}/{layer}/rederive");
        await RefusedAsync(await admin.PostAsync(rederive, Rederive()), HttpStatusCode.UnprocessableEntity, "area.rederive-none-in-force");
        await ActivateAsync("101", "2026-01-01", 0);
        var place = Id(await JsonAsync(await admin.PostAsync("/api/v1/locations", new
        {
            streetAddress = "Main St", city = "Plano", streetNumber = "100", kind = "Address", latitude = 33.05, longitude = -96.75, coordinateSource = "Gps",
        }), HttpStatusCode.Created));
        var made = await JsonAsync(await admin.PostAsync("/api/v1/citations", new
        {
            description = "Speeding", issueDate = "2026-07-14T22:40:00", locationId = place,
        }), HttpStatusCode.Created);

        using var officer = await AsAsync(RoleNames.Officer);
        var area = await AreaAsync();
        Assert.Equal(("Beat", "2026-01-01", "Polygon", false, "101", "101"), (area.GetProperty("layerKind").GetString(), area.GetProperty("effectiveOn").GetString(),
            area.GetProperty("method").GetString(), area.GetProperty("retro").GetBoolean(), area.GetProperty("areaCode").GetString(), area.GetProperty("areaName").GetString()));
        await ActivateAsync("201", "2026-02-01", 1);

        foreach (var wrong in new[] { Rederive(fromDate: null), Rederive(toDate: null), Rederive(toDate: "2025-12-31"), Rederive(reason: " "), Rederive(fromDate: "2026-02-30") })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(rederive, wrong)).StatusCode);
        Assert.Equal(1, (await JsonAsync(await admin.PostAsync(rederive, Rederive()), HttpStatusCode.Accepted)).GetProperty("reports").GetInt32());
        await RefusedAsync(await admin.PostAsync(rederive, Rederive()), HttpStatusCode.UnprocessableEntity, "area.rederive-waiting");
        Assert.Equal("101", (await AreaAsync()).GetProperty("areaCode").GetString());
        await ActivatorUtilities.CreateInstance<AreaWorker>(host.Services).RunOnceAsync(CancellationToken.None);
        Assert.Equal("201", (await AreaAsync()).GetProperty("areaCode").GetString());

        async Task ActivateAsync(string code, string on, int toRederive)
        {
            var draft = Id((await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat(code)), on)))).GetProperty("version"));
            Assert.Equal(toRederive, (await JsonAsync(await admin.PostAsync($"{versions}/{draft}/activate"))).GetProperty("reportsToRederive").GetInt32());
        }

        async Task<JsonElement> AreaAsync() => Assert.Single(
            (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{Id(made)}"))).GetProperty("areas").EnumerateArray(),
            a => a.GetProperty("layerId").GetGuid() == layer);
    }

    [Fact]
    public async Task A_file_nothing_could_be_loaded_from_is_a_422_that_says_what_was_wrong_with_each_feature()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var versions = $"{Route}/{Id(await LayerAsync(admin))}/versions";

        var problem = await RefusedAsync(await admin.PostAsync(versions, Form(Beats(Beat("101", "null"), Beat("102", """{"type":"Point","coordinates":[1,2]}""")))),
            HttpStatusCode.UnprocessableEntity, "area.import-refused");
        Assert.Equal([1, 2], problem.GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("number").GetInt32()));
        await RefusedAsync(await admin.PostAsync(versions, Form("not json")), HttpStatusCode.UnprocessableEntity, "area.import-refused");
        Assert.Empty((await JsonAsync(await admin.GetAsync(versions))).EnumerateArray());
    }

    [Fact]
    public async Task What_is_not_the_form_is_refused_before_anything_runs()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var versions = $"{Route}/{Id(await LayerAsync(admin))}/versions";
        var file = Encoding.UTF8.GetBytes(Beats(Beat("101")));

        await RefusedAsync(await admin.PostAsync(versions, Form(file, part: "upload")), HttpStatusCode.BadRequest, "invalid-upload");
        await RefusedAsync(await admin.PostAsync(versions, new MultipartFormDataContent { { new StringContent("GeoJson"), "format" } }), HttpStatusCode.BadRequest, "invalid-upload");
        var two = Form(file);
        two.Add(new ByteArrayContent(file), "file", "again.geojson");
        await RefusedAsync(await admin.PostAsync(versions, two), HttpStatusCode.BadRequest, "invalid-upload");
        var cut = new ByteArrayContent(Encoding.ASCII.GetBytes("--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a\"\r\n\r\ncut"));
        cut.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");
        await RefusedAsync(await admin.PostAsync(versions, cut), HttpStatusCode.BadRequest, "invalid-upload");
        // A date no calendar has, and none at all; a kind of file not read; no property for the codes.
        foreach (var form in new[] { Form(file, "2026-02-30"), Form(file, "01/02/2026"), Form(file, null), Form(file, format: "Shapefile"), Form(file, codeProperty: null) })
            await RefusedAsync(await admin.PostAsync(versions, form), HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task A_file_over_the_limit_is_a_413_and_the_route_takes_little_more_than_that()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var versions = $"{Route}/{Id(await LayerAsync(admin))}/versions";

        await RefusedAsync(await admin.PostAsync(versions, Form(new byte[AreaFileLimits.MaxBytes + 1])), HttpStatusCode.RequestEntityTooLarge, "too-large");
        await RefusedAsync(await admin.PostAsync(versions, Form(new byte[AreaFileLimits.MaxBytes + 100_000])), HttpStatusCode.RequestEntityTooLarge, "too-large");

        var endpoint = Assert.Single(host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e =>
            e.RoutePattern.RawText?.EndsWith("/area-layers/{id:guid}/versions", StringComparison.Ordinal) == true
            && e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains("POST"));
        Assert.Equal(AreaFileLimits.MaxBytes + AreaApiEndpoints.FormOverheadBytes, endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize);
        // It shares the uploads' places: a few at once for the host, and fewer for one user.
        Assert.Equal(AttachmentApiEndpoints.UploadConcurrencyPolicy, endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName);
    }

    [Fact]
    public async Task Every_change_needs_the_antiforgery_header()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = await LayerAsync(admin);
        var url = $"{Route}/{Id(layer)}";

        foreach (var (method, address, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Post, Route, new { kind = "Beat", name = "Unasked" }),
                     (HttpMethod.Put, url, new { kind = "Beat", name = "Unasked", usableInPublicOutputs = true, version = 1 }),
                     (HttpMethod.Post, $"{url}/versions", Form(Beats(Beat("101")))),
                     (HttpMethod.Post, $"{url}/versions/{Guid.NewGuid()}/activate", null),
                     (HttpMethod.Delete, $"{url}/versions/{Guid.NewGuid()}", null),
                     (HttpMethod.Post, $"{url}/rederive", Rederive()),
                 })
            await RefusedAsync(await admin.SendAsync(method, address, body, withToken: false), HttpStatusCode.BadRequest, "antiforgery");
    }

    [Fact]
    public async Task A_visitor_to_the_demo_loads_no_file_and_moves_no_report()
    {
        using var admin = await AsAsync(RoleNames.Admin);
        var layer = $"{Route}/{Id(await LayerAsync(admin))}";
        using var visitor = await AsAsync(RoleNames.Admin, demoVisitor: true);

        await RefusedAsync(await visitor.PostAsync($"{layer}/versions", Form(Beats(Beat("101")))), HttpStatusCode.UnprocessableEntity, "area.import-demo");
        await RefusedAsync(await visitor.PostAsync($"{layer}/rederive", Rederive()), HttpStatusCode.UnprocessableEntity, "area.rederive-demo");
    }

    /// <summary>D23: which file, by its name, size and digest; nothing it held.</summary>
    [Fact]
    public async Task The_audit_log_keeps_which_file_was_sent_and_nothing_it_held()
    {
        var account = await host.CreateUserAsync(RoleNames.Admin);
        using var admin = await host.SignedInAsync(account);
        var versions = $"{Route}/{Id(await LayerAsync(admin))}/versions";
        await JsonAsync(await admin.PostAsync(versions, Form(Beats(Beat("ZULU88")))));
        await Problem.ReadAsync(await admin.PostAsync(versions, Form(Beats(Beat("ZULU99", "null")))), HttpStatusCode.UnprocessableEntity);

        var rows = await host.AuditRowsOfAsync(account.UserId);
        // One done is its change row, which says which file it was; one refused a row of its own, which says that it was.
        var refused = Assert.Single(rows, r => r.RequestName == nameof(ImportAreaVersionCommand));
        Assert.Contains("area.import-refused", refused.Payload, StringComparison.Ordinal);
        Assert.Matches("loaded as a draft \\(1 areas\\)\\. File of [0-9]+ bytes, SHA-256 [0-9a-f]{64}, named \"beats\\.geojson\"\\.", Assert.Single(rows, r => r.ActionType == "VersionLoaded").Message);
        Assert.DoesNotContain(rows, r => (r.Message + r.Payload).Contains("ZULU", StringComparison.Ordinal));
    }
}
