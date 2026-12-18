using Authority.Records.Testing;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.4 PR 4c (CJIS AU-2, unsuccessful access attempts; found by PR 3's access review): a page's
/// <c>[Authorize]</c> policy refuses a signed-in user before any MediatR request runs, so the pipeline never saw it. The
/// authorization result handler writes a Denied row for it, over the real host.
/// </summary>
public sealed class PageRefusalAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_page_refused_by_its_policy_on_a_full_load_is_a_denied_row()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var refused = await client.GetAsync("/admin/logs");
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal((nameof(AuditKind.View), AuditOutcomes.Denied, "Warning"), (row.Category, row.Outcome, row.Severity));
        Assert.Equal("Admin.Logs", row.RequestName);
        Assert.Equal("Refused (no permission): page Admin.Logs.", row.Message);
        Assert.Equal(AuditSources.Web, row.Source);
        Assert.Equal(ApiTestHost.AgencyA, row.AgencyId);
        Assert.NotNull(row.SessionId);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal([Permissions.AuditRead], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Role", payload.GetProperty("Refusal").GetString());
    }

    [Fact]
    public async Task A_refused_pages_route_values_are_kept_scrubbed_and_never_its_query()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        // The picklist page's address (a classic redirect since classic retirement B5, under the page's admin.picklists) is
        // the one whose route value is text.
        await client.GetAsync("/admin/picklists/Eye%20Color%20123-45-6789?find=query-marker");

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
        Assert.Equal("GET /admin/picklists/{PicklistType}", row.RequestName);
        // The route value is kept as typed text, its SSN-shaped run scrubbed; the query is never kept.
        var ssnToken = Assert.Single(await host.Services.GetRequiredService<IAuditIdentifierTokenLookup>()
            .TokensForAsync(AuditIdentifier.SocialSecurityNumber, "123-45-6789", default));
        Assert.Equal($"Eye Color [SSN:{ssnToken}]", JsonDocument.Parse(row.Payload).RootElement.GetProperty("RouteValues").GetProperty("PicklistType").GetString());
        IdentifierLeakAssert.NotInJson(row.Payload, "6789"); // not a bare DoesNotContain: a payload's ids are random
        IdentifierLeakAssert.NotInText(row.Message + row.RequestName, "6789");
        Assert.DoesNotContain("query-marker", row.Payload + row.Message + row.RequestName);
    }

    [Fact]
    public async Task A_signed_out_visitor_sent_to_sign_in_writes_no_row()
    {
        // Nothing about the page was tried yet: the visitor is asked who they are.
        using var anonymous = host.NewClient();
        var before = await host.AuditRowsContainingAsync("page Admin.Logs.");

        var answer = await anonymous.GetAsync("/admin/logs");

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(before, await host.AuditRowsContainingAsync("page Admin.Logs."));
    }

    [Fact]
    public async Task A_page_the_user_may_open_writes_no_refusal()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        await client.GetAsync("/admin/logs");

        Assert.DoesNotContain(await host.AuditRowsForAsync(admin.UserId), r => r.EventType == PageRefusalAuditRecorder.EventType);
    }
}
