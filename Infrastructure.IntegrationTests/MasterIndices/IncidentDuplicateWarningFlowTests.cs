using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The possible-duplicate warning on incident create (roadmap 2.7) through the real pipeline and
/// SQLite: incidents created and edited with the application's commands, filtered by the global
/// tenant, agency and soft-delete filters.
/// </summary>
public sealed class IncidentDuplicateWarningFlowTests : MasterIndexHarness
{
    private static readonly DateTime Evening = new(2026, 11, 20, 1, 30, 0, DateTimeKind.Utc);

    /// <summary>A draft created as the harness does, then given its CFS number, location and time by the page save command.</summary>
    private async Task<(Guid Id, long RecordNumber)> CreateAsync(string cfs, Guid? location = null, DateTime? occurred = null)
    {
        var number = "26-" + Random.Shared.Next(100000, 999999);
        var id = await CreateIncidentAsync(open: false, number: number);
        var details = new IncidentDetails { IncidentNum = number, LocalNum = "", CFSNum = cfs, Description = "Disturbance" };
        await Send(new SaveIncidentPageCommand(id, details, location, occurred));
        var incident = await Send(new GetIncidentByIdQuery(id));
        return (id, incident!.RecordNumber);
    }

    [Fact]
    public async Task SecondReportOfTheSameCall_IsFlaggedByCfsNumber()
    {
        var first = await CreateAsync("CFS-26-118842");

        var match = Assert.Single(await Send(new FindPossibleDuplicateIncidentsQuery("cfs-26-118842")));

        Assert.Equal(first.RecordNumber, match.RecordNumber);
        Assert.True(match.SameCfsNumber);
        Assert.Equal(nameof(RecordStatus.Draft), match.Status);
    }

    [Fact]
    public async Task SameLocationWithinTheWindow_IsFlagged_WithItsAddress()
    {
        var location = await CreateLocationAsync("Elm St", "Austin");
        var first = await CreateAsync("", location, Evening);

        var match = Assert.Single(await Send(new FindPossibleDuplicateIncidentsQuery(null, location, Evening.AddMinutes(25))));

        Assert.Equal(first.Id, match.IncidentId);
        Assert.True(match.SameLocationNearTime);
        Assert.Equal(25, match.MinutesApart);
        Assert.Equal("100 Elm St, Austin", match.Location);
        Assert.Empty(await Send(new FindPossibleDuplicateIncidentsQuery(null, location, Evening.AddHours(2))));
    }

    [Fact]
    public async Task TheAgencysWindowSetting_Widens_TheCheck()
    {
        var location = await CreateLocationAsync();
        await CreateAsync("", location, Evening);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.IncidentDuplicateWindowMinutes, "180"));
            await db.SaveChangesAsync();
        }

        Assert.Single(await Send(new FindPossibleDuplicateIncidentsQuery(null, location, Evening.AddHours(2))));
    }

    [Fact]
    public async Task AnotherAgencysReport_IsNotShown()
    {
        var location = await CreateLocationAsync();
        await CreateAsync("CFS-SHARED", location, Evening);

        ActAs(UserB, AgencyB);

        Assert.Empty(await Send(new FindPossibleDuplicateIncidentsQuery("CFS-SHARED", location, Evening)));
    }

    [Fact]
    public async Task DeletedDraft_IsNotShown()
    {
        var draft = await CreateAsync("CFS-DEL");
        await Send(new SoftDeleteIncidentCommand(draft.Id));

        Assert.Empty(await Send(new FindPossibleDuplicateIncidentsQuery("CFS-DEL")));
    }

    [Fact]
    public async Task TheIncidentBeingEdited_IsNotItsOwnDuplicate()
    {
        var location = await CreateLocationAsync();
        var self = await CreateAsync("CFS-SELF", location, Evening);

        Assert.Empty(await Send(new FindPossibleDuplicateIncidentsQuery("CFS-SELF", location, Evening, self.Id)));
    }
}
