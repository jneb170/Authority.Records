using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// <see cref="DateTimeKindConvention"/> against small models built for the purpose, so each rule is
/// shown on its own (roadmap 1.6D). No server needed. The real model is checked in
/// <see cref="PostgresModelTests"/>.
/// </summary>
[Collection(LocalTimeZoneCollection.Name)]
public sealed class DateTimeKindConventionTests
{
    private const string NoServer = "Host=127.0.0.1;Port=1;Database=none";

    // EF caches one model per context type, so each case has its own entity type.
    private sealed class Probe<TEntity>(DbContextOptions<Probe<TEntity>> options, Action<ModelBuilder>? configure = null)
        : DbContext(options)
        where TEntity : class
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TEntity>();
            configure?.Invoke(modelBuilder);
            DateTimeKindConvention.Apply(modelBuilder, postgres: Database.IsNpgsql());
        }
    }

    private static IModel PostgresModel<TEntity>(Action<ModelBuilder>? configure = null) where TEntity : class
    {
        using var context = new Probe<TEntity>(
            new DbContextOptionsBuilder<Probe<TEntity>>().UseNpgsql(NoServer).Options, configure);
        return context.GetService<IDesignTimeModel>().Model;
    }

    private sealed class Stamped
    {
        public Guid Id { get; set; }
        public DateTime SeenAtUtc { get; set; }
        public DateTime? ModifiedAt { get; set; }
        public DateTime DateOfBirth { get; set; }
        public DateTime? DeceasedDate { get; set; }
    }

    [Fact]
    public void Instants_AndLocalValues_GetTheirColumnTypes_NullableOrNot()
    {
        var entity = PostgresModel<Stamped>().FindEntityType(typeof(Stamped))!;

        Assert.Equal("timestamp with time zone", entity.FindProperty(nameof(Stamped.SeenAtUtc))!.GetColumnType());
        Assert.Equal("timestamp with time zone", entity.FindProperty(nameof(Stamped.ModifiedAt))!.GetColumnType());
        Assert.Equal("timestamp without time zone", entity.FindProperty(nameof(Stamped.DateOfBirth))!.GetColumnType());
        Assert.Equal("timestamp without time zone", entity.FindProperty(nameof(Stamped.DeceasedDate))!.GetColumnType());
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void AnInstant_KeepsItsDigits_AndComesBackUtc_OnSqliteToo(DateTimeKind kind)
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<Probe<Stamped>>().UseSqlite(connection).Options;
        var seen = new DateTime(2026, 11, 26, 14, 30, 15, kind).AddTicks(1234567);
        var born = new DateTime(1990, 5, 17, 0, 0, 0, kind);

        using (var write = new Probe<Stamped>(options))
        {
            write.Database.EnsureCreated();
            write.Add(new Stamped { Id = Guid.NewGuid(), SeenAtUtc = seen, DateOfBirth = born });
            write.SaveChanges();
        }

        using var read = new Probe<Stamped>(options);
        var stored = read.Set<Stamped>().AsNoTracking().Single();

        Assert.Equal(DateTimeKind.Utc, stored.SeenAtUtc.Kind);
        Assert.Equal(seen.Ticks, stored.SeenAtUtc.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, stored.DateOfBirth.Kind);
        Assert.Equal(born.Ticks, stored.DateOfBirth.Ticks);
    }

    [Fact]
    public void ALocalInstant_IsConvertedToUtc()
    {
        // A value of kind Local means the machine's own zone, and CI machines are in UTC, where a Local
        // value and its UTC one have the same digits. So the zone is set for the length of this test.
        // The class is in a collection that runs by itself for that reason.
        var previous = Environment.GetEnvironmentVariable("TZ");
        Environment.SetEnvironmentVariable("TZ", "America/Chicago");
        TimeZoneInfo.ClearCachedData();
        try
        {
            var local = new DateTime(2026, 6, 1, 7, 0, 0, DateTimeKind.Local);
            if (TimeZoneInfo.Local.GetUtcOffset(local) == TimeSpan.Zero)
            {
                // Windows takes its zone from the system, not from TZ. Anywhere TZ applies, it must have.
                Assert.True(OperatingSystem.IsWindows(), "TZ=America/Chicago did not change the local time zone.");
                return;
            }

            using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<Probe<Stamped>>().UseSqlite(connection).Options;

            using (var write = new Probe<Stamped>(options))
            {
                write.Database.EnsureCreated();
                write.Add(new Stamped { Id = Guid.NewGuid(), SeenAtUtc = local, DateOfBirth = local });
                write.SaveChanges();
            }

            using var read = new Probe<Stamped>(options);
            var stored = read.Set<Stamped>().AsNoTracking().Single();

            // 07:00 in Chicago in June is 12:00 UTC: converted, not relabelled.
            Assert.Equal(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), stored.SeenAtUtc);
            Assert.Equal(DateTimeKind.Utc, stored.SeenAtUtc.Kind);
            // A local value keeps the digits it was given, whatever kind they arrived with.
            Assert.Equal(new DateTime(2026, 6, 1, 7, 0, 0), stored.DateOfBirth);
            Assert.Equal(DateTimeKind.Unspecified, stored.DateOfBirth.Kind);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", previous);
            TimeZoneInfo.ClearCachedData();
        }
    }

    private sealed class Unnamed
    {
        public Guid Id { get; set; }
        public DateTime ReviewedOn { get; set; }
    }

    [Fact]
    public void AnUnclassifiedProperty_StopsTheModel_AndTheMessageSaysWhatToDo()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PostgresModel<Unnamed>());

        Assert.Contains("Unnamed.ReviewedOn", error.Message);
        Assert.Contains("ending in \"Utc\"", error.Message);
        Assert.Contains("DateTimeKindConvention.LocalNames", error.Message);
    }

    private sealed class Converted
    {
        public Guid Id { get; set; }
        public DateTime SeenAtUtc { get; set; }
    }

    [Fact]
    public void APropertyWithItsOwnConversion_StopsTheModel_RatherThanLosingIt()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PostgresModel<Converted>(
            model => model.Entity<Converted>().Property(x => x.SeenAtUtc).HasConversion<long>()));

        Assert.Contains("Converted.SeenAtUtc", error.Message);
        Assert.Contains("already have a value conversion", error.Message);
    }

    private sealed class Dated
    {
        public Guid Id { get; set; }
        public DateTime DateOfBirth { get; set; }
        public DateTime DeceasedDate { get; set; }
    }

    [Fact]
    public void ALocalValue_KeepsAColumnTypeChosenOnPurpose_ButNotASqlServerOne()
    {
        var entity = PostgresModel<Dated>(model =>
        {
            model.Entity<Dated>().Property(x => x.DateOfBirth).HasColumnType("date");
            model.Entity<Dated>().Property(x => x.DeceasedDate).HasColumnType("datetime2");
        }).FindEntityType(typeof(Dated))!;

        Assert.Equal("date", entity.FindProperty(nameof(Dated.DateOfBirth))!.GetColumnType());
        Assert.Equal("timestamp without time zone", entity.FindProperty(nameof(Dated.DeceasedDate))!.GetColumnType());
    }

    private sealed class WithParts
    {
        public Guid Id { get; set; }
        public Part Part { get; set; } = new();
    }

    private sealed class Part
    {
        public DateTime MeasuredAtUtc { get; set; }
        public DateTime DateOfBirth { get; set; }
    }

    [Fact]
    public void PropertiesOfAComplexType_AreIncluded()
    {
        var entity = PostgresModel<WithParts>(model => model.Entity<WithParts>().ComplexProperty(x => x.Part))
            .FindEntityType(typeof(WithParts))!;

        var properties = DateTimeKindConvention.DateTimeProperties(entity).ToDictionary(p => p.Name);

        Assert.Equal(2, properties.Count);
        Assert.Equal("timestamp with time zone", properties[nameof(Part.MeasuredAtUtc)].GetColumnType());
        Assert.Equal("timestamp without time zone", properties[nameof(Part.DateOfBirth)].GetColumnType());
        Assert.All(properties.Values, p => Assert.NotNull(p.GetValueConverter()));
    }

    private sealed class WithUnnamedPart
    {
        public Guid Id { get; set; }
        public UnnamedPart Part { get; set; } = new();
    }

    private sealed class UnnamedPart
    {
        public DateTime CheckedOn { get; set; }
    }

    [Fact]
    public void AnUnclassifiedPropertyOfAComplexType_StopsTheModelToo()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PostgresModel<WithUnnamedPart>(
            model => model.Entity<WithUnnamedPart>().ComplexProperty(x => x.Part)));

        Assert.Contains("CheckedOn", error.Message);
    }
}

/// <summary>
/// Tests that change the process's local time zone. Not run in parallel with any other test, because
/// the zone is process-wide.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalTimeZoneCollection
{
    public const string Name = "Local time zone";
}
