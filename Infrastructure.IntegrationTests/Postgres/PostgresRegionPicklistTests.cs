using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A region's published picklists (roadmap 3.11 PR 12, D31) on a real PostgreSQL built by the migrations: two administrators
/// publishing the same list at the same moment, and the plan over rows as PostgreSQL stores them.
/// </summary>
public sealed class PostgresRegionPicklistTests : IDisposable
{
    private const string Jails = PicklistTypes.BookingFacility;
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private readonly PostgresTestDatabase? _database;

    public PostgresRegionPicklistTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    [PostgresFact]
    public async Task A_list_first_published_twice_at_once_keeps_the_first_and_refuses_the_other()
    {
        await using var mine = Database.CreateAppContext();
        var second = Published("Second");
        mine.JurisdictionPicklists.Add(second);
        await PublishAsync("First");

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RegionPicklistWrites.SaveAsync(mine, second, CancellationToken.None));
        Assert.Equal(["First"], await LabelsAsync());
    }

    [PostgresFact]
    public async Task A_list_changed_twice_at_once_keeps_the_first_and_refuses_the_other()
    {
        await PublishAsync("First");
        await using var mine = Database.CreateAppContext();
        var stale = (await RegionPicklistWrites.LoadAsync(mine, Database.TenantId, Jails, 1, CancellationToken.None))!;
        await PublishAsync("Changed", edition: 1);

        stale.Publish([new RegionPicklistEntry("County", "Stale", true)], true, Guid.NewGuid(), Now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RegionPicklistWrites.SaveAsync(mine, stale, CancellationToken.None));
        Assert.Equal(["Changed"], await LabelsAsync());
    }

    [PostgresFact]
    public async Task A_withdrawn_list_is_published_again_as_the_same_one()
    {
        await PublishAsync("First");
        await using (var context = Database.CreateAppContext())
        {
            var list = (await RegionPicklistWrites.LoadAsync(context, Database.TenantId, Jails, 1, CancellationToken.None))!;
            list.SoftDelete(Guid.NewGuid());
            await RegionPicklistWrites.SaveAsync(context, list, CancellationToken.None);
        }
        Assert.Empty(await LabelsAsync());

        await PublishAsync("Again", edition: 2); // stopping publishing it is an edition of its own
        Assert.Equal(["Again"], await LabelsAsync());
    }

    private JurisdictionPicklist Published(string label)
    {
        var list = new JurisdictionPicklist(Database.TenantId, Jails);
        list.Publish([new RegionPicklistEntry("County", label, true)], false, Guid.NewGuid(), Now);
        return list;
    }

    private async Task PublishAsync(string label, int edition = 0)
    {
        await using var context = Database.CreateAppContext();
        var list = await RegionPicklistWrites.LoadAsync(context, Database.TenantId, Jails, edition, CancellationToken.None);
        if (list is null)
            context.JurisdictionPicklists.Add(list = Published(label));
        else
            list.Publish([new RegionPicklistEntry("County", label, true)], false, Guid.NewGuid(), Now);
        await RegionPicklistWrites.SaveAsync(context, list, CancellationToken.None);
    }

    /// <summary>What an agency would be given, read as the application reads it.</summary>
    private async Task<List<string>> LabelsAsync()
    {
        await using var context = Database.CreateAppContext();
        var plans = await RegionPicklists.PlanAsync(
            context, Database.TenantId, [Database.AgencyId],
            new Dictionary<string, RegionList> { [Jails] = RegionList.Of(await RegionPicklists.FindAsync(context, Database.TenantId, Jails, CancellationToken.None)) },
            CancellationToken.None);
        return [.. plans[(Jails, Database.AgencyId)].Added.Select(i => i.Label)];
    }
}
