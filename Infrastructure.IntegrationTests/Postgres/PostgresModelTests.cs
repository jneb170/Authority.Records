using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Domain.Entities;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// What the PostgreSQL model must look like (roadmap 1.6D). Building a model needs no server, so these
/// run everywhere, and a model change PostgreSQL would reject fails here on every pull request.
/// See <c>.claude/skills/production-operations/references/postgresql.md</c>.
/// </summary>
public sealed class PostgresModelTests
{
    // Never opened: a model is built from the provider alone.
    private const string NoServer = "Host=127.0.0.1;Port=1;Database=none";

    private static AppDbContext PostgresApp() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(NoServer).Options,
            new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()),
            new TestDomainEventDispatcher());

    private static AuthDbContext PostgresAuth() =>
        new(new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql(NoServer).Options);

    // The model migrations and EnsureCreated() are generated from. DbContext.Model is a trimmed copy for
    // running queries and leaves out what only matters when creating a schema, identity start values
    // among them.
    private static IModel Design(DbContext context) => context.GetService<IDesignTimeModel>().Model;

    [Fact]
    public void EveryDateTimeProperty_IsAnInstantOrALocalValue()
    {
        using var app = PostgresApp();
        using var auth = PostgresAuth();

        var unclassified = Design(app).GetEntityTypes().Concat(Design(auth).GetEntityTypes())
            .SelectMany(e => e.GetDeclaredProperties()
                .Where(DateTimeKindConvention.IsDateTime)
                .Where(p => DateTimeKindConvention.IsInstant(p.Name) is null)
                .Select(p => $"{e.DisplayName()}.{p.Name}"))
            .ToList();

        Assert.True(unclassified.Count == 0, DateTimeKindConvention.UnclassifiedMessage(unclassified));
    }

    [Fact]
    public void AuthContext_HasNoDateTimeProperties_SoItNeedsNoConvention()
    {
        // AuthDbContext does not call DateTimeKindConvention. Its timestamps are DateTimeOffset, which
        // carries its own offset. A DateTime added to it would need the convention applied there too.
        using var auth = PostgresAuth();

        var dateTimes = Design(auth).GetEntityTypes()
            .SelectMany(e => e.GetDeclaredProperties().Where(DateTimeKindConvention.IsDateTime)
                .Select(p => $"{e.DisplayName()}.{p.Name}"))
            .ToList();

        Assert.Empty(dateTimes);
    }

    [Fact]
    public void Instants_AreTimestampWithTimeZone_AndLocalValuesWithout()
    {
        using var app = PostgresApp();

        foreach (var entityType in Design(app).GetEntityTypes())
        {
            foreach (var property in entityType.GetDeclaredProperties().Where(DateTimeKindConvention.IsDateTime))
            {
                var expected = DateTimeKindConvention.IsInstant(property.Name) == true
                    ? "timestamp with time zone"
                    : "timestamp without time zone";

                Assert.True(
                    expected == property.GetColumnType(),
                    $"{entityType.DisplayName()}.{property.Name} is {property.GetColumnType()}, expected {expected}.");
            }
        }
    }

    [Fact]
    public void TheConvention_AppliesOnSqliteToo_SoTestsAndProductionReadTheSameKinds()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        using var sqlite = new SqliteTestAppDbContext(
            new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(connection).Options,
            new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()),
            new TestDomainEventDispatcher());

        var withoutConverter = Design(sqlite).GetEntityTypes()
            .SelectMany(e => e.GetDeclaredProperties()
                .Where(DateTimeKindConvention.IsDateTime)
                .Where(p => p.GetValueConverter() is null)
                .Select(p => $"{e.DisplayName()}.{p.Name}"))
            .ToList();

        Assert.Empty(withoutConverter);
    }

    [Fact]
    public void RecordNumbers_StartAtTheirSeeds()
    {
        using var app = PostgresApp();

        Assert.Equal(10000, StartOf<Incident>(app));
        Assert.Equal(10000, StartOf<Arrest>(app));
        Assert.Equal(10000, StartOf<Citation>(app));
        Assert.Equal(10000, StartOf<Name>(app));
        Assert.Equal(20000, StartOf<Location>(app));
        Assert.Equal(30000, StartOf<Narrative>(app));

        static long? StartOf<T>(AppDbContext context) =>
            Design(context).FindEntityType(typeof(T))!.FindProperty("RecordNumber")!.GetIdentityStartValue();
    }

    [Fact]
    public void NoIdentityColumn_ThatIsNotAKey_StartsAtOne()
    {
        // A number shown to users (RecordNumber today) is declared with UseIdentityColumn(seed, 1), and
        // the start value is copied from that seed. An identity column outside a key with no start value
        // means a new aggregate was configured some other way and would number its records from 1.
        using var app = PostgresApp();

        var startingAtOne = Design(app).GetEntityTypes()
            .SelectMany(e => e.GetDeclaredProperties()
                .Where(p => !p.IsPrimaryKey())
                .Where(p => NpgsqlPropertyExtensions.GetValueGenerationStrategy(p)
                    is NpgsqlValueGenerationStrategy.IdentityByDefaultColumn
                    or NpgsqlValueGenerationStrategy.IdentityAlwaysColumn)
                .Where(p => (p.GetIdentityStartValue() ?? 1) <= 1)
                .Select(p => $"{e.DisplayName()}.{p.Name}"))
            .ToList();

        Assert.Empty(startingAtOne);
    }

    [Fact]
    public void IndexFilters_ArePostgresSql()
    {
        using var app = PostgresApp();

        var filters = Design(app).GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Select(i => i.GetFilter())
            .Where(f => f is not null)
            .Select(f => f!)
            .ToList();

        Assert.NotEmpty(filters);
        Assert.All(filters, f =>
        {
            Assert.DoesNotContain("[", f);
            Assert.Contains(f, AppDbContext.PostgresIndexFilters.Values);
        });
    }

    [Fact]
    public void TheIncidentNumberIndex_KeepsItsFilter()
    {
        // SQLite drops this filter; PostgreSQL supports it, so two drafts with no number yet can coexist.
        using var app = PostgresApp();

        var index = Design(app).FindEntityType(typeof(Incident))!.GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name)
                .SequenceEqual(new[] { "JurisdictionId", "AgencyId", "IncidentNum" }));

        Assert.True(index.IsUnique);
        Assert.Equal("\"IncidentNum\" <> ''", index.GetFilter());
    }

    [Fact]
    public void EveryRowVersion_IsAConcurrencyTokenTheApplicationFills()
    {
        using var app = PostgresApp();

        var rowVersions = Design(app).GetEntityTypes()
            .Select(e => e.FindDeclaredProperty("RowVersion"))
            .Where(p => p is not null)
            .Select(p => p!)
            .ToList();

        Assert.NotEmpty(rowVersions);
        Assert.All(rowVersions, p =>
        {
            Assert.True(p.IsConcurrencyToken, $"{p.DeclaringType.DisplayName()}.RowVersion is not a concurrency token.");
            Assert.Equal(ValueGenerated.Never, p.ValueGenerated);
            Assert.Equal("bytea", p.GetColumnType());
        });
    }

    [Fact]
    public void NoColumn_KeepsASqlServerType()
    {
        using var app = PostgresApp();
        using var auth = PostgresAuth();

        var sqlServerTypes = new[] { "datetime2", "datetime", "nvarchar", "varbinary", "rowversion", "uniqueidentifier", "bit" };

        var offenders = Design(app).GetEntityTypes().Concat(Design(auth).GetEntityTypes())
            .SelectMany(e => e.GetDeclaredProperties()
                .Where(p => sqlServerTypes.Any(t => p.GetColumnType().StartsWith(t, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{e.DisplayName()}.{p.Name}: {p.GetColumnType()}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("CreatedAtUtc", true)]
    [InlineData("LockedAtUtc", true)]
    [InlineData("CreatedAt", true)]
    [InlineData("ModifiedAt", true)]
    [InlineData("OccurredOn", true)]
    [InlineData("ArrestedAt", false)]
    [InlineData("IssueDate", false)]
    [InlineData("CourtAppearanceDateTime", false)]
    [InlineData("DateOfBirth", false)]
    public void Names_AreClassifiedAsDocumented(string name, bool instant) =>
        Assert.Equal(instant, DateTimeKindConvention.IsInstant(name));

    [Theory]
    [InlineData("ReviewedOn")]
    [InlineData("Utcish")]
    [InlineData("createdat")]
    public void AnUnknownName_IsNotGuessed(string name) =>
        Assert.Null(DateTimeKindConvention.IsInstant(name));
}
