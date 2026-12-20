using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.13 PR 3b, on PostgreSQL, which holds a match key to its column's width where SQLite does not: an organization
/// whose name is all ampersands (each one read as AND) still gets keys that fit, so its save, the projection and the
/// backfill are not refused.
/// </summary>
public sealed class PostgresOrganizationMatchKeyTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresOrganizationMatchKeyTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task An_organization_name_of_ampersands_at_the_longest_gets_keys_that_fit()
    {
        // 250 characters, the longest a name holds: "A&A&...", which reads as AANDAAND... and would be over 600 letters.
        var longest = string.Concat(Enumerable.Repeat("A&", 125));
        await using (var app = Database.CreateAppContext())
        {
            var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Business, longest, null, null, null, null,
                null, null, null, null, null, null, null, null, null, null, null, null, true, null);
            app.Names.Add(name);
            app.NameMatchKeyReadModels.AddRange(NameMatchKeyReadModel.KeysFor(name, NameMatchKeyTypes.None));
            await app.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var keys = await read.NameMatchKeyReadModels.AsNoTracking().Select(k => k.LastNameKey).ToListAsync();
        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.True(key.Length <= MatchNormalizer.MaxFormLength, $"{key.Length} letters"));
        Assert.Contains(MatchNormalizer.OrganizationName(longest), keys);
    }
}
