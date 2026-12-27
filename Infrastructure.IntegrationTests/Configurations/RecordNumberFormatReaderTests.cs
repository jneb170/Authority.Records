using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.GenerateArrestNum;
using Modules.Records.Application.Configurations.Commands.GenerateCitationNum;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// The record-number generators read <see cref="ConfigurationKeys.IncidentFormat"/>, <see cref="ConfigurationKeys.ArrestFormat"/>
/// and <see cref="ConfigurationKeys.CitationFormat"/> as the settings catalog says they do (roadmap 1.26): the stored format
/// as it is, or the default when unset. An incident's number is generated when one is created with none entered. Run against
/// the real <c>AppDbContext</c> on SQLite, with its sequence counters.
/// </summary>
public sealed class RecordNumberFormatReaderTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly DateTime Clock = new(2031, 3, 7, 4, 5, 6, DateTimeKind.Utc);
    private readonly TimeProvider _time = new FixedTime(Clock);

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Tenant _tenant = new();

    public RecordNumberFormatReaderTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Theory]
    [InlineData(ConfigurationKeys.IncidentFormat, null)]
    [InlineData(ConfigurationKeys.IncidentFormat, "INC-yy-xxxx")]
    [InlineData(ConfigurationKeys.ArrestFormat, null)]
    [InlineData(ConfigurationKeys.ArrestFormat, "B-yyyy-xxxxx")]
    [InlineData(ConfigurationKeys.CitationFormat, null)]
    [InlineData(ConfigurationKeys.CitationFormat, "C-yy-xxx")]
    [InlineData(ConfigurationKeys.ArrestFormat, "B-yyyymmdd-xxxx")]
    public async Task The_generator_numbers_with_the_format_the_catalog_resolves(string key, string? stored)
    {
        if (stored is not null)
        {
            await using var seed = CreateContext();
            seed.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyId, key, stored));
            await seed.SaveChangesAsync();
        }

        var format = SettingsCatalog.Get(key).Resolve(stored, StateProfile.Texas)!;
        // The generators read the UTC clock through TimeProvider: a fixed instant gives an exact number. The pinned year is
        // not the current one, so a generator that read the system clock instead would fail.
        var number = await GenerateAsync(key);

        // On the agency's own date (roadmap 3.10): 4 AM UTC on the 7th is still the evening of the 6th there.
        Assert.Equal(IncidentNumFormatter.Format(format, 2031, 3, 6, 1), number);
    }

    private async Task<string> GenerateAsync(string key)
    {
        await using var db = CreateContext();
        return key switch
        {
            ConfigurationKeys.IncidentFormat => await CreateIncidentWithNoNumberAsync(db),
            ConfigurationKeys.ArrestFormat => await new GenerateArrestNumHandler(db, _tenant, _time).Handle(new GenerateArrestNumCommand(), CancellationToken.None),
            _ => await new GenerateCitationNumHandler(db, _tenant, _time).Handle(new GenerateCitationNumCommand(), CancellationToken.None),
        };
    }

    /// <summary>The number <see cref="CreateIncidentHandler"/> gives an incident created with none entered.</summary>
    private async Task<string> CreateIncidentWithNoNumberAsync(SqliteTestAppDbContext db)
    {
        var details = new IncidentDetails { IncidentNum = string.Empty, Description = "Format reader", LocalNum = string.Empty };
        var recordNumber = await new CreateIncidentHandler(db, _tenant, new IncidentFactory(), time: _time)
            .Handle(new CreateIncidentCommand(details), CancellationToken.None);
        return (await db.Incidents.AsNoTracking().SingleAsync(i => i.RecordNumber == recordNumber)).IncidentNum;
    }

    private SqliteTestAppDbContext CreateContext() => new(_options, _tenant, new TestDomainEventDispatcher());

    public void Dispose() => _connection.Dispose();

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private sealed class Tenant : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => AgencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid id) { }
    }
}
