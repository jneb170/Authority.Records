using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.EntryTypes;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// An agency's "What happened?" types (roadmap 4.13, entry by type, PR 8a) on a real PostgreSQL built by the migrations: an agency that began before types existed
/// is given its twelve by whoever reads the list first, also when two do at once.
/// </summary>
public sealed class PostgresEntryTypeTests
{
    [PostgresFact]
    public async Task Two_first_reads_of_an_agencys_list_at_once_both_answer_its_twelve_types()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options;

        // Another agency each time, since a list is made once. Saved in no fixed order, about half of these ended as a deadlock.
        for (var round = 0; round < 20; round++)
        {
            var tenant = new TestTenantProvider(database.TenantId, Guid.NewGuid());
            async Task<EntryTypeListDto> ReadAsync()
            {
                await using var db = new AppDbContext(options, tenant, new TestDomainEventDispatcher());
                return await new GetEntryTypesHandler(db, tenant).Handle(new GetEntryTypesQuery(), CancellationToken.None);
            }

            var lists = await Task.WhenAll(Task.Run(ReadAsync), Task.Run(ReadAsync)).WaitAsync(TimeSpan.FromMinutes(2));

            Assert.Equal(EntryTypeDefaults.All.Select(d => d.Key), lists[0].Types.Select(t => t.Key));
            Assert.Equal(lists[0].Types.Select(t => t.Id), lists[1].Types.Select(t => t.Id));
        }
    }
}
