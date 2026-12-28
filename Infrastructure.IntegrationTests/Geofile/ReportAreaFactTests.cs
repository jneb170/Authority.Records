using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Geofile;

/// <summary>
/// The statistics' own copy of each report's areas (roadmap 1.12 PR 6b, D24): written with the report, and again whenever the background job gives a
/// report another area, which no event of the report tells the statistics of.
/// </summary>
public sealed class ReportAreaFactTests : AreaFlowHarness
{
    private static readonly DateOnly Past = new(2025, 1, 1), Later = new(2025, 7, 1);

    protected override void ConfigureServices(IServiceCollection services) => services.AddScoped<IncidentFactory>();

    private async Task<Guid> ReportAsync(int month, Guid place)
    {
        var record = await Send(new CreateIncidentCommand(
            new IncidentDetails { IncidentNum = NextIncidentNumber("26-F"), LocalNum = string.Empty, Description = "Disturbance" },
            new DateTime(2025, month, 10, 18, 0, 0, DateTimeKind.Utc), LocationId: place));
        await using var db = CreateDb();
        var id = await db.Incidents.Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync();
        // Past Draft, as the statistics count a report.
        await SetStatusAsync(id, RecordStatus.Open);
        return id;
    }

    private async Task SetStatusAsync(Guid report, RecordStatus status)
    {
        await using var db = CreateDb();
        db.Entry(await db.Incidents.SingleAsync(i => i.Id == report)).Property(i => i.Status).CurrentValue = status;
        await db.SaveChangesAsync();
    }

    /// <summary>One pass of the statistics' worker, as the host runs it.</summary>
    private async Task RunFactsAsync(bool refresh = false)
    {
        var (user, agency, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await ReportFactsWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, refresh, default);
        ActAs(user, agency);
    }

    private async Task<List<(Guid Record, string? Code, string Method, bool Retro)>> FactsAsync()
    {
        await using var db = CreateDb();
        return (await db.ReportFactAreas.AsNoTracking().ToListAsync()).Select(a => (a.RecordId, a.AreaCode, a.Method, a.Retro)).Order().ToList();
    }

    private async Task<string?> CodeAsync(Guid report) => Assert.Single(await FactsAsync(), a => a.Record == report).Code;

    private async Task<List<Guid>> QueuedAsync()
    {
        await using var db = CreateDb();
        return await db.ReportFactsQueue.Select(q => q.RecordId).Distinct().OrderBy(id => id).ToListAsync();
    }

    [Fact]
    public async Task The_statistics_follow_every_way_in_which_a_report_is_given_an_area()
    {
        Guid west = await PlaceAsync("100", -96.75), nowhere = await PlaceAsync("300", null);
        // There before the layer: the job's first pass gives them their areas.
        Guid before = await ReportAsync(3, west), without = await ReportAsync(3, nowhere);
        var person = await CreateNameAsync("Sample", "Jordan", new DateTime(1988, 2, 2));
        var arrestNumber = await Send(new CreateArrestCommand(person, new DateTime(2025, 3, 11, 9, 0, 0), [], LocationId: west));
        var citationNumber = await Send(new CreateCitationCommand("Speeding", new DateTime(2025, 3, 12, 9, 0, 0), [], LocationId: west));
        await RunFactsAsync();
        Assert.Empty(await FactsAsync());
        Guid arrest, citation;
        await using (var db = CreateDb())
        {
            var arrested = await db.Arrests.SingleAsync(a => a.RecordNumber == arrestNumber);
            var cited = await db.Citations.SingleAsync(c => c.RecordNumber == citationNumber);
            db.Entry(arrested).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            db.Entry(cited).Property(c => c.IsIssued).CurrentValue = true;
            await db.SaveChangesAsync();
            (arrest, citation) = (arrested.Id, cited.Id);
        }

        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "a1", "a2"));
        await RunWorkerAsync();
        // Queued with the areas, so that no output for the public is prepared from the figures before them (1.21, D34).
        Assert.Equal(new[] { before, without, arrest, citation }.Order(), await QueuedAsync());
        await RunFactsAsync();
        Assert.Empty(await QueuedAsync());
        // In capitals, as a filter is compared with them.
        Assert.Equal(
            new (Guid, string?, string, bool)[]
            {
                (before, "A1", AreaAssignmentMethods.Polygon, false), (without, null, AreaAssignmentMethods.NoCoordinates, false),
                (arrest, "A1", AreaAssignmentMethods.Polygon, false), (citation, "A1", AreaAssignmentMethods.Polygon, false),
            }.Order(),
            await FactsAsync());

        // One written now has its areas from its own save.
        var after = await ReportAsync(8, west);
        await RunFactsAsync();
        Assert.Equal("A1", await CodeAsync(after));

        // A pass that changes nothing queues nothing.
        Memory = new();
        await RunWorkerAsync();
        Assert.Empty(await QueuedAsync());

        // The location is corrected: its reports are in the next beat, and the statistics after them.
        await Send(Versioned(new SaveLocationCommand(
            west, LocationKinds.Address, "Main St", "Plano", "100", Zip: "75074", Latitude: 33.05, Longitude: -96.65, CoordinateSource: "Gps")));
        await RunWorkerAsync();
        await RunFactsAsync();
        Assert.Equal(["A2", "A2"], new[] { await CodeAsync(before), await CodeAsync(after) });

        // New boundaries leave them, and a re-derive moves those of its days.
        await InForceAsync(layer, Later, Shapes(-96.8, "b1", "b2"));
        await RunWorkerAsync();
        Assert.Empty(await QueuedAsync());
        await Send(new RederiveAreaStampsCommand(layer, new(2025, 8, 1), new(2025, 8, 31), "The new beats began in July."));
        await RunWorkerAsync();
        await RunFactsAsync();
        Assert.Equal(["A2", "B2"], new[] { await CodeAsync(before), await CodeAsync(after) });

        // The areas go with the report.
        await SetStatusAsync(after, RecordStatus.Draft);
        await Send(new SoftDeleteIncidentCommand(after));
        await RunFactsAsync();
        Assert.DoesNotContain(await FactsAsync(), a => a.Record == after);
    }

    /// <summary>An order carried out by an older program, after a rollback, takes the report and leaves its areas, which it does not know.</summary>
    [Theory]
    [InlineData(ReportFactRecordTypes.Incident)]
    [InlineData(ReportFactRecordTypes.Arrest)]
    [InlineData(ReportFactRecordTypes.Citation)]
    public async Task The_areas_of_a_report_that_is_gone_altogether_go_with_the_next_refresh(string type)
    {
        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "101"));
        var there = await ReportAsync(3, await PlaceAsync("100", -96.75));
        await RunFactsAsync();
        await using (var db = CreateDb())
        {
            db.ReportFactAreas.Add(new()
            {
                RecordId = Guid.NewGuid(), LayerId = layer, RecordType = type, JurisdictionId = JurisdictionId, AgencyId = AgencyA,
                AreaCode = "101", Method = AreaAssignmentMethods.Polygon,
            });
            await db.SaveChangesAsync();
        }

        await RunFactsAsync(refresh: true);
        await RunFactsAsync();
        Assert.Equal([there], (await FactsAsync()).Select(a => a.Record));
    }

    [Fact]
    public async Task An_agency_is_told_of_its_own_reports_areas_alone_and_only_those_who_read_locations_are()
    {
        var place = await PlaceAsync("100", -96.75);
        var ours = await LayerAsync();
        await InForceAsync(ours, Past, Shapes(-96.8, "101"));
        var mine = await ReportAsync(3, place);
        ActAs(UserB, AgencyB);
        var theirs = await LayerAsync();
        await InForceAsync(theirs, Past, Shapes(-96.8, "B7"));
        var other = await ReportAsync(3, place);
        await RunFactsAsync();
        ActAs(UserA, AgencyA);
        await RunFactsAsync();

        Assert.Equal([(mine, "101", AreaAssignmentMethods.Polygon, false)], await FactsAsync());
        await using (var db = CreateDb())
        {
            Assert.Equal([mine], await db.AreasIn(db.Access, ours).Select(a => a.RecordId).ToListAsync());
            Assert.Empty(await db.AreasIn(db.Access, theirs).ToListAsync());
        }
        ActAs(UserB, AgencyB);
        Assert.Equal([(other, "B7", AreaAssignmentMethods.Polygon, false)], await FactsAsync());

        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string>([Permissions.IncidentRead, Permissions.ReportsRun]));
        await using var reader = CreateDb();
        Assert.Empty(await reader.AreasIn(reader.Access, ours).ToListAsync());
    }
}
