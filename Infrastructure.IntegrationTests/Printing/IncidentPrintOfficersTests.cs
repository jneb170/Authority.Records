using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Post-MVP item 1 (the Records Administrator review's L2): the incident print's front page says who answers for the report
/// (the reporting officer, with badge), who helped, who approved it and when, and whether it is cleared, beside who typed
/// it in. A report from before officers were named says the reporting officer is not named.
/// </summary>
public sealed class IncidentPrintOfficersTests : MasterIndexHarness
{
    private static readonly Guid Sergeant = Guid.NewGuid();

    private static Dictionary<string, string?> Front(RecordReport report) =>
        Assert.IsType<ReportFields>(report.Sections.Single(s => s.Code == PrintSections.Front).Blocks[0])
            .Fields.ToDictionary(f => f.Label, f => f.Value);

    private Task<RecordReport> PrintFrontAsync(Guid incidentId) => Send(new PrintIncidentReportCommand(incidentId, Sections: []));

    private async Task AddOfficersAsync(Guid incidentId, params Func<Incident, int, OfficerOfRecord>[] officers)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incidentId);
        db.OfficersOfRecord.AddRange(officers.Select((make, i) => make(incident, i)));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_front_page_names_the_officers_beside_who_entered_the_report()
    {
        UserNames[UserA] = "Pat Printer";
        var incidentId = await CreateIncidentAsync(open: false, number: "26-PRINTOFF1");
        var now = DateTime.UtcNow;
        await AddOfficersAsync(incidentId,
            (i, _) => OfficerOfRecord.ForUser(i, OfficerOfRecordRoles.Reporting, Sergeant, "Sam Sergeant", "S-9", 0, UserA, now),
            (i, _) => OfficerOfRecord.ForUser(i, OfficerOfRecordRoles.Assisting, UserA, "Pat Printer", null, 0, UserA, now),
            (i, _) => OfficerOfRecord.FromOtherAgency(i, "Tom Trooper", "Texas DPS", "T-5", 1, UserA, now));

        var front = Front(await PrintFrontAsync(incidentId));

        Assert.Equal("Sam Sergeant (#S-9)", front["Reporting officer"]);
        Assert.Equal("Pat Printer; Tom Trooper (#T-5), Texas DPS", front["Assisting officers"]);
        Assert.Equal("Pat Printer", front["Entered by"]);
        Assert.Equal("Not cleared", front["Clearance"]);
        Assert.False(front.ContainsKey("Approved by"));
    }

    [Fact]
    public async Task A_report_from_before_officers_were_named_says_the_reporting_officer_is_not_named()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTOFF2");

        var front = Front(await PrintFrontAsync(incidentId));

        Assert.Equal("Not named", front["Reporting officer"]);
        Assert.False(front.ContainsKey("Assisting officers"));
    }

    [Fact]
    public async Task An_approved_report_names_its_approver_and_when()
    {
        UserNames[Sergeant] = "Sam Sergeant";
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails { IncidentNum = "26-PRINTOFF3", LocalNum = "", Description = "Approved report" },
        });
        var review = incident.SubmitForReview(new UserModificationContext(UserA), 0, 0, TimeSpan.FromMinutes(10));
        incident.ApproveReport(review.Id, new UserModificationContext(Sergeant), ReportReviewPolicy.Defaults,
            new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()), [UserA], 0, null);
        await using (var db = CreateDb())
        {
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
        }

        var front = Front(await PrintFrontAsync(incident.Id));

        Assert.StartsWith("Sam Sergeant, ", front["Approved by"]);
    }

    [Fact]
    public async Task The_clearance_is_by_arrest_exceptional_or_not_shown_to_a_printer_who_cannot_read_arrests()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTOFF4");
        var arrest = new Arrest(JurisdictionId, AgencyA, null, new DateTime(2026, 6, 1, 10, 0, 0), "AR-PRINTOFF4", incidentId);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        await Send(new Modules.Records.Application.Arrests.Commands.LinkArrestToIncident.LinkArrestToIncidentCommand(arrest.Id, incidentId));

        Assert.Equal("Cleared by arrest", Front(await PrintFrontAsync(incidentId))["Clearance"]);

        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.ArrestRead).ToHashSet());
        Assert.Equal("Not shown", Front(await PrintFrontAsync(incidentId))["Clearance"]);
        ActWith(null);

        var cleared = await CreateIncidentAsync(number: "26-PRINTOFF5");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == cleared);
            incident.ClearExceptionally("B", new DateOnly(2026, 6, 3), conditionsConfirmed: true, null, null, new DateOnly(2026, 6, 10),
                new UserModificationContext(UserA), TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }

        Assert.StartsWith("Cleared exceptionally: ", Front(await PrintFrontAsync(cleared))["Clearance"]);
        Assert.EndsWith(", 06/03/2026", Front(await PrintFrontAsync(cleared))["Clearance"]);
    }
}
