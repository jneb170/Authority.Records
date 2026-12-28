using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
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

    /// <summary>
    /// The front page says "Not shown" for the clearance when an arrest the printer may not open could clear the report (roadmap 1.3), but
    /// never for a sealed one (roadmap 1.20; 3.3 D25): that would say that there is one. Its custodian of records reads what is so.
    /// </summary>
    [Fact]
    public async Task A_report_with_a_sealed_arrest_prints_as_one_that_no_arrest_clears()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTOFF3");
        var arrested = await CreateNameAsync("ARRESTED", "LEE", new DateTime(1980, 1, 1));
        long number;
        Guid arrestId;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(arrested, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Unspecified), [number], "AR-26-PRINT3"));
        await using (var db = CreateDb())
        {
            arrestId = await db.Arrests.Where(a => a.NameId == arrested).Select(a => a.Id).SingleAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrestId, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        async Task<string?> ClearanceAsync() => Front(await PrintFrontAsync(incidentId))["Clearance"];
        void AsPrinter()
        {
            ActAs(UserB, AgencyA);
            ActWith(Permissions.All.Except([Permissions.RestrictedSensitive, Permissions.RestrictedSealed]).ToHashSet());
        }
        AsPrinter();
        Assert.Equal("Not shown", await ClearanceAsync());
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);
        Assert.Equal("Not cleared", await ClearanceAsync());
        ActWith(Permissions.All.ToHashSet());
        Assert.Equal("Cleared by arrest", await ClearanceAsync());
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId, sealedNow: false);
        AsPrinter();
        Assert.Equal("Not shown", await ClearanceAsync());
    }

    [Fact]
    public async Task A_report_from_before_officers_were_named_says_the_reporting_officer_is_not_named()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTOFF2");

        var front = Front(await PrintFrontAsync(incidentId));

        Assert.Equal("Not named", front["Reporting officer"]);
        Assert.False(front.ContainsKey("Assisting officers"));
    }

    /// <summary>A report <see cref="Sergeant"/> approved, then (when <paramref name="amended"/>) changed after approval.</summary>
    private async Task<Guid> ApprovedReportAsync(string number, bool amended = false, bool reapprovalRequired = true)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Approved report" },
        });
        var review = incident.SubmitForReview(new UserModificationContext(UserA), 0, 0, TimeSpan.FromMinutes(10));
        incident.ApproveReport(review.Id, new UserModificationContext(Sergeant), ReportReviewPolicy.Defaults,
            new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()), [UserA], 0, null);
        if (amended)
        {
            incident.StartAmendment(new UserModificationContext(UserA), "Corrected the description", TimeSpan.FromMinutes(10));
            incident.NoteAmendmentChange(UserA, requiresReapproval: reapprovalRequired);
        }
        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    [Fact]
    public async Task An_approved_report_names_its_approver_and_when()
    {
        UserNames[Sergeant] = "Sam Sergeant";
        var incidentId = await ApprovedReportAsync("26-PRINTOFF3");

        var front = Front(await PrintFrontAsync(incidentId));

        Assert.StartsWith("Sam Sergeant, ", front["Approved by"]);
        Assert.False(front.ContainsKey("Last approved by"));
    }

    [Theory]
    [InlineData(true, "26-PRINTOFF6")]
    [InlineData(false, "26-PRINTOFF7")] // the default amendment mode: audited, the report stays Approved
    public async Task A_report_changed_since_its_approval_never_prints_as_approved(bool reapprovalRequired, string number)
    {
        UserNames[Sergeant] = "Sam Sergeant";
        var incidentId = await ApprovedReportAsync(number, amended: true, reapprovalRequired);

        var front = Front(await PrintFrontAsync(incidentId));

        Assert.False(front.ContainsKey("Approved by"));
        Assert.StartsWith("Sam Sergeant, ", front["Last approved by"]);
        Assert.EndsWith(" (changed since)", front["Last approved by"]);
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

        // An arrest a restriction hides from the printer neither clears the report nor leaves it "Not cleared" on the print.
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrest.Id, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest,
                RecordRestrictions.Sensitive, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        Assert.Equal("Cleared by arrest", Front(await PrintFrontAsync(incidentId))["Clearance"]);
        var before = Acting;
        ActAs(UserB, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).ToHashSet());
        Assert.Equal("Not shown", Front(await PrintFrontAsync(incidentId))["Clearance"]);
        ActAs(before.UserId, before.AgencyId);
        ActWith(before.Permissions);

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
