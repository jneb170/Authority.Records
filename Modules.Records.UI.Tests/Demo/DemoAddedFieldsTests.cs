using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's field of its own (roadmap 4.11): there once, switched on, about whoever made the report; and not brought back by a later
/// start after an administrator deleted it. Its own seeded host, as the test deletes.
/// </summary>
public sealed class DemoAddedFieldsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task The_demo_has_one_field_and_a_deleted_one_stays_deleted()
    {
        var field = Assert.Single(await FieldsAsync());
        Assert.Equal(("Reporter's IP address", AddedFieldKind.IpAddress, "ReportingParty", true), (field.Name, field.Kind, field.AboutRole, field.IsActive));
        Assert.Equal((false, false, false, true), (field.IsLocked, field.IsRestricted, field.Rules.IsRequired, field.Prints));

        await SeedAgainAsync();
        Assert.Equal(field.Id, Assert.Single(await FieldsAsync()).Id);

        await InScopeAsync(db => db.AddedFields.IgnoreQueryFilters().ExecuteDeleteAsync());
        await SeedAgainAsync();
        Assert.Empty(await FieldsAsync());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("own field", StringComparison.OrdinalIgnoreCase));
    }

    private Task SeedAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoAddedFieldsTests)));

    private Task<List<AddedField>> FieldsAsync() =>
        InScopeAsync(db => db.AddedFields.IgnoreQueryFilters().Include(f => f.Versions).AsNoTracking().ToListAsync());

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
