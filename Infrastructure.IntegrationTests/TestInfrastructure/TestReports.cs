using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// A report for a test that needs only that it is there. Evidence, a hold on it and a release name their report with no foreign
/// key, and on PostgreSQL their save holds that report's row, so one that does not exist is refused (roadmap 1.20, D31).
/// </summary>
internal static class TestReports
{
    private static int _last;

    /// <summary>Saves an incident of <paramref name="agencyId"/>, and with it what else <paramref name="db"/> has to save; returns its id.</summary>
    public static async Task<Guid> SaveIncidentAsync(AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Details = new IncidentDetails { IncidentNum = $"RPT-{Interlocked.Increment(ref _last):D6}", LocalNum = "", Description = "", CFSNum = "" },
        });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }
}
