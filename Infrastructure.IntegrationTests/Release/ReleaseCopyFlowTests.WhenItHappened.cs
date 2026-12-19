using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Release;

public sealed partial class ReleaseCopyFlowTests
{
    [Fact]
    public async Task A_basic_information_copy_gives_the_span_it_occurred_in_and_when_it_was_reported()
    {
        // Post-MVP item 2: from 02:47 to 02:58 CST on 10 November 2026, reported at 06:40 CST.
        var report = await ReportAsync(("Complainantw", "Rhea", Adult, "ReportingParty"));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == report.IncidentId);
            var context = new UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, new DateTime(2026, 11, 10, 8, 47, 0, DateTimeKind.Utc),
                context, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"),
                new IncidentWhen(new DateTime(2026, 11, 10, 8, 58, 0, DateTimeKind.Utc), new DateTime(2026, 11, 10, 12, 40, 0, DateTimeKind.Utc)));
            incident.ReleaseLock(context);
            await db.SaveChangesAsync();
        }

        var copy = await WorkbenchAsync(await CopyAsync(report, ReleaseCopies.BasicInformation));

        Assert.Equal("11/10/2026 02:47 CST to 11/10/2026 02:58 CST", Element(copy, "incident.occurred").Value);
        Assert.Equal(ReleaseCopies.Included, Element(copy, "incident.occurred").Decision);
        Assert.Equal("11/10/2026 06:40 CST", Element(copy, "incident.reported-on").Value);
        Assert.Equal(ReleaseCopies.Included, Element(copy, "incident.reported-on").Decision);
    }
}
