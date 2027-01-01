using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;
using Xunit;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>A changed description is dated by the agency's day, not the UTC one.</summary>
public sealed class NameDescriptorDateFlowTests : MasterIndexHarness
{
    // 9:30 PM on 10 March 2026 in Central time, the harness agencies' zone: already 11 March in UTC.
    private static readonly DateTime Evening = new(2026, 3, 11, 2, 30, 0, DateTimeKind.Utc);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Evening);
    }

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<TimeProvider>(new FixedClock());

    [Fact]
    public async Task UpdatingADescriptionInTheEvening_DatesItAndTheEarlierOneByTheAgencysDay()
    {
        var nameId = await CreateNameAsync("Rivera", "Ana");
        await Send(Versioned(Update(nameId, weight: 140)));
        // As a name entered before description history was kept, made earlier the same evening.
        using (var scope = Provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM NameDescriptorHistory");
            var name = await db.Names.SingleAsync(n => n.Id == nameId);
            db.Entry(name).Property(n => n.CreatedAt).CurrentValue = Evening.AddHours(-1);
            await db.SaveChangesAsync();
        }

        await Send(Versioned(Update(nameId, weight: 150)));

        using var read = Provider.CreateScope();
        var history = await read.ServiceProvider.GetRequiredService<AppDbContext>().Names
            .Where(n => n.Id == nameId).SelectMany(n => n.DescriptorHistory).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.All(history, entry => Assert.Equal(new DateTime(2026, 3, 10), entry.EffectiveDate));
    }

    private static UpdateNameDetailsCommand Update(Guid nameId, int weight) => new(
        nameId, NameTypes.Person, "Rivera", "Ana", null, null, null, null, null, null, null, weight, null, null,
        null, null, null, null, null, false, null);
}
