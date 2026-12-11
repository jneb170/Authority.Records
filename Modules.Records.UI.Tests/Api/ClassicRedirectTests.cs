using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Classic retirement A1 (<c>Documents/classic-retirement-plan.md</c>, attack notes 4 and 6 to 9), over the real host: a
/// removed classic page's address answers a temporary, never-cached redirect to its React screen, under the page's own
/// policies. A signed-out visitor is sent to sign in and comes back through it; a signed-in user the page refused is
/// refused the same way and recorded once, by the route template and never the query; and nothing a caller types can
/// make the redirect leave the site. The site's root, where a sign-in lands, sends a Super user to the Super pages and
/// everyone else to the React home.
/// </summary>
public sealed class ClassicRedirectTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly Uri Site = new("https://localhost");

    public static TheoryData<string, string> Rows() => new()
    {
        { "/", "/app/" },
        { "/incidents", "/app/incidents" },
        { "/incidents/create", "/app/incidents/new" },
        { "/arrests", "/app/arrests" },
        { "/arrests/create", "/app/arrests/new" },
        { "/citations", "/app/citations" },
        { "/citations/create", "/app/citations/new" },
        { "/incidents/10005/arrests/create", "/app/incidents/by-number/10005" },
        { "/incidents/10005/citations/create", "/app/incidents/by-number/10005" },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Each_removed_address_answers_a_temporary_never_cached_redirect_to_its_screen(string address, string target)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            var response = await admin.Http.SendAsync(new HttpRequestMessage(method, address));

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(target, response.Headers.Location?.OriginalString);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public void Every_row_is_tested_above_and_names_a_React_screen()
    {
        Assert.Equal(ClassicRedirects.Rows.Count, Rows().Count);
        Assert.All(ClassicRedirects.Rows.Where(r => r.Route != "/"), r =>
        {
            Assert.StartsWith(WebAppEndpoints.BasePath + "/", r.Target, StringComparison.Ordinal);
            Assert.NotEmpty(r.Policies);
            Assert.True(r.TargetNeeds is null || r.Otherwise?.StartsWith(WebAppEndpoints.BasePath + "/", StringComparison.Ordinal) == true);
        });

        // The home asked only for a signed-in user, as every page did (Pages/_Imports.razor); a Super user went on to the
        // jurisdictions page, which asks for exactly the permission the row decides by.
        var root = Assert.Single(ClassicRedirects.Rows, r => r.Route == "/");
        Assert.Empty(root.Policies);
        Assert.Equal(("/super/jurisdictions", Permissions.SuperJurisdictions, WebAppEndpoints.BasePath + "/"), (root.Target, root.TargetNeeds, root.Otherwise));
        var jurisdictions = Assert.Single(typeof(Modules.Records.UI.Shared.NavMenu).Assembly.GetTypes(),
            t => t.GetCustomAttributes<RouteAttribute>().Any(a => a.Template == root.Target));
        Assert.Equal([root.TargetNeeds], jurisdictions.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Select(a => a.Policy).OfType<string>());
    }

    [Fact]
    public void Each_row_is_mapped_once_for_GET_and_HEAD_under_exactly_its_policies()
    {
        // The real-host refusal tests below reach some rows only; this ties every mapped endpoint to its row.
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.All(ClassicRedirects.Rows, row =>
        {
            var endpoint = Assert.Single(endpoints, e => e.RoutePattern.RawText == row.Route);
            Assert.Equal([HttpMethods.Get, HttpMethods.Head],
                endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Order(StringComparer.Ordinal));
            // Every one of the page's policies, and for the home, which named none, a signed-in user (the default policy).
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.NotEmpty(authorize);
            Assert.Equal(row.Policies.Order(StringComparer.Ordinal),
                authorize.Select(a => a.Policy).OfType<string>().Order(StringComparer.Ordinal));
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    [Theory]
    [InlineData("/citations?issued=correction", "/app/citations?issued=correction")]
    [InlineData("/citations?ISSUED=correction&x=1", "/app/citations?issued=correction")]
    [InlineData("/citations?issued=correction&returnUrl=https://example.org", "/app/citations?issued=correction")]
    [InlineData("/citations?issued=%2F%2Fexample.org", "/app/citations")]
    [InlineData("/citations?issued=a%2Fb", "/app/citations")]
    [InlineData("/citations?issued=", "/app/citations")]
    [InlineData("/incidents?returnUrl=https://example.org", "/app/incidents")]
    [InlineData("/incidents?returnUrl=//example.org&status=Open", "/app/incidents")]
    [InlineData("/arrests/create?incident=//example.org", "/app/arrests/new")]
    [InlineData("/?returnUrl=https://example.org&utm_source=x", "/app/")]
    public async Task Only_a_listed_query_parameter_is_passed_on_and_only_as_a_word(string address, string target)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        Assert.Equal(target, location);
        Assert.DoesNotContain("//", location);
        Assert.DoesNotContain("%2F", location, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.org", location);
    }

    [Theory]
    [InlineData("/incidents/abc/arrests/create")]
    [InlineData("/incidents/10005%2F..%2Fx/arrests/create")]
    [InlineData("/incidents/99999999999999999999/citations/create")]
    [InlineData("/incidents//citations/create")]
    public async Task A_record_number_that_is_not_one_is_not_found_never_redirected(string address)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/incidents/%2010005/arrests/create")]
    [InlineData("/incidents/+10005/arrests/create")]
    [InlineData("/incidents/010005/arrests/create")]
    public async Task A_record_number_is_written_as_the_number_it_is(string address)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/incidents/by-number/10005", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/incidents")]
    [InlineData("/citations/create")]
    [InlineData("/incidents/10005/arrests/create")]
    public async Task Nothing_but_GET_and_HEAD_is_mapped(string address)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            var response = await admin.Http.SendAsync(new HttpRequestMessage(method, address));

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Null(response.Headers.Location);
        }
    }

    [Theory]
    [InlineData("/arrests?status=Open")]
    [InlineData("/")]
    public async Task A_signed_out_visitor_is_sent_to_sign_in_and_returns_through_the_classic_address_unrecorded(string address)
    {
        var before = await host.AuditRowsContainingAsync("endpoint GET /");
        using var visitor = host.NewClient();

        var response = await visitor.GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = new Uri(Site, response.Headers.Location!);
        Assert.Equal("/account/login", location.AbsolutePath, ignoreCase: true);
        Assert.Equal(address, System.Web.HttpUtility.ParseQueryString(location.Query)["returnUrl"]);
        Assert.Equal(before, await host.AuditRowsContainingAsync("endpoint GET /"));
    }

    [Theory]
    [InlineData(RoleNames.Super, false, "/super/jurisdictions")]
    [InlineData(RoleNames.Auditor, true, "/app/")]
    [InlineData(RoleNames.Officer, true, "/app/")]
    [InlineData(RoleNames.Dispatcher, true, "/app/")]
    [InlineData(RoleNames.Admin, true, "/app/")]
    // A jurisdiction administrator: an Admin with no home agency, whose jurisdiction-level permissions come from the other
    // branch of RolePermissions.IsGrantedInJurisdiction. Never the Super pages.
    [InlineData(RoleNames.Admin, false, "/app/")]
    public async Task The_root_sends_a_Super_user_to_the_jurisdictions_page_and_every_other_role_to_the_React_home(
        string role, bool homeAgency, string landing)
    {
        // Finding 9: the classic layout sent a Super user from the home (and any page outside /super) to the jurisdictions
        // page; a Super user has no agency, and the React app has no screen for them. Every other role, whatever it reads,
        // lands on the React home, which shows the first screen it can read.
        var account = await host.CreateUserAsync(role, homeAgency ? await NewAgencyAsync() : Guid.Empty);
        using var client = await host.SignedInAsync(account);

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            var response = await client.Http.SendAsync(new HttpRequestMessage(method, "/"));

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(landing, response.Headers.Location?.OriginalString);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        }
        Assert.DoesNotContain(await host.AuditRowsForAsync(account.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
    }

    [Theory]
    [InlineData(RoleNames.Super, "/super/jurisdictions")]
    [InlineData(RoleNames.Auditor, "/app/")]
    public async Task A_sign_in_without_a_return_address_lands_through_the_root(string role, string landing)
    {
        // The sign-in form's own landing is the site's root (Login.OnPostAsync, LoginMfa); the root decides from there.
        var account = await host.CreateUserAsync(role, role == RoleNames.Super ? Guid.Empty : await NewAgencyAsync());
        using var client = host.NewClient();
        var password = await Modules.Records.UI.Tests.Account.SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", account.Email), ("Input.Password", ApiTestHost.Password));
        var signedIn = await Modules.Records.UI.Tests.Account.SignInPageAuditTests.PostFormAsync(client,
            password.Headers.Location!.OriginalString, ("Input.Code", Totp.Code(account.AuthenticatorKey!)));
        Assert.Equal("/", signedIn.Headers.Location?.OriginalString);

        var root = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal(landing, root.Headers.Location?.OriginalString);
        if (role == RoleNames.Super)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(landing)).StatusCode);
    }

    [Fact]
    public async Task A_role_the_page_refused_is_refused_alike_with_one_denied_row_naming_the_route_never_the_query()
    {
        // An analyst reads incidents but may not write them: the role message, as the classic create page gave. In an
        // agency of its own, whose roles are today's defaults.
        var analyst = await host.CreateUserAsync(RoleNames.Analyst, await NewAgencyAsync());
        using var client = await host.SignedInAsync(analyst);

        var refused = await client.GetAsync("/incidents/create?find=query-marker");

        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
        var row = Assert.Single(await host.AuditRowsForAsync(analyst.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal((nameof(AuditKind.View), AuditOutcomes.Denied), (row.Category, row.Outcome));
        Assert.Equal("GET /incidents/create", row.RequestName);
        Assert.Equal("Refused (no permission): endpoint GET /incidents/create.", row.Message);
        Assert.Equal(AuditSources.Web, row.Source);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal([Permissions.IncidentWrite], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Role", payload.GetProperty("Refusal").GetString());
        Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
    }

    [Fact]
    public async Task A_refused_nested_address_names_its_incident_as_the_page_did()
    {
        var analyst = await host.CreateUserAsync(RoleNames.Analyst, await NewAgencyAsync());
        using var client = await host.SignedInAsync(analyst);

        await client.GetAsync("/incidents/123456789/arrests/create?x=query-marker");

        var row = Assert.Single(await host.AuditRowsForAsync(analyst.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal("GET /incidents/{IncidentRecordNumber:long}/arrests/create", row.RequestName);
        Assert.Equal("Refused (no permission): endpoint GET /incidents/{IncidentRecordNumber:long}/arrests/create (incident 123456789).", row.Message);
        // Typed by the route's constraint: a nine-digit record number is kept, not read as an SSN.
        Assert.Equal(123456789, JsonDocument.Parse(row.Payload).RootElement.GetProperty("RouteValues").GetProperty("IncidentRecordNumber").GetInt64());
        Assert.DoesNotContain("query-marker", row.Payload + row.Message);
    }

    [Theory]
    [InlineData("/incidents", "/incidents")]
    [InlineData("/incidents/create", "/incidents/create")]
    [InlineData("/arrests", "/arrests")]
    [InlineData("/arrests/create", "/arrests/create")]
    [InlineData("/citations", "/citations")]
    [InlineData("/citations/create", "/citations/create")]
    [InlineData("/incidents/10005/arrests/create", "/incidents/{IncidentRecordNumber:long}/arrests/create")]
    [InlineData("/incidents/10005/citations/create", "/incidents/{IncidentRecordNumber:long}/citations/create")]
    public async Task A_record_type_the_role_cannot_read_is_not_found_and_recorded_so(string address, string template)
    {
        // A dispatcher reads the indexes, not incidents, arrests or citations (today's default roles, in an agency of its
        // own): every row is refused through the real host as its page was, and recorded once by its template.
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, await NewAgencyAsync());
        using var client = await host.SignedInAsync(dispatcher);

        var refused = await client.GetAsync(address);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Contains("Page not found", await refused.Content.ReadAsStringAsync());
        var row = Assert.Single(await host.AuditRowsForAsync(dispatcher.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal($"GET {template}", row.RequestName);
        Assert.Equal("NotFound", JsonDocument.Parse(row.Payload).RootElement.GetProperty("Refusal").GetString());
    }

    [Theory]
    [InlineData("arrests", "/app/arrests/new")]
    [InlineData("citations", "/app/citations/new")]
    public async Task A_nested_create_address_sends_only_a_reader_of_incidents_to_the_incident(string kind, string form)
    {
        // Moved from WithheldRecordPageTests: the classic nested create forms offered no incident to a role that cannot
        // read incidents and went back to the list. Their addresses now choose from the caller's permissions alone, never
        // from a record: the incident, where its Add buttons are, or the plain create form.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead)]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var withheld = await officer.GetAsync($"/incidents/10005/{kind}/create");
        var reader = await supervisor.GetAsync($"/incidents/10005/{kind}/create");

        Assert.Equal(HttpStatusCode.Redirect, withheld.StatusCode);
        Assert.Equal(form, withheld.Headers.Location?.OriginalString);
        Assert.Equal("/app/incidents/by-number/10005", reader.Headers.Location?.OriginalString);
    }

    [Fact]
    public void The_address_keeps_the_path_base_and_writes_only_the_listed_words()
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/rms";
        context.Request.RouteValues = new RouteValueDictionary { ["IncidentRecordNumber"] = " 0042" };
        context.Request.QueryString = new QueryString("?issued=correction&returnUrl=%2F%2Fexample.org");
        var nested = ClassicRedirects.Rows.Single(r => r.Route.Contains("arrests/create") && r.Route.StartsWith("/incidents/", StringComparison.Ordinal));
        var citations = ClassicRedirects.Rows.Single(r => r.Route == "/citations");
        var root = ClassicRedirects.Rows.Single(r => r.Route == "/");

        Assert.Equal("/rms/app/incidents/by-number/42", ClassicRedirects.LocationOf(context.Request, nested, nested.Target));
        Assert.Equal("/rms/app/citations?issued=correction", ClassicRedirects.LocationOf(context.Request, citations, citations.Target));
        Assert.Equal("/rms/super/jurisdictions", ClassicRedirects.LocationOf(context.Request, root, root.Target));
        Assert.Equal("/rms/app/", ClassicRedirects.LocationOf(context.Request, root, root.Otherwise!));
        Assert.Throws<InvalidOperationException>(() => ClassicRedirects.Fill("/app/incidents/by-number/{IncidentRecordNumber}",
            new RouteValueDictionary { ["IncidentRecordNumber"] = "//example.org" }));
        Assert.Throws<InvalidOperationException>(() => ClassicRedirects.Fill("/app/incidents/by-number/{IncidentRecordNumber}", []));
    }

    [Fact]
    public void No_redirect_is_also_a_page_s_route()
    {
        // A redirect mapped where a page still answers would be an ambiguous match at request time (finding 8).
        var pages = typeof(Modules.Records.UI.Shared.NavMenu).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>())
            .Select(r => Shape(r.Template))
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(ClassicRedirects.Rows, r => Assert.DoesNotContain(Shape(r.Route), pages));
        Assert.Equal(ClassicRedirects.Rows.Count, ClassicRedirects.Rows.Select(r => Shape(r.Route)).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A route's segments, literals lower-cased and each parameter whatever its name or constraint.</summary>
    private static string Shape(string template) =>
        string.Join('/', RoutePatternFactory.Parse(template).PathSegments.Select(s =>
            s.IsSimple && s.Parts[0] is RoutePatternLiteralPart literal ? literal.Content.ToLowerInvariant() : "{}"));

    /// <summary>A new agency in the test jurisdiction, with its row in the accounts database.</summary>
    private async Task<Guid> NewAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var code = Guid.NewGuid().ToString("N")[..6];
        var agency = global::Shared.Infrastructure.Identity.Agency.Create(ApiTestHost.JurisdictionId, $"Test PD {code}", code);
        accounts.Agencies.Add(agency);
        await accounts.SaveChangesAsync();
        return agency.Id;
    }
}
