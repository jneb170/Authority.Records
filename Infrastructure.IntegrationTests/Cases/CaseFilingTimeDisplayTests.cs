using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// #134: the filing packet writes its times on the agency's <see cref="ConfigurationKeys.TimeDisplayFormat"/>
/// clock, as the agency's screens show them: 24-hour by default, 12-hour with AM or PM when the agency says so.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task The_filing_packet_writes_times_on_a_24_hour_clock_by_default()
    {
        var s = await FilingSetupAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var preview = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2} C[DS]T$"), preview.GeneratedAt);
        Assert.Equal("Central Time (America/Chicago)", preview.TimeZoneName); // a name that holds all year, since each time carries CST or CDT
        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2} C[DS]T$"), preview.Arrest!.ArrestedAt);
    }

    [Fact]
    public async Task The_filing_packet_writes_times_on_a_12_hour_clock_when_the_agency_says_so()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.TimeDisplayFormat, TimeDisplayFormats.Hour12));
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var preview = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{1,2}:\d{2} (AM|PM) C[DS]T$"), preview.GeneratedAt);
        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{1,2}:\d{2} (AM|PM) C[DS]T$"), preview.Arrest!.ArrestedAt);
    }

    [Fact]
    public async Task The_filing_packet_labels_each_time_with_the_zone_in_force_at_that_instant()
    {
        var s = await FilingSetupAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        // Noon Central on each side of daylight saving: 17:00 UTC is 12:00 CDT in July, 18:00 UTC is 12:00 CST in January.
        await Send(new LogCaseActivityCommand(s.CaseId, "Canvass", new DateTime(2026, 7, 15, 17, 0, 0, DateTimeKind.Utc), "Summer canvass."));
        await Send(new LogCaseActivityCommand(s.CaseId, "Canvass", new DateTime(2026, 1, 15, 18, 0, 0, DateTimeKind.Utc), "Winter canvass."));
        var preview = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Equal("07/15/2026 12:00 CDT", Assert.Single(preview.Activities, a => a.Summary == "Summer canvass.").PerformedAt);
        Assert.Equal("01/15/2026 12:00 CST", Assert.Single(preview.Activities, a => a.Summary == "Winter canvass.").PerformedAt);
        Assert.All(preview.Activities, a => Assert.Matches(new Regex(@" C[DS]T$"), a.PerformedAt));
    }

    [Fact]
    public async Task The_filing_packet_gives_the_offense_span_and_when_it_was_reported_in_the_incidents_zone()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            // Post-MVP item 2: from 02:47 to 02:58 CST, reported at 06:40 CST.
            var incident = await db.Incidents.SingleAsync(i => i.Id == s.Incident.Id);
            var context = new UserModificationContext(Sergeant);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, new DateTime(2026, 11, 10, 8, 47, 0, DateTimeKind.Utc),
                context, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"),
                new IncidentWhen(new DateTime(2026, 11, 10, 8, 58, 0, DateTimeKind.Utc), new DateTime(2026, 11, 10, 12, 40, 0, DateTimeKind.Utc)));
            incident.ReleaseLock(context);
            await db.SaveChangesAsync();
        }

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var preview = await Send(new ExportFilingPacketCommand(await StartFilingAsync(s), null));

        Assert.Equal(("11/10/2026 02:47 CST", "11/10/2026 02:58 CST", "11/10/2026 06:40 CST"),
            (preview.Offense.OccurredOn, preview.Offense.OccurredTo, preview.Offense.ReportedOn));
    }
}
