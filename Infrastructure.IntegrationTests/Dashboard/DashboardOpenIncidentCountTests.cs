using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Queries.GetDashboardCounts;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Infrastructure.IntegrationTests.Projections;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Dashboard;

/// <summary>
/// Issue #135: the "open" line under "New incidents" counted every Open incident in the agency, so it read
/// as if drafts or closed reports among the new ones were open. It now counts only the new incidents whose
/// status is Open, and the read-model rebuild gives the same answer.
/// </summary>
public sealed class DashboardOpenIncidentCountTests : ProjectionHarness
{
    [Fact]
    public async Task OpenCount_CountsOnlyNewIncidentsThatAreOpen()
    {
        await CreateIncidentAsync(RecordStatus.Open);
        await CreateIncidentAsync(RecordStatus.Open);
        await CreateIncidentAsync(RecordStatus.Open);
        await CreateIncidentAsync(RecordStatus.Draft);
        await CreateIncidentAsync(RecordStatus.Closed);
        var voided = await CreateIncidentAsync(RecordStatus.Open);
        await Send(new VoidIncidentCommand(voided, "Opened for the wrong call"));

        var counts = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-7)));
        Assert.Equal(6, counts.NewIncidents);
        Assert.Equal(3, counts.NewIncidentsOpen);

        await Send(new RebuildReadModelsCommand());

        // This harness has no audit interceptor, so the aggregates' CreatedAt (what the rebuild copies) is
        // unset; count from the start of time to check the statuses the rebuild writes.
        var rebuilt = await Send(new GetDashboardCountsQuery(DateTime.MinValue));
        Assert.Equal(6, rebuilt.NewIncidents);
        Assert.Equal(3, rebuilt.NewIncidentsOpen);
    }

    [Fact]
    public async Task OpenCount_LeavesOutOpenIncidentsCreatedBeforeTheWindow()
    {
        await CreateIncidentAsync(RecordStatus.Open);

        var counts = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddMinutes(5)));

        Assert.Equal(0, counts.NewIncidents);
        Assert.Equal(0, counts.NewIncidentsOpen);
    }

    private async Task<Guid> CreateIncidentAsync(RecordStatus status)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            Details = new IncidentDetails
            {
                IncidentNum = "26-" + Random.Shared.Next(100000, 999999),
                Description = "Dashboard count test incident",
                LocalNum = string.Empty,
            },
        });

        var context = new UserModificationContext(UserId);
        var policy = new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());
        if (status is RecordStatus.Open or RecordStatus.Closed)
            incident.Open(context, policy);
        if (status is RecordStatus.Closed)
            incident.Close(context, policy, force: true);

        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }
}
