using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R PR 5c (R27) over the real accounts table: the agency or non-agency marker of a person in an agency. Who may set it is
/// <c>RoleAssignmentApiTests</c>', and its row in the log <see cref="AccountAuditTests"/>'.
/// </summary>
public sealed class UserAffiliationTests : IDisposable
{
    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly BeforeTheSave _somebodyElse = new();
    private readonly ServiceProvider _provider;
    private readonly UserAffiliations _affiliations;

    public UserAffiliationTests()
    {
        _connection.Open();
        _provider = new ServiceCollection()
            .AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection).AddInterceptors(_somebodyElse))
            .BuildServiceProvider();
        _affiliations = new UserAffiliations(_provider.GetRequiredService<IServiceScopeFactory>());
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_marker_is_set_changed_and_taken_away_in_one_agency_alone()
    {
        Assert.Null(await _affiliations.GetAsync(North, Person));

        await _affiliations.SetAsync(North, Person, UserAffiliation.Agency);
        await _affiliations.SetAsync(South, Person, UserAffiliation.NonAgency);
        Assert.Equal((UserAffiliation.Agency, UserAffiliation.NonAgency),
            (await _affiliations.GetAsync(North, Person), await _affiliations.GetAsync(South, Person)));
        Assert.Null(await _affiliations.GetAsync(North, Other));

        await _affiliations.SetAsync(North, Person, UserAffiliation.NonAgency);
        Assert.Equal(UserAffiliation.NonAgency, await _affiliations.GetAsync(North, Person));

        await _affiliations.SetAsync(North, Person, null);
        await _affiliations.SetAsync(North, Person, null);
        Assert.Null(await _affiliations.GetAsync(North, Person));
        Assert.Equal(UserAffiliation.NonAgency, await _affiliations.GetAsync(South, Person));
    }

    [Fact]
    public async Task Of_two_changes_at_the_same_moment_the_one_that_did_not_see_the_other_is_refused()
    {
        // Two first markers: the table's key lets one in.
        _somebodyElse.Act = db => db.UserAgencyAttributes.Add(UserAgencyAttributes.Create(Id(Person), North, UserAffiliation.NonAgency));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _affiliations.SetAsync(North, Person, UserAffiliation.Agency));
        Assert.Equal(UserAffiliation.NonAgency, await _affiliations.GetAsync(North, Person));

        // A change, and a removal, of one that somebody else has just changed.
        await _affiliations.SetAsync(North, Person, UserAffiliation.Agency);
        foreach (var late in new UserAffiliation?[] { UserAffiliation.NonAgency, null })
        {
            await _affiliations.SetAsync(South, Person, UserAffiliation.Agency);
            _somebodyElse.Act = db => db.UserAgencyAttributes.Remove(
                db.UserAgencyAttributes.Single(a => a.UserId == Id(Person) && a.AgencyId == South));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _affiliations.SetAsync(South, Person, late));
            Assert.Null(await _affiliations.GetAsync(South, Person));
        }
        Assert.Equal(UserAffiliation.Agency, await _affiliations.GetAsync(North, Person));
    }

    [Fact]
    public async Task Whoever_leaves_an_agency_is_no_longer_marked_there()
    {
        foreach (var agency in new[] { North, South })
            foreach (var person in new[] { Person, Other })
                await _affiliations.SetAsync(agency, person, UserAffiliation.Agency);

        await RemoveAsync(Person, []);
        Assert.Equal(UserAffiliation.Agency, await _affiliations.GetAsync(South, Person));
        await RemoveAsync(Person, [South]);
        Assert.Equal((UserAffiliation.Agency, null), (await _affiliations.GetAsync(North, Person), await _affiliations.GetAsync(South, Person)));

        // Every agency: the account is deleted.
        await RemoveAsync(Person, null);
        Assert.Null(await _affiliations.GetAsync(North, Person));
        Assert.Equal((UserAffiliation.Agency, UserAffiliation.Agency), (await _affiliations.GetAsync(North, Other), await _affiliations.GetAsync(South, Other)));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private static string Id(Guid user) => user.ToString("D");

    private async Task RemoveAsync(Guid user, IReadOnlyCollection<Guid>? agencies)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await UserAffiliations.RemoveAllAsync(db, Id(user), agencies);
        await db.SaveChangesAsync();
    }

    /// <summary>What somebody else saves between the next change's read and its save.</summary>
    private sealed class BeforeTheSave : SaveChangesInterceptor
    {
        public Action<AuthDbContext>? Act { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Act is { } act)
            {
                Act = null;
                await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                    .UseSqlite(eventData.Context!.Database.GetDbConnection()).Options);
                act(db);
                await db.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }
}
