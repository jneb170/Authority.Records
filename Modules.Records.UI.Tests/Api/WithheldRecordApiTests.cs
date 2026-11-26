using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainInvariants.IncidentClose;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Access review, roadmap 1.3, through the HTTP API over the real host: a record type the caller cannot read (its
/// module switched off, or its read permission not held) is withheld from what the API answers, refusals included. A
/// refusal does not say whether such records exist; a list the caller cannot read is refused rather than answered
/// empty. Each test uses an agency of its own, so switching a module off or editing a role touches nobody else.
/// </summary>
public sealed class WithheldRecordApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Closing_an_incident_with_unfinished_arrests_the_closer_cannot_read_names_neither_arrests_nor_how_many()
    {
        var agency = await NewAgencyAsync();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
        await CreateArrestAsync(officer, incidentId: id);
        await CreateArrestAsync(officer, incidentId: id);

        // While the closer can read arrests, the refusal names them and how many.
        var named = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/close"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.close.arrests.not_finalized", Problem.Code(named));
        Assert.Contains("2 arrest(s)", Detail(named));

        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        // The linked arrests still stop the close, but nothing in the answer is about arrests.
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/close"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(WithheldLinkedRecords.Code, Problem.Code(refused));
        Assert.Equal(WithheldLinkedRecords.Reason, Detail(refused));
        Assert.DoesNotContain("arrest", refused.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2", Detail(refused));
        Assert.Equal("Open", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_case_queue_export_is_refused_to_a_role_that_reads_cases_but_not_incidents()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records, Without(RoleNames.Records, Permissions.IncidentRead));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        // An empty file would say the agency has no open cases.
        var refused = await Problem.ReadAsync(await records.PostAsync("/api/v1/cases/export", new { queue = 2 }), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(refused));
        Assert.Contains("incidents", Detail(refused));
        Assert.Equal(0, await host.RecordOutputCountAsync(agency, RecordOutputs.CaseList));
    }

    [Fact]
    public async Task Personnel_without_admin_users_does_not_show_a_sign_in_name_standing_in_for_a_missing_name()
    {
        // An account with no name and no email is listed by its sign-in name, which is usually an email address too.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, [.. RolePermissions.For(RoleNames.Supervisor), Permissions.AdminOrg]);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var nameless = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.ClearUserNamesAsync(nameless.UserId);
        await ClearEmailAsync(nameless.UserId);

        var row = (await JsonAsync(await supervisor.GetAsync("/api/v1/personnel"))).EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == nameless.UserId);
        Assert.Equal("User without a name", row.GetProperty("displayName").GetString());
        Assert.DoesNotContain(nameless.Email, row.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Whoever manages users sees the sign-in name, as on the users page.
        var adminRow = (await JsonAsync(await admin.GetAsync("/api/v1/personnel"))).EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == nameless.UserId);
        Assert.Equal(nameless.Email, adminRow.GetProperty("displayName").GetString());
    }

    private static string? Detail(JsonElement problem) => problem.GetProperty("detail").GetString();

    private static string[] Without(string role, string permission) =>
        [.. RolePermissions.For(role).Where(p => p != permission)];

    /// <summary>Test arrangement: an account with no email, signed in by its user name (the test accounts' user name is their email).</summary>
    private async Task ClearEmailAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var id = userId.ToString();
        var user = await accounts.Users.SingleAsync(u => u.Id == id);
        user.Email = null;
        user.NormalizedEmail = null;
        await accounts.SaveChangesAsync();
    }

    /// <summary>A new agency whose reports open without review, as the host's own two agencies do.</summary>
    private async Task<Guid> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
