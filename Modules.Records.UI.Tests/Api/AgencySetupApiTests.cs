using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Agency setup from the defaults through the HTTP API (roadmap 1.26), over the real host: only a jurisdiction admin (an
/// Admin with no agency of their own) may set one up, the agency it creates works on defaults alone, and an agency of
/// another jurisdiction is not found.
/// </summary>
public sealed class AgencySetupApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly object Body = new { name = "Setup Test PD", code = "", state = "TX", timeZoneId = "America/Chicago" };

    private static object NewAgency(string code) => new { name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago" };

    private static string Code() => "T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    [Fact]
    public async Task A_jurisdiction_admin_sets_up_an_agency_in_which_a_report_is_created_and_opened_on_defaults()
    {
        using var jurisdictionAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));

        var defaults = await JsonAsync(await jurisdictionAdmin.GetAsync("/api/v1/agencies/setup-defaults"));
        var fields = defaults.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("field").GetString()!);
        Assert.Equal(["state", "timeZoneId", "timeDisplayFormat", "incidentFormat", "arrestFormat", "citationFormat"], fields.Keys);
        Assert.True(fields["state"].GetProperty("required").GetBoolean());
        Assert.Equal(ConfigurationKeys.DefaultTimeZoneId, fields["timeZoneId"].GetProperty("defaultValue").GetString());
        Assert.NotEmpty(defaults.GetProperty("stillToAdd").EnumerateArray());

        var code = Code();
        var setUp = await JsonAsync(await jurisdictionAdmin.PostAsync("/api/v1/agencies", NewAgency(code)), HttpStatusCode.Created);
        var agencyId = setUp.GetProperty("agencyId").GetGuid();
        Assert.Equal(code, setUp.GetProperty("code").GetString());
        Assert.Contains(ConfigurationKeys.AgencyState,
            setUp.GetProperty("defaults").GetProperty("settingsWritten").EnumerateArray().Select(s => s.GetString()));

        using (var scope = host.Services.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var agency = await auth.Agencies.AsNoTracking().SingleAsync(a => a.Id == agencyId);
            Assert.True(agency.IsActive);
            Assert.Equal(ApiTestHost.JurisdictionId, agency.JurisdictionId);
        }

        // On defaults only: the report is reviewed before it opens.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyId));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }));
        Assert.Equal("Open", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());

        // Applying the defaults again writes nothing.
        var again = await JsonAsync(await jurisdictionAdmin.PostAsync($"/api/v1/agencies/{agencyId}/apply-defaults",
            new { state = "OK", timeZoneId = "America/Denver" }));
        Assert.Empty(again.GetProperty("settingsWritten").EnumerateArray());
        Assert.Empty(again.GetProperty("picklistsSeeded").EnumerateArray());
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    public async Task An_agency_user_may_not_set_up_an_agency(string role)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/agencies/setup-defaults")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/agencies", NewAgency(Code()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsync($"/api/v1/agencies/{ApiTestHost.AgencyA}/apply-defaults", new { state = "TX", timeZoneId = "America/Chicago" })).StatusCode);
    }

    [Fact]
    public async Task A_refused_value_or_a_used_code_is_a_400_under_its_field()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));

        var refused = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies",
            new { name = "Bad", code = Code(), state = "TX", timeZoneId = "Mars/Olympus", timeDisplayFormat = "25h" }), HttpStatusCode.BadRequest);
        var errors = refused.GetProperty("errors");
        Assert.StartsWith("Time zone", errors.GetProperty(ConfigurationKeys.TimeZoneId)[0].GetString());
        Assert.StartsWith("Clock", errors.GetProperty(ConfigurationKeys.TimeDisplayFormat)[0].GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/agencies", Body)).StatusCode);

        var code = Code();
        await JsonAsync(await client.PostAsync("/api/v1/agencies", NewAgency(code)), HttpStatusCode.Created);
        var duplicate = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies", NewAgency(code.ToLowerInvariant())), HttpStatusCode.BadRequest);
        Assert.Contains("already uses the code", duplicate.GetProperty("errors").GetProperty("Code")[0].GetString());
    }

    [Fact]
    public async Task An_agency_of_another_jurisdiction_is_not_found()
    {
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty, jurisdictionId: Guid.NewGuid()));
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var agencyId = (await JsonAsync(await client.PostAsync("/api/v1/agencies", NewAgency(Code())), HttpStatusCode.Created))
            .GetProperty("agencyId").GetGuid();

        var problem = await Problem.ReadAsync(await elsewhere.PostAsync($"/api/v1/agencies/{agencyId}/apply-defaults",
            new { state = "TX", timeZoneId = "America/Chicago" }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(problem));
    }

    [Fact]
    public async Task Setting_up_without_the_antiforgery_token_is_refused()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var response = await client.SendAsync(HttpMethod.Post, "/api/v1/agencies", NewAgency(Code()), withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }
}
