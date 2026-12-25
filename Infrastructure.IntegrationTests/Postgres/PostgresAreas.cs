using System.Text;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Common;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>An agency's layer of beats for the PostgreSQL tests of what is counted and printed by area (roadmap 1.12 PR 6b).</summary>
internal static class PostgresAreas
{
    /// <summary>
    /// A layer called "Beats" with one GeoJSON file's areas in force since 2020 (their codes and names in the properties <c>C</c> and <c>N</c>), and the
    /// background job's first pass over the agency's reports.
    /// </summary>
    public static async Task<Guid> LayerAsync(PostgresTestDatabase database, bool usableInPublicOutputs, string geoJson)
    {
        var tenant = new Loader(database.TenantId, database.AgencyId);
        var users = new TestUserNames(new Dictionary<Guid, string>());
        var clock = new AgencyWallClock(new CentralTime(), tenant);
        await using var db = database.CreateAppContext();
        var layer = (await new CreateAreaLayerHandler(db, tenant, clock).Handle(new(AreaLayerKinds.Beat, "Beats", null, usableInPublicOutputs), default)).Id;
        var draft = await new ImportAreaVersionHandler(db, tenant, new TestCurrentUser(), users, clock).Handle(
            new(layer, new(2020, 1, 1), AreaFileFormats.GeoJson, "beats.geojson", Encoding.UTF8.GetBytes(geoJson), "C", "N"), default);
        await new ActivateAreaVersionHandler(db, tenant, users, clock).Handle(new(layer, draft.Version.Id), default);
        await using var job = database.CreateAppContext();
        Assert.Empty((await AreaWork.RunAsync(job, database.TenantId, DateTime.UtcNow, new AreaWorkMemory(), default)).Failures);
        return layer;
    }

    /// <summary>The administrator who loads the file.</summary>
    private sealed class Loader(Guid tenantId, Guid agencyId) : ITenantProvider
    {
        private readonly Guid _userId = Guid.NewGuid();

        public Guid GetJurisdictionId() => tenantId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => _userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class CentralTime : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => AgencyTimeZone.FromConfigValue(null);
    }
}
