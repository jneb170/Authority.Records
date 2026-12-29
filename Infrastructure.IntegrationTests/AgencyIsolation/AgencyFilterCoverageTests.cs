using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.AgencyIsolation;

/// <summary>
/// Every row of the interface engine that an agency owns is filtered by jurisdiction and by agency in the model itself, so a query that names
/// neither still reads only its own. <c>AppDbContext</c> gives an aggregate both; the engine's many classes that are no aggregate have them
/// written by hand, which is easy to forget (roadmap 1G.0 PR 23).
/// </summary>
public sealed class AgencyFilterCoverageTests
{
    [Fact]
    public void Every_class_of_the_interface_engine_an_agency_owns_has_the_jurisdictions_and_the_agencys_filter()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();
        var owned = db.Model.GetEntityTypes()
            .Where(t => typeof(IAgencyOwned).IsAssignableFrom(t.ClrType) && t.ClrType.Namespace == typeof(InterfaceConnection).Namespace).ToList();
        Assert.Contains(owned, t => t.ClrType == typeof(InterfaceAcceptanceDecision));

        var without = owned
            .Where(t => new[] { QueryFilterNames.Jurisdiction, QueryFilterNames.Agency }.Any(name => t.FindDeclaredQueryFilter(name) is null))
            .Select(t => t.ClrType.Name).Order().ToList();

        Assert.Equal("", string.Join(", ", without));
    }
}
