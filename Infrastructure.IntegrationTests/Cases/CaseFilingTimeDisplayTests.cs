using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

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

        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2}$"), preview.GeneratedAt);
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

        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{1,2}:\d{2} (AM|PM)$"), preview.GeneratedAt);
        Assert.Matches(new Regex(@"^\d{2}/\d{2}/\d{4} \d{1,2}:\d{2} (AM|PM) C[DS]T$"), preview.Arrest!.ArrestedAt);
    }
}
