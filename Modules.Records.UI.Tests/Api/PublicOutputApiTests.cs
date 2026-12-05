using System.Net;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The media blotter and public statistics over HTTP (roadmap 1.21 PR 9) against the real host: prepared by Command, read and
/// issued by a second person, the stored PDF downloaded as it left; the refusals (401, 403 naming the permission or for a
/// preparer outside the agency's roles, 400 without the antiforgery token, 422 reports.separation, 409 concurrency); and the
/// audit row each step writes: the prepare a List naming every record on the blotter, statistics a Report naming none with
/// the figures it suppressed, the issue and every download an Export naming the blotter's records.
/// </summary>
public sealed class PublicOutputApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_blotter_is_prepared_read_and_issued_by_a_second_person_and_each_step_is_audited()
    {
        var agency = await NewAgencyAsync();
        var writer = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var preparerAccount = await host.CreateUserAsync(RoleNames.Command, agency);
        var issuerAccount = await host.CreateUserAsync(RoleNames.Command, agency);
        using var supervisor = await host.SignedInAsync(writer);
        using var preparer = await host.SignedInAsync(preparerAccount);
        using var issuer = await host.SignedInAsync(issuerAccount);
        var incident = await BurglaryAsync(supervisor, writer);
        await host.BuildReportFactsAsync();
        var date = Today();

        var prepared = await JsonAsync(await preparer.PostAsync("/api/v1/reports/public-outputs/prepared/blotter", new { date }));
        var id = prepared.GetProperty("id").GetGuid();
        var version = prepared.GetProperty("version").GetString();
        var row = prepared.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("recordId").GetGuid() == incident);
        Assert.Equal("Full", row.GetProperty("treatment").GetString());
        Assert.Equal("Burglary/Breaking & Entering", row.GetProperty("printed").GetProperty("what").GetString());
        Assert.Equal(0, prepared.GetProperty("leftOut").GetInt32());
        Assert.False(prepared.GetProperty("mayIssue").GetBoolean());

        var prepareRow = Assert.Single(await host.AuditRowsForAsync(preparerAccount.UserId), r => r.RequestName == "PrepareMediaBlotterCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.List.ToString()), (prepareRow.Outcome, prepareRow.Category));
        Assert.Contains(await NamedAsync(prepareRow), s => s == ("Incident", incident));

        // The issuer reads what was prepared before issuing it (D40), audited as a view naming the blotter's records.
        var read = await JsonAsync(await issuer.GetAsync($"/api/v1/reports/public-outputs/prepared/{id}"));
        Assert.Equal("MediaBlotter", read.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("blotter").GetProperty("leftOut").ValueKind);
        Assert.True(read.GetProperty("blotter").GetProperty("mayIssue").GetBoolean());
        var viewRow = Assert.Single(await host.AuditRowsForAsync(issuerAccount.UserId), r => r.RequestName == "GetPreparedPublicOutputQuery");
        Assert.Contains(await NamedAsync(viewRow), s => s == ("Incident", incident));
        var waiting = await JsonAsync(await issuer.GetAsync("/api/v1/reports/public-outputs/prepared"));
        Assert.Contains(waiting.EnumerateArray(), p => p.GetProperty("id").GetGuid() == id && p.GetProperty("mayIssue").GetBoolean());

        // Its preparer may not issue it (D40); an issue against an older version is a 409.
        var separation = await preparer.PostAsync($"/api/v1/reports/public-outputs/prepared/{id}/issue", new { expectedVersion = version });
        Assert.Equal("reports.separation", Problem.Code(await Problem.ReadAsync(separation, HttpStatusCode.UnprocessableEntity)));
        var stale = await issuer.PostAsync($"/api/v1/reports/public-outputs/prepared/{id}/issue", new { expectedVersion = Guid.NewGuid() });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
        // Each refused issue names the prepared output it tried to issue: an Export keeps no criteria, so nothing else would.
        var separationRow = Assert.Single(await host.AuditRowsForAsync(preparerAccount.UserId), r => r.RequestName == "IssuePublicOutputCommand");
        Assert.Equal((AuditOutcomes.Rejected, "PublicOutput", id), (separationRow.Outcome, separationRow.RecordType, separationRow.AggregateId));
        var staleRow = Assert.Single(await host.AuditRowsForAsync(issuerAccount.UserId), r => r.RequestName == "IssuePublicOutputCommand");
        Assert.Equal((AuditOutcomes.Rejected, "PublicOutput", id), (staleRow.Outcome, staleRow.RecordType, staleRow.AggregateId));

        var issued = await JsonAsync(await issuer.PostAsync($"/api/v1/reports/public-outputs/prepared/{id}/issue", new { expectedVersion = version }));
        var issuedId = issued.GetProperty("id").GetGuid();
        Assert.StartsWith("P-", issued.GetProperty("outputNumber").GetString());
        // The stale attempt above is its own refused row; the issue's row is the one that succeeded.
        var issueRow = Assert.Single(await host.AuditRowsForAsync(issuerAccount.UserId),
            r => r.RequestName == "IssuePublicOutputCommand" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Export.ToString()), (issueRow.Outcome, issueRow.Category));
        // It names the prepared output asked for first, then the output that left and the records it holds.
        Assert.Equal(("PublicOutput", id), (issueRow.RecordType, issueRow.AggregateId));
        Assert.Equal(new[] { ("Incident", incident), ("PublicOutput", id), ("PublicOutput", issuedId) }.Order(), (await NamedAsync(issueRow)).Order());
        Assert.Contains(await host.AuditRowsForAsync(issuerAccount.UserId), r => r.Message.StartsWith("Media blotter prepared for release (PDF, 1 row): Media blotter for ", StringComparison.Ordinal));
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, RecordOutputs.MediaBlotter));

        // The stored PDF, as it left, and every download audited as an Export naming the blotter's records.
        var file = await issuer.GetAsync($"/api/v1/reports/issued/{issuedId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
        var bytes = await file.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(issued.GetProperty("sha256").GetString(), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        Assert.Equal(bytes, await (await preparer.GetAsync($"/api/v1/reports/issued/{issuedId}/file")).Content.ReadAsByteArrayAsync());
        var download = Assert.Single(await host.AuditRowsForAsync(preparerAccount.UserId), r => r.RequestName == "GetIssuedPublicOutputFileQuery");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Export.ToString()), (download.Outcome, download.Category));
        Assert.Equal([("Incident", incident), ("PublicOutput", issuedId)], (await NamedAsync(download)).Order());

        // A refused download, and one of another agency's output, each name the output asked for: never a successful
        // export of nothing. A Supervisor does not hold reports.public.
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync($"/api/v1/reports/issued/{issuedId}/file")).StatusCode);
        var refused = Assert.Single(await host.AuditRowsForAsync(writer.UserId), r => r.RequestName == "GetIssuedPublicOutputFileQuery");
        Assert.Equal((AuditOutcomes.Denied, "PublicOutput", issuedId), (refused.Outcome, refused.RecordType, refused.AggregateId));
        var outsiderAccount = await host.CreateUserAsync(RoleNames.Command, await NewAgencyAsync());
        using (var outsider = await host.SignedInAsync(outsiderAccount))
        {
            var elsewhere = await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/reports/issued/{issuedId}/file"), HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(elsewhere));
            Assert.DoesNotContain(issued.GetProperty("outputNumber").GetString()!, elsewhere.GetRawText());
        }
        var notFound = Assert.Single(await host.AuditRowsForAsync(outsiderAccount.UserId), r => r.RequestName == "GetIssuedPublicOutputFileQuery");
        Assert.Equal((AuditOutcomes.NotFound, AuditKind.Export.ToString()), (notFound.Outcome, notFound.Category));
        Assert.Equal([("PublicOutput", issuedId)], await NamedAsync(notFound));
        var list = await JsonAsync(await issuer.GetAsync("/api/v1/reports/issued"));
        Assert.Contains(list.EnumerateArray(), i => i.GetProperty("id").GetGuid() == issuedId);

        // A second prepare moments later stores another output, so it is its own row, never coalesced with the first.
        Assert.Equal(HttpStatusCode.OK, (await preparer.PostAsync("/api/v1/reports/public-outputs/prepared/blotter", new { date })).StatusCode);
        Assert.Equal(2, (await host.AuditRowsForAsync(preparerAccount.UserId)).Count(r => r.RequestName == "PrepareMediaBlotterCommand"));
    }

    [Fact]
    public async Task Public_statistics_are_audited_as_a_report_naming_no_record_and_a_suppressed_value_never_leaves()
    {
        var agency = await NewAgencyAsync();
        var preparerAccount = await host.CreateUserAsync(RoleNames.Command, agency);
        using var preparer = await host.SignedInAsync(preparerAccount);
        await host.BuildReportFactsAsync();
        var year = Today().Year - 1;

        var tables = await JsonAsync(await preparer.GetAsync("/api/v1/reports/public-outputs/tables"));
        Assert.Contains(tables.EnumerateArray(), t => t.GetProperty("key").GetString() == "victims-by-sex");

        var prepared = await JsonAsync(await preparer.PostAsync("/api/v1/reports/public-outputs/prepared/statistics",
            new { table = "victims-by-sex", period = "Year", start = $"{year}-01-01" }));
        var table = prepared.GetProperty("table");
        Assert.Equal("victims-by-sex", table.GetProperty("table").GetString());
        Assert.All(table.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("cells").EnumerateArray()),
            c => Assert.True(c.GetProperty("suppression").GetString() == "None" || c.GetProperty("value").ValueKind == JsonValueKind.Null));
        Assert.False(prepared.TryGetProperty("recordsCounted", out _));

        var row = Assert.Single(await host.AuditRowsForAsync(preparerAccount.UserId), r => r.RequestName == "PreparePublicStatisticsCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Report.ToString()), (row.Outcome, row.Category));
        Assert.Empty(await NamedAsync(row));

        // A month is not a period a demographic table is issued for (D41).
        var month = await preparer.PostAsync("/api/v1/reports/public-outputs/prepared/statistics",
            new { table = "victims-by-sex", period = "Month", start = $"{year}-01-01" });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(month, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var commandAccount = await host.CreateUserAsync(RoleNames.Command, agency);
        using var command = await host.SignedInAsync(commandAccount);
        await host.BuildReportFactsAsync();

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/reports/public-outputs/prepared")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/reports/issued")).StatusCode);

        // reports.public is restricted access: a supervisor does not hold it.
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync("/api/v1/reports/public-outputs/prepared")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await supervisor.PostAsync("/api/v1/reports/public-outputs/prepared/blotter", new { date = Today() })).StatusCode);

        var withoutToken = await command.SendAsync(HttpMethod.Post, "/api/v1/reports/public-outputs/prepared/blotter", new { date = Today() }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));

        // A role that lacks restricted.sensitive cannot prepare, and the refusal names it (an agency of its own: the roles are
        // read once per agency).
        var edited = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(edited, RoleNames.Command,
            RolePermissions.For(RoleNames.Command).Where(p => p != Permissions.RestrictedSensitive).ToList());
        using var lacking = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, edited));
        var needs = await Problem.ReadAsync(await lacking.PostAsync("/api/v1/reports/public-outputs/prepared/blotter", new { date = Today() }),
            HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(needs));
        Assert.Equal(Permissions.RestrictedSensitive, needs.GetProperty("permission").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await command.GetAsync($"/api/v1/reports/public-outputs/prepared/{Guid.NewGuid()}")).StatusCode);
        // An issued output that does not exist: a 404, audited as not found and naming the id asked for.
        var unknown = Guid.NewGuid();
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await command.GetAsync($"/api/v1/reports/issued/{unknown}/file"),
            HttpStatusCode.NotFound)));
        var missing = Assert.Single(await host.AuditRowsForAsync(commandAccount.UserId), r => r.RequestName == "GetIssuedPublicOutputFileQuery");
        Assert.Equal((AuditOutcomes.NotFound, "PublicOutput", unknown), (missing.Outcome, missing.RecordType, missing.AggregateId));
        var unprepared = Guid.NewGuid();
        await Problem.ReadAsync(await command.PostAsync($"/api/v1/reports/public-outputs/prepared/{unprepared}/issue",
            new { expectedVersion = Guid.NewGuid() }), HttpStatusCode.NotFound);
        var notPrepared = Assert.Single(await host.AuditRowsForAsync(commandAccount.UserId), r => r.RequestName == "IssuePublicOutputCommand");
        Assert.Equal((AuditOutcomes.NotFound, "PublicOutput", unprepared), (notPrepared.Outcome, notPrepared.RecordType, notPrepared.AggregateId));
    }

    // ---------------------------------------------------------------------------------------------

    private static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    /// <summary>A complete incident with a burglary, opened now, so it is on today's blotter.</summary>
    private async Task<Guid> BurglaryAsync(ApiClient supervisor, TestAccount writer)
    {
        var incident = await CreateCompleteIncidentAsync(supervisor);
        await host.SendAsAsync(writer, new SaveIncidentOffenseCommand(incident, null, "220", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C",
            OffenderSuspectedOfUsing = ["N"],
            BiasMotivations = ["88"],
            LocationType = "20",
        }));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incident}/open"));
        return incident;
    }

    private async Task<List<(string Type, Guid Id)>> NamedAsync(Modules.Records.Application.ReadModels.AuditLogReadModel row)
    {
        var listed = await host.AuditSubjectsAsync(row.Id);
        if (listed.Count > 0)
            return listed.Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        return row.AggregateId == Guid.Empty ? [] : [(row.RecordType, row.AggregateId)];
    }

    private async Task<Guid> NewAgencyAsync()
    {
        // Reports open without review, so a test can open one directly.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
