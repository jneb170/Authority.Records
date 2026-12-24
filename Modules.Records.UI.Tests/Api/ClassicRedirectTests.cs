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
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Classic retirement A1 (<c>Documents/classic-retirement-plan.md</c>, attack notes 4 and 6 to 9), over the real host: a
/// removed classic page's address answers a temporary, never-cached redirect to its React screen, under the page's own
/// policies. A signed-out visitor is sent to sign in and comes back through it; a signed-in user the page refused is
/// refused the same way and recorded once, by the route template and never the query; and nothing a caller types can
/// make the redirect leave the site. The site's root, where a sign-in lands, sends a Super user to the Super pages and
/// everyone else to the React app's start. The case page's address (B17) lands on the React case by its incident's number, and the
/// incident page's (B4) on the React incident, editing when the page's <c>?autoModify=true</c> asked for Modify. The
/// citation page's and its print page's (B6) land on the React citation, by its number; the Texas PDF stays served. The
/// name list's and the name page's (B8) land on the React list and the React name, by its number; the possible duplicate
/// queue's and the merge page's (B9) on their React screens, the merge page's two record numbers passed on; the name print
/// page's (B10) on the React name, by its number, under the page's two policies; the arrest page's (B11), at both its
/// addresses, on the React arrest, by its number, editing when the page's <c>?autoModify=true</c> asked for Modify.
/// </summary>
public sealed class ClassicRedirectTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly Uri Site = new("https://localhost");

    public static TheoryData<string, string> Rows() => new()
    {
        { "/", "/app/start" },
        { "/incidents", "/app/incidents" },
        { "/incidents/create", "/app/incidents/new" },
        { "/arrests", "/app/arrests" },
        { "/arrests/create", "/app/arrests/new" },
        { "/citations", "/app/citations" },
        { "/citations/create", "/app/citations/new" },
        { "/incidents/10005/arrests/create", "/app/incidents/by-number/10005" },
        { "/incidents/10005/citations/create", "/app/incidents/by-number/10005" },
        { "/locations", "/app/locations" },
        { "/locations/create", "/app/locations/new" },
        { "/cases", "/app/cases" },
        { "/names/create", "/app/names/new" },
        { "/incidents/10005/case", "/app/cases/by-incident/10005" },
        { "/admin/users", "/app/admin/users" },
        { "/admin/roles", "/app/admin/roles" },
        { "/incidents/10005/relationships", "/app/incidents/by-number/10005/relationships" },
        { "/arrests/10007/relationships", "/app/arrests/by-number/10007/relationships" },
        { "/incidents/10005/arrests/10007/relationships", "/app/arrests/by-number/10007/relationships" },
        { "/citations/10009/relationships", "/app/citations/by-number/10009/relationships" },
        { "/incidents/10005/citations/10009/relationships", "/app/citations/by-number/10009/relationships" },
        { "/names/10011/relationships", "/app/names/by-number/10011/relationships" },
        { "/locations/10013/relationships", "/app/locations/by-number/10013/relationships" },
        { "/locations/20000", "/app/locations/by-number/20000" },
        { "/incidents/10005", "/app/incidents/by-number/10005" },
        { "/admin/picklists", "/app/admin/picklists" },
        { "/admin/picklists/Race", "/app/admin/picklists/Race" },
        { "/admin/charges", "/app/admin/charges" },
        { "/citations/10009", "/app/citations/by-number/10009" },
        { "/incidents/10005/citations/10009", "/app/citations/by-number/10009" },
        { "/citations/10009/texas-print", "/app/citations/by-number/10009" },
        { "/names", "/app/names" },
        { "/names/10011", "/app/names/by-number/10011" },
        { "/names/duplicates", "/app/names/duplicates" },
        { "/names/merge", "/app/names/merge" },
        { "/names/10011/print", "/app/names/by-number/10011" },
        { "/arrests/10007", "/app/arrests/by-number/10007" },
        { "/incidents/10005/arrests/10007", "/app/arrests/by-number/10007" },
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
            Assert.True(r.TargetNeeds is null || r.Otherwise?.StartsWith(WebAppEndpoints.BasePath + "/", StringComparison.Ordinal) == true);
        });
        // Only the home, the location list, the location page, the name list, the name page and the name and location
        // Relationships pages asked for nothing but a signed-in user (Pages/_Imports.razor); every other page named its
        // policies, and its row keeps them.
        Assert.Equal(["/", "/locations", "/locations/{LocationRecordNumber:long}", "/locations/{LocationRecordNumber:long}/relationships",
                "/names", "/names/{NameRecordNumber:long}", "/names/{NameRecordNumber:long}/relationships"],
            ClassicRedirects.Rows.Where(r => r.Policies.Count == 0).Select(r => r.Route).Order(StringComparer.Ordinal));
        // A record number is named by its record type, so a refusal names the record (PageRefusalAuditRecorder): no row
        // carries a bare RecordNumber.
        Assert.DoesNotContain(ClassicRedirects.Rows, r => r.Route.Contains("{RecordNumber", StringComparison.Ordinal));
        // Every route value is a record number (the long constraint) or a word the row names, which needs a target for a
        // value that is not one (B5: the picklist page's type).
        Assert.All(ClassicRedirects.Rows, r =>
        {
            Assert.All(RoutePatternFactory.Parse(r.Route).Parameters, p =>
                Assert.True(p.ParameterPolicies.Any(c => c.Content == "long") ^ (r.Words?.Contains(p.Name) == true), $"{r.Route}: {p.Name}"));
            Assert.True(r.Words is null || r.Otherwise?.StartsWith(WebAppEndpoints.BasePath + "/", StringComparison.Ordinal) == true);
        });
        Assert.Equal(["/admin/picklists/{PicklistType}"], ClassicRedirects.Rows.Where(r => r.Words is not null).Select(r => r.Route));

        // The home asked only for a signed-in user, as every page did (Pages/_Imports.razor); a Super user went on to the
        // jurisdictions page, which asks for exactly the permission the row decides by.
        var root = Assert.Single(ClassicRedirects.Rows, r => r.Route == "/");
        Assert.Empty(root.Policies);
        Assert.Equal(("/super/jurisdictions", Permissions.SuperJurisdictions, WebAppEndpoints.StartPath), (root.Target, root.TargetNeeds, root.Otherwise));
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
    [InlineData("/?returnUrl=https://example.org&utm_source=x", "/app/start")]
    [InlineData("/cases?queue=tasks", "/app/cases?queue=tasks")]
    [InlineData("/cases?queue=Screening&page=2", "/app/cases?queue=Screening")]
    [InlineData("/cases?queue=%2F%2Fexample.org", "/app/cases")]
    [InlineData("/cases?queue=mine&returnUrl=//example.org", "/app/cases?queue=mine")]
    [InlineData("/locations?q=Main&returnUrl=//example.org", "/app/locations")]
    [InlineData("/names/create?last=Doe", "/app/names/new")]
    [InlineData("/incidents/10005/case?queue=open&returnUrl=//example.org", "/app/cases/by-incident/10005")]
    [InlineData("/admin/users?returnUrl=//example.org&page=2", "/app/admin/users")]
    [InlineData("/incidents/10005/arrests/10007/relationships?autoModify=true&returnUrl=//example.org", "/app/arrests/by-number/10007/relationships")]
    [InlineData("/names/10011/relationships?returnUrl=https://example.org", "/app/names/by-number/10011/relationships")]
    [InlineData("/locations/20000?autoModify=true&returnUrl=//example.org", "/app/locations/by-number/20000")]
    // The incident page's Modify switch (B4), read as the page bound it (bool.TryParse, any case, the name too) and written
    // as the React screen's own with a fixed value; nothing else it carried, the React name included, is passed on.
    [InlineData("/incidents/10005?autoModify=true", "/app/incidents/by-number/10005?edit=1")]
    [InlineData("/incidents/10005?AUTOMODIFY=True&returnUrl=//example.org", "/app/incidents/by-number/10005?edit=1")]
    [InlineData("/incidents/10005?autoModify=false", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/10005?autoModify=1", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/10005?autoModify=%2F%2Fexample.org", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/10005?edit=1&tab=nibrs", "/app/incidents/by-number/10005")]
    // The citation pages (B6): the React citation has no Modify switch, so ?autoModify is not passed on, nor the print
    // page's ?size=.
    [InlineData("/citations/10009?autoModify=true&returnUrl=//example.org", "/app/citations/by-number/10009")]
    [InlineData("/incidents/10005/citations/10009?autoModify=true", "/app/citations/by-number/10009")]
    [InlineData("/citations/10009/texas-print?size=letter&returnUrl=https://example.org", "/app/citations/by-number/10009")]
    // The name pages (B8): the list read no query parameter, and the page's ?autoModify is not passed on (the React name is
    // put in Modify by its own button).
    [InlineData("/names?q=Doe&type=Person&returnUrl=//example.org", "/app/names")]
    [InlineData("/names/10011?autoModify=true&returnUrl=//example.org", "/app/names/by-number/10011")]
    // The duplicate queue and the merge page (B9): the queue read no query parameter; the merge page's two record numbers
    // go on under their own names, and nothing else it carried.
    [InlineData("/names/duplicates?status=Dismissed&returnUrl=//example.org", "/app/names/duplicates")]
    [InlineData("/names/merge?first=10011&second=10012", "/app/names/merge?first=10011&second=10012")]
    [InlineData("/names/merge?second=10012&first=10011&reason=x&returnUrl=//example.org", "/app/names/merge?first=10011&second=10012")]
    [InlineData("/names/merge?first=10011", "/app/names/merge?first=10011")]
    [InlineData("/names/merge?first=%2F%2Fexample.org&second=10012", "/app/names/merge?second=10012")]
    // The arrest page (B11): its Modify switch, as the incident page's, written as the React arrest's own (?modify=1),
    // which the by-number route carries on; nothing else it carried is passed on.
    [InlineData("/arrests/10007?autoModify=true&returnUrl=//example.org", "/app/arrests/by-number/10007?modify=1")]
    [InlineData("/incidents/10005/arrests/10007?AutoModify=TRUE", "/app/arrests/by-number/10007?modify=1")]
    [InlineData("/arrests/10007?autoModify=false", "/app/arrests/by-number/10007")]
    [InlineData("/arrests/10007?autoModify=1", "/app/arrests/by-number/10007")]
    [InlineData("/arrests/10007?modify=1&tab=nibrs", "/app/arrests/by-number/10007")]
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
    [InlineData("/incidents/abc/case")]
    [InlineData("/incidents/99999999999999999999/case")]
    [InlineData("/arrests/abc/relationships")]
    [InlineData("/incidents/10005/citations/abc/relationships")]
    [InlineData("/names/99999999999999999999/relationships")]
    [InlineData("/locations/10013%2F..%2Fx/relationships")]
    [InlineData("/locations/abc")]
    [InlineData("/locations/99999999999999999999")]
    [InlineData("/incidents/abc")]
    [InlineData("/incidents/99999999999999999999")]
    [InlineData("/incidents/10005%2F..%2Fx")]
    [InlineData("/citations/abc")]
    [InlineData("/citations/99999999999999999999")]
    [InlineData("/citations/10009%2F..%2Fx")]
    [InlineData("/incidents/10005/citations/abc")]
    [InlineData("/incidents/abc/citations/10009")]
    [InlineData("/citations/abc/texas-print")]
    [InlineData("/names/abc")]
    [InlineData("/names/99999999999999999999")]
    [InlineData("/names/10011%2F..%2Fx")]
    [InlineData("/arrests/abc")]
    [InlineData("/arrests/99999999999999999999")]
    [InlineData("/arrests/10007%2F..%2Fx")]
    [InlineData("/incidents/abc/arrests/10007")]
    [InlineData("/incidents/10005/arrests/abc")]
    public async Task A_record_number_that_is_not_one_is_not_found_never_redirected(string address)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task The_name_print_address_refuses_a_role_without_records_print_as_the_page_did_naming_the_name()
    {
        // Classic retirement B10: the print page needed name.read and records.print, and its row keeps both. An auditor reads
        // names but may not print them: the role message, as the page refused it, recorded once by the route with the name
        // its number names, never the query.
        var auditor = await host.CreateUserAsync(RoleNames.Auditor, await NewAgencyAsync());
        using var client = await host.SignedInAsync(auditor);

        var refused = await client.GetAsync("/names/123456789/print?x=query-marker");

        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
        Assert.DoesNotContain("/app/names", refused.Headers.Location!.OriginalString);
        var row = Assert.Single(await host.AuditRowsForAsync(auditor.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal("GET /names/{NameRecordNumber:long}/print", row.RequestName);
        Assert.Equal((AuditSubjects.Name, (long?)123456789), (row.RecordType, row.RecordNumber));
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal([Permissions.NameRead, Permissions.RecordsPrint], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Role", payload.GetProperty("Refusal").GetString());
        Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
    }

    [Fact]
    public async Task The_duplicate_and_merge_addresses_refuse_a_role_without_name_merge_as_the_pages_did_and_tell_it_nothing()
    {
        // Classic retirement B9: both pages' policy is name.merge, and their rows keep it. An officer reads names but may not
        // merge them: the role message, as the pages refused them, recorded once by the route, never the query.
        var officer = await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync());
        using var client = await host.SignedInAsync(officer);

        foreach (var (address, route) in new[]
                 {
                     ("/names/duplicates?x=query-marker", "GET /names/duplicates"),
                     ("/names/merge?first=10011&second=10012&x=query-marker", "GET /names/merge"),
                 })
        {
            var refused = await client.GetAsync(address);

            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
            Assert.DoesNotContain("/app/names", refused.Headers.Location!.OriginalString);
            var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId),
                r => r.EventType == PageRefusalAuditRecorder.EventType && r.RequestName == route);
            Assert.Equal(AuditOutcomes.Denied, row.Outcome);
            var payload = JsonDocument.Parse(row.Payload).RootElement;
            Assert.Equal([Permissions.NameMerge], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal("Role", payload.GetProperty("Refusal").GetString());
            Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
            Assert.DoesNotContain("10011", row.Payload + row.Message + row.RequestName);
        }
    }

    [Theory]
    [InlineData("/incidents/%2010005/arrests/create", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/+10005/arrests/create", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/010005/arrests/create", "/app/incidents/by-number/10005")]
    [InlineData("/incidents/10005/arrests/+010007/relationships", "/app/arrests/by-number/10007/relationships")]
    [InlineData("/locations/020000", "/app/locations/by-number/20000")]
    [InlineData("/incidents/+010005?autoModify=true", "/app/incidents/by-number/10005?edit=1")]
    [InlineData("/incidents/10005/citations/010009", "/app/citations/by-number/10009")]
    [InlineData("/citations/+010009/texas-print", "/app/citations/by-number/10009")]
    [InlineData("/names/010011", "/app/names/by-number/10011")]
    [InlineData("/names/+010011/print", "/app/names/by-number/10011")]
    [InlineData("/arrests/010007?autoModify=true", "/app/arrests/by-number/10007?modify=1")]
    [InlineData("/incidents/+010005/arrests/+010007", "/app/arrests/by-number/10007")]
    public async Task A_record_number_is_written_as_the_number_it_is(string address, string target)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(target, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/admin/picklists/EyeColor", "/app/admin/picklists/EyeColor")]
    [InlineData("/admin/picklists/eyecolor?returnUrl=//example.org", "/app/admin/picklists/eyecolor")]
    [InlineData("/admin/picklists/NotAPicklist", "/app/admin/picklists/NotAPicklist")]
    [InlineData("/admin/picklists/Eye%20Color", "/app/admin/picklists")]
    [InlineData("/admin/picklists/%2F%2Fexample.org", "/app/admin/picklists")]
    [InlineData("/admin/picklists/..%2F..%2Fsuper", "/app/admin/picklists")]
    [InlineData("/admin/picklists/a.b", "/app/admin/picklists")]
    [InlineData("/admin/picklists/Race%3Fx=1", "/app/admin/picklists")]
    [InlineData("/admin/picklists/%5C%5Cexample.org", "/app/admin/picklists")]
    [InlineData("/admin/picklists/Caf%C3%A9", "/app/admin/picklists")]
    [InlineData("/admin/picklists/ABCDEFGHIJABCDEFGHIJABCDEFGHIJABCDEFGHIJ", "/app/admin/picklists/ABCDEFGHIJABCDEFGHIJABCDEFGHIJABCDEFGHIJ")]
    [InlineData("/admin/picklists/ABCDEFGHIJABCDEFGHIJABCDEFGHIJABCDEFGHIJK", "/app/admin/picklists")]
    public async Task A_picklist_type_is_written_only_as_a_short_word_and_anything_else_lands_on_the_list(string address, string target)
    {
        // Classic retirement B5: the picklist page's type is the one route value that is text. It is written into the React
        // address only as a word (letters, digits, '-' or '_', at most 40), as a query value passed on must be; anything
        // else (a space, a slash or backslash, a dot, an escaped question mark, a letter outside ASCII) sends the caller to the list, never into the address.
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var response = await admin.GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(target, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/incidents")]
    [InlineData("/citations/create")]
    [InlineData("/incidents/10005/arrests/create")]
    [InlineData("/incidents/10005")]
    [InlineData("/citations/10009")]
    [InlineData("/citations/10009/texas-print")]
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
    [InlineData("/incidents/10005/case")]
    [InlineData("/admin/users")]
    [InlineData("/admin/roles")]
    [InlineData("/locations/10013/relationships")]
    [InlineData("/locations/20000?autoModify=true")]
    [InlineData("/incidents/10005/citations/10009/relationships")]
    [InlineData("/incidents/10005?autoModify=true")]
    [InlineData("/admin/picklists/Race")]
    [InlineData("/admin/charges")]
    [InlineData("/incidents/10005/citations/10009?autoModify=true")]
    [InlineData("/citations/10009/texas-print?size=4")]
    [InlineData("/names")]
    [InlineData("/names/10011?autoModify=true")]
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
    [InlineData(RoleNames.Auditor, true, "/app/start")]
    [InlineData(RoleNames.Officer, true, "/app/start")]
    [InlineData(RoleNames.Dispatcher, true, "/app/start")]
    [InlineData(RoleNames.Admin, true, "/app/start")]
    // A jurisdiction administrator: an Admin with no home agency, whose jurisdiction-level permissions come from the other
    // branch of RolePermissions.IsGrantedInJurisdiction. Never the Super pages.
    [InlineData(RoleNames.Admin, false, "/app/start")]
    public async Task The_root_sends_a_Super_user_to_the_jurisdictions_page_and_every_other_role_to_the_React_apps_start(
        string role, bool homeAgency, string landing)
    {
        // Finding 9: the classic layout sent a Super user from the home (and any page outside /super) to the jurisdictions
        // page; a Super user has no agency, and the React app has no screen for them. Every other role, whatever it reads,
        // goes to the React app's start: their starting screen (roadmap 3.11), or the first screen it can read.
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
    [InlineData(RoleNames.Auditor, "/app/start")]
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
    public async Task The_users_address_refuses_a_role_without_admin_users_as_the_page_did_and_tells_it_nothing()
    {
        // Classic retirement B1: the Users page's policy is admin.users, and its row keeps it. An officer is refused with the
        // role message, as the page refused them, recorded once by the route; the answer names no user and no screen.
        var officer = await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync());
        using var client = await host.SignedInAsync(officer);

        var refused = await client.GetAsync("/admin/users?x=query-marker");

        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
        Assert.DoesNotContain("/app/admin/users", refused.Headers.Location!.OriginalString);
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal(("GET /admin/users", AuditOutcomes.Denied), (row.RequestName, row.Outcome));
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal([Permissions.AdminUsers], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Role", payload.GetProperty("Refusal").GetString());
        Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
    }

    [Fact]
    public async Task The_charges_address_admits_either_permission_and_refuses_a_role_with_neither_as_the_page_did()
    {
        // Classic retirement B5b: the Charges page's one policy was met by charge.seed (a Supervisor browses the catalog) or
        // admin.charges (an Admin changes it), and its row keeps it. An officer holds neither and is refused with the role
        // message, recorded once by the route under the policy it failed; the answer names no screen.
        var agency = await NewAgencyAsync();
        foreach (var role in new[] { RoleNames.Supervisor, RoleNames.Admin })
        {
            using var reader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            var redirect = await reader.GetAsync("/admin/charges?q=query-marker");
            Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
            Assert.Equal("/app/admin/charges", redirect.Headers.Location?.OriginalString);
        }

        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);

        var refused = await client.GetAsync("/admin/charges?q=query-marker");

        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
        Assert.DoesNotContain("/app/admin/charges", refused.Headers.Location!.OriginalString);
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal(("GET /admin/charges", AuditOutcomes.Denied), (row.RequestName, row.Outcome));
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal([PermissionPolicyProvider.AnyOf(Permissions.ChargeSeed, Permissions.AdminCharges)],
            payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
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

    [Fact]
    public async Task A_refused_case_page_address_names_its_incident_as_the_page_did()
    {
        // The classic case page named the incident its number found (PageRefusalAuditRecorder, the Cases folder): the row
        // calls the number IncidentRecordNumber, so its refusal still names that incident (B17). A dispatcher reads neither
        // cases nor incidents, in an agency of its own.
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, await NewAgencyAsync());
        using var client = await host.SignedInAsync(dispatcher);

        var refused = await client.GetAsync("/incidents/123456789/case?x=query-marker");

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        var row = Assert.Single(await host.AuditRowsForAsync(dispatcher.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal("GET /incidents/{IncidentRecordNumber:long}/case", row.RequestName);
        Assert.Equal("Refused (no permission): endpoint GET /incidents/{IncidentRecordNumber:long}/case (incident 123456789).", row.Message);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal(123456789, payload.GetProperty("RouteValues").GetProperty("IncidentRecordNumber").GetInt64());
        Assert.Equal([Permissions.CaseRead, Permissions.IncidentRead], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("query-marker", row.Payload + row.Message);
    }

    [Theory]
    [InlineData("/incidents/10005/arrests/123456789/relationships", "/incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}/relationships",
        "arrest", AuditSubjects.Arrest, "ArrestRecordNumber", Permissions.ArrestRead)]
    [InlineData("/citations/123456789/relationships", "/citations/{CitationRecordNumber:long}/relationships",
        "citation", AuditSubjects.Citation, "CitationRecordNumber", Permissions.CitationRead)]
    [InlineData("/incidents/10005/citations/123456789/relationships", "/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}/relationships",
        "citation", AuditSubjects.Citation, "CitationRecordNumber", Permissions.CitationRead)]
    [InlineData("/incidents/123456789/relationships", "/incidents/{IncidentRecordNumber:long}/relationships",
        "incident", AuditSubjects.Incident, "IncidentRecordNumber", Permissions.IncidentRead)]
    [InlineData("/incidents/123456789", "/incidents/{IncidentRecordNumber:long}",
        "incident", AuditSubjects.Incident, "IncidentRecordNumber", Permissions.IncidentRead)]
    [InlineData("/citations/123456789", "/citations/{CitationRecordNumber:long}",
        "citation", AuditSubjects.Citation, "CitationRecordNumber", Permissions.CitationRead)]
    [InlineData("/incidents/10005/citations/123456789", "/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}",
        "citation", AuditSubjects.Citation, "CitationRecordNumber", Permissions.CitationRead)]
    [InlineData("/citations/123456789/texas-print", "/citations/{CitationRecordNumber:long}/texas-print",
        "citation", AuditSubjects.Citation, "CitationRecordNumber", Permissions.CitationRead)]
    [InlineData("/arrests/123456789", "/arrests/{ArrestRecordNumber:long}",
        "arrest", AuditSubjects.Arrest, "ArrestRecordNumber", Permissions.ArrestRead)]
    [InlineData("/incidents/10005/arrests/123456789", "/incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}",
        "arrest", AuditSubjects.Arrest, "ArrestRecordNumber", Permissions.ArrestRead)]
    public async Task A_refused_record_address_names_its_record_as_the_page_did(
        string address, string template, string noun, string recordType, string routeValue, string needs)
    {
        // The classic Relationships pages, and the incident, citation and arrest pages, named the record their number found
        // (PageRefusalAuditRecorder, by the page's folder), and a nested page the incident after it. The rows name each
        // number by its type (B3, B4, B6, B11), so a refusal still names the record first (the message and the row's record are the
        // first subject's), never the incident it was reached through. A dispatcher reads neither incidents, arrests nor
        // citations, in an agency of its own.
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, await NewAgencyAsync());
        using var client = await host.SignedInAsync(dispatcher);

        var refused = await client.GetAsync(address + "?x=query-marker");

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Null(refused.Headers.Location);
        var row = Assert.Single(await host.AuditRowsForAsync(dispatcher.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal($"GET {template}", row.RequestName);
        Assert.Equal($"Refused (no permission): endpoint GET {template} ({noun} 123456789).", row.Message);
        Assert.Equal((recordType, (long?)123456789), (row.RecordType, row.RecordNumber));
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal(123456789, payload.GetProperty("RouteValues").GetProperty(routeValue).GetInt64());
        Assert.Equal([needs], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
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
    [InlineData("/cases", "/cases")]
    [InlineData("/incidents/10005/case", "/incidents/{IncidentRecordNumber:long}/case")]
    [InlineData("/incidents/10005/relationships", "/incidents/{IncidentRecordNumber:long}/relationships")]
    [InlineData("/arrests/10007/relationships", "/arrests/{ArrestRecordNumber:long}/relationships")]
    [InlineData("/citations/10009/relationships", "/citations/{CitationRecordNumber:long}/relationships")]
    [InlineData("/incidents/10005", "/incidents/{IncidentRecordNumber:long}")]
    [InlineData("/citations/10009", "/citations/{CitationRecordNumber:long}")]
    [InlineData("/incidents/10005/citations/10009", "/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}")]
    [InlineData("/citations/10009/texas-print", "/citations/{CitationRecordNumber:long}/texas-print")]
    [InlineData("/arrests/10007", "/arrests/{ArrestRecordNumber:long}")]
    [InlineData("/incidents/10005/arrests/10007", "/incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}")]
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
    public async Task The_case_list_address_is_not_found_to_a_role_that_reads_cases_but_not_incidents_and_recorded_so()
    {
        // Finding 12: a case shows its incident, so the classic list asked for incident.read as well as case.read, and its
        // row keeps both. A supervisor role an agency left without incident.read, in an agency of its own.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead)]);
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var client = await host.SignedInAsync(supervisor);

        var refused = await client.GetAsync("/cases?queue=tasks&x=query-marker");

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Null(refused.Headers.Location);
        Assert.Contains("Page not found", await refused.Content.ReadAsStringAsync());
        var row = Assert.Single(await host.AuditRowsForAsync(supervisor.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal((nameof(AuditKind.View), AuditOutcomes.Denied), (row.Category, row.Outcome));
        Assert.Equal("GET /cases", row.RequestName);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        // The row's own policies, never anything the request carried.
        Assert.Equal([Permissions.CaseRead, Permissions.IncidentRead], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("NotFound", payload.GetProperty("Refusal").GetString());
        Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
    }

    [Fact]
    public async Task A_role_that_reads_cases_but_not_incidents_is_refused_every_request_of_the_case_list()
    {
        // Finding 12: /app/cases asks for incident.read too now (web/src/features/cases/routes.test.ts), as the classic list
        // did. Behind it the requests decide alike: the session lists case.read without incident.read, and every request the
        // list sends is refused (RecordAccess.CanReadCases needs both), so no case, and nothing of its incident, reaches the
        // role, even with a case open in its agency.
        var agency = await NewAgencyAsync();
        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.ReportApprovalRequired,
            Modules.Records.Domain.Common.ReportApprovalTypes.None);
        // With the caseload's and the export's own permissions, so each is refused for incident.read alone.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead)
                .Union([Permissions.CaseSupervise, Permissions.RecordsExport])]);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var blind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var marker = $"Case marker {Guid.NewGuid():N}"[..24];
        var incident = await ApiRecords.CreateCompleteIncidentAsync(admin, marker);
        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incident}/open"));
        var opened = await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incident}/case"), HttpStatusCode.Created);
        var caseId = opened.GetProperty("summary").GetProperty("id").GetGuid();
        // The arrangement is real: the administrator reads the case in the open queue.
        Assert.Contains(caseId.ToString(), await (await admin.GetAsync("/api/v1/cases?queue=2")).Content.ReadAsStringAsync());

        var permissions = (await ApiRecords.JsonAsync(await blind.GetAsync("/api/v1/auth/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.CaseRead, permissions);
        Assert.Contains(Permissions.CaseSupervise, permissions);
        Assert.Contains(Permissions.RecordsExport, permissions);
        Assert.DoesNotContain(Permissions.IncidentRead, permissions);

        // Every request the React list sends (web/src/features/cases/api.ts): the counts, a queue page (GET /cases, or
        // POST /cases/search with typed text), My tasks, a supervisor's caseload and the CSV export. The administrator, who
        // reads incidents too, is answered each.
        static async Task<HttpResponseMessage[]> ListRequestsAsync(ApiClient client, string search) =>
        [
            await client.GetAsync("/api/v1/cases/counts"),
            await client.GetAsync("/api/v1/cases?queue=2"),
            await client.PostAsync("/api/v1/cases/search", new { queue = 2, search }),
            await client.GetAsync("/api/v1/cases/my-tasks"),
            await client.GetAsync("/api/v1/cases/caseload"),
            await client.PostAsync("/api/v1/cases/export", new { queue = 2 }),
        ];
        Assert.All(await ListRequestsAsync(admin, marker), r => Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage?.RequestUri} {r.StatusCode}"));

        foreach (var response in await ListRequestsAsync(blind, marker))
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(caseId.ToString(), body);
            Assert.DoesNotContain(marker, body);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await blind.GetAsync($"/api/v1/cases/{caseId}")).StatusCode);
    }

    [Fact]
    public async Task A_role_stored_with_location_write_but_not_location_read_is_refused_the_create_address_as_by_the_React_form()
    {
        // Finding 12: location.write is held only with location.read (roadmap 1.3, D34), so a role an agency stored with
        // write and no read holds neither. The create address's policy refuses it, as the classic page did; the session
        // lists neither, so /app/locations/new (which asks for location.write, web/src/features/locations/routes.test.ts)
        // refuses it too; and its create request is refused (LocationApiTests). An officer, who holds both, is sent on.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.LocationRead)]);
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync()));

        var permissions = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/auth/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.DoesNotContain(Permissions.LocationRead, permissions);
        Assert.DoesNotContain(Permissions.LocationWrite, permissions);

        // Locations are a core module, so the refusal is the role's (PageRefusal), as the classic page's was.
        var refused = await client.GetAsync("/locations/create");
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied", new Uri(Site, refused.Headers.Location!).AbsolutePath);
        var row = Assert.Single(await host.AuditRowsForAsync(writer.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal(("GET /locations/create", AuditOutcomes.Denied), (row.RequestName, row.Outcome));
        Assert.Equal("Role", JsonDocument.Parse(row.Payload).RootElement.GetProperty("Refusal").GetString());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsync("/api/v1/locations", new { streetAddress = "Write only", city = "Plano" })).StatusCode);

        var sent = await officer.GetAsync("/locations/create");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal("/app/locations/new", sent.Headers.Location?.OriginalString);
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
        var incident = ClassicRedirects.Rows.Single(r => r.Route == "/incidents/{IncidentRecordNumber:long}");
        Assert.Equal("/rms/app/incidents/by-number/42", ClassicRedirects.LocationOf(context.Request, incident, incident.Target));
        context.Request.QueryString = new QueryString("?autoModify=true&edit=%2F%2Fexample.org");
        Assert.Equal("/rms/app/incidents/by-number/42?edit=1", ClassicRedirects.LocationOf(context.Request, incident, incident.Target));
        Assert.Equal("/rms/super/jurisdictions", ClassicRedirects.LocationOf(context.Request, root, root.Target));
        Assert.Equal("/rms/app/start", ClassicRedirects.LocationOf(context.Request, root, root.Otherwise!));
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
