using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Post-MVP item 2, PR 2: where a report is read, it says when the incident occurred, from when to when where an end was
/// entered, and when the agency was told, each in the incident's own zone: the print's front page, the incident list's
/// export, and the date the search gives the incident.
/// </summary>
public sealed class IncidentWhenReadersTests : MasterIndexHarness
{
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>From 02:47 to 02:58 CST on 10 November 2026, reported at 06:40 CST.</summary>
    private static readonly DateTime From = new(2026, 11, 10, 8, 47, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 11, 10, 8, 58, 0, DateTimeKind.Utc);
    private static readonly DateTime Reported = new(2026, 11, 10, 12, 40, 0, DateTimeKind.Utc);

    private async Task SetTimesAsync(Guid incidentId, DateTime? from, DateTime? to, DateTime? reported)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        var context = new UserModificationContext(UserA);
        incident.AcquireLock(context, TimeSpan.FromMinutes(5));
        incident.UpdateDetails(incident.Details, from, context, Central, new IncidentWhen(to, reported));
        incident.ReleaseLock(context);
        await db.SaveChangesAsync();
    }

    private async Task<Dictionary<string, string?>> FrontAsync(Guid incidentId)
    {
        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: []));
        return Assert.IsType<ReportFields>(report.Sections.Single(s => s.Code == PrintSections.Front).Blocks[0])
            .Fields.ToDictionary(f => f.Label, f => f.Value);
    }

    [Fact]
    public async Task The_print_gives_the_span_and_when_it_was_reported()
    {
        var incidentId = await CreateIncidentAsync(number: "26-WHENPRT1");
        await SetTimesAsync(incidentId, From, To, Reported);

        var front = await FrontAsync(incidentId);

        Assert.Equal("11/10/2026 02:47 CST to 11/10/2026 02:58 CST", front["Occurred"]);
        Assert.Equal("11/10/2026 06:40 CST", front["Reported on"]);
    }

    [Fact]
    public async Task The_print_gives_a_start_alone_and_says_when_no_report_time_was_recorded()
    {
        var incidentId = await CreateIncidentAsync(number: "26-WHENPRT2");
        await SetTimesAsync(incidentId, From, to: null, reported: null);
        var undated = await CreateIncidentAsync(number: "26-WHENPRT3");

        var front = await FrontAsync(incidentId);
        var none = await FrontAsync(undated);

        Assert.Equal(("11/10/2026 02:47 CST", "Not recorded"), (front["Occurred"], front["Reported on"]));
        Assert.Equal(("Not recorded", "Not recorded"), (none["Occurred"], none["Reported on"]));
    }

    [Fact]
    public async Task The_incident_export_has_the_three_times_in_the_incidents_zone()
    {
        var incidentId = await CreateIncidentAsync(number: "26-WHENEXP1");
        await SetTimesAsync(incidentId, From, To, Reported);
        await CreateIncidentAsync(number: "26-WHENEXP2");

        var export = await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));
        var bytes = export.Content;
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        var header = lines[0].Split(',');
        var timed = lines.Single(l => l.Contains("26-WHENEXP1", StringComparison.Ordinal)).Split(',');
        var untimed = lines.Single(l => l.Contains("26-WHENEXP2", StringComparison.Ordinal)).Split(',');
        var at = Array.IndexOf(header, "Occurred from");
        Assert.Equal(["Occurred from", "Occurred to", "Reported on"], header[at..(at + 3)]);
        Assert.Equal(["2026-11-10 02:47", "2026-11-10 02:58", "2026-11-10 06:40"], timed[at..(at + 3)]);
        Assert.Equal(["", "", ""], untimed[at..(at + 3)]);
    }

    [Fact]
    public async Task The_search_dates_an_incident_on_its_own_day_and_by_its_report_time_when_the_occurrence_is_unknown()
    {
        // 23:30 CST on 10 November is already 11 November in UTC.
        var evening = await CreateIncidentAsync(number: "26-WHENSRC1");
        await SetTimesAsync(evening, new DateTime(2026, 11, 11, 5, 30, 0, DateTimeKind.Utc), to: null, reported: new DateTime(2026, 11, 11, 5, 45, 0, DateTimeKind.Utc));
        var reportedOnly = await CreateIncidentAsync(number: "26-WHENSRC2");
        await SetTimesAsync(reportedOnly, from: null, to: null, reported: new DateTime(2026, 11, 12, 5, 30, 0, DateTimeKind.Utc));

        DateOnly? DateOf(SearchAllResult result) => result.Groups.SelectMany(g => g.Items).Single().Date;

        Assert.Equal(new DateOnly(2026, 11, 10), DateOf(await Send(new SearchAllQuery("26-WHENSRC1"))));
        Assert.Equal(new DateOnly(2026, 11, 11), DateOf(await Send(new SearchAllQuery("26-WHENSRC2"))));
    }
}
