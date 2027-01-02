using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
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
    public async Task ADescriptionInTheEvening_AndTheOneTheNameWasEnteredWith_AreDatedByTheAgencysDay()
    {
        var nameId = await CreateNameAsync("Rivera", "Ana");
        await Send(Versioned(Update(nameId, weight: 140)));
        // As a name that was entered with its weight, earlier the same evening.
        using (var scope = Provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("DELETE FROM IndexFacts");
            var name = await db.Names.SingleAsync(n => n.Id == nameId);
            db.Entry(name).Property(n => n.CreatedAt).CurrentValue = Evening.AddHours(-1);
            await db.SaveChangesAsync();
        }

        await Send(new RecordNameDescriptorsCommand(nameId, new DateTime(2026, 3, 10), null, 150, null, null, null));

        using var read = Provider.CreateScope();
        var facts = await read.ServiceProvider.GetRequiredService<AppDbContext>().IndexFacts.AsNoTracking()
            .Where(f => f.SubjectId == nameId && f.Field == "weight").ToListAsync();
        Assert.Equal(["140", "150"], facts.OrderBy(f => f.RecordedAtUtc).Select(f => f.Value));
        Assert.All(facts, fact => Assert.Equal(new DateOnly(2026, 3, 10), fact.EarliestOn));
    }

    private static UpdateNameDetailsCommand Update(Guid nameId, int weight) => new(
        nameId, NameTypes.Person, "Rivera", "Ana", null, null, null, null, null, null, null, weight, null, null,
        null, null, null, null, null, false, null);
}
