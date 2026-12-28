using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Arrest to court, after PR 4: the default arrest types an agency lacks, added while somebody else adds the same. What is
/// added otherwise is <c>PicklistAdminApiTests</c>'; a region's lists are <see cref="RegionPicklistTests"/>'.
/// </summary>
public sealed class MissingPicklistDefaultsRaceTests : MasterIndexHarness
{
    private readonly SaveHook _hook = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.ConfigureDbContext<SqliteTestAppDbContext>(options => options.AddInterceptors(_hook));

    /// <summary>Runs <see cref="Before"/> once, as the next save starts: another person getting there first.</summary>
    private sealed class SaveHook : SaveChangesInterceptor
    {
        public Func<Task>? Before { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Before is { } before)
            {
                Before = null;
                await before();
            }
            return result;
        }
    }

    [Fact]
    public async Task Somebody_who_added_them_all_first_leaves_nothing_to_add()
    {
        await StoreAsync("OnView", "Warrant", "Summons", "OtherAgency");
        _hook.Before = () => StoreAsync("TurnedSelfIn", "WarrantOtherAgency");

        Assert.Empty((await Send(new AddMissingPicklistDefaultsCommand(PicklistTypes.ArrestType))).Added);
        Assert.Equal(6, (await ValuesAsync()).Count);
    }

    [Fact]
    public async Task Somebody_who_added_one_of_them_first_has_the_person_add_the_rest_again()
    {
        await StoreAsync("OnView", "Warrant", "Summons", "OtherAgency");
        _hook.Before = () => StoreAsync("TurnedSelfIn");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AddMissingPicklistDefaultsCommand(PicklistTypes.ArrestType)));
        Assert.Contains("Add them again", refused.Message);
        Assert.DoesNotContain("WarrantOtherAgency", await ValuesAsync());

        Assert.Equal("WarrantOtherAgency", Assert.Single((await Send(new AddMissingPicklistDefaultsCommand(PicklistTypes.ArrestType))).Added).Value);
        Assert.Equal(6, (await ValuesAsync()).Count);
    }

    private async Task StoreAsync(params string[] values)
    {
        await using var db = CreateDb();
        db.PicklistItems.AddRange(values.Select((v, i) => new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.ArrestType, v, v, i)));
        await db.SaveChangesAsync();
    }

    private async Task<List<string>> ValuesAsync()
    {
        await using var db = CreateDb();
        return await db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ArrestType)
            .Select(p => p.Value).ToListAsync();
    }
}
