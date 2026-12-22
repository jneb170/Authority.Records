using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Time;

/// <summary>
/// The real MediatR pipeline over in-memory SQLite, with projections, for the #134 UTC, offset and zone columns.
/// The agency starts with no <c>TimeZoneId</c> set, so it uses the default zone (America/Chicago).
/// </summary>
public abstract class RecordTimeHarness : IDisposable
{
    private readonly SqliteConnection _connection;
    protected readonly ServiceProvider Provider;
    protected readonly Guid JurisdictionId = Guid.NewGuid();
    protected readonly Guid AgencyId = Guid.NewGuid();
    protected readonly Guid UserId = Guid.NewGuid();
    protected readonly ListLogger Log = new();

    protected RecordTimeHarness()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(JurisdictionId, AgencyId, UserId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(UserId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<ArrestFactory>();
        services.AddScoped<IncidentFactory>();
        services.AddScoped<IUserLookupService>(_ => new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();

        Provider = services.BuildServiceProvider();

        using var scope = Provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    protected T Versioned<T>(T command) where T : class => TestRecordVersions.Current(Provider, command);

    protected async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = Provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    protected async Task Send(IRequest request)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    /// <summary>Runs a query against a fresh context, as a later request would.</summary>
    protected async Task<T> Query<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = Provider.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected async Task<RecordTimeBackfillResult> BackfillAsync(int batchSize = RecordTimeBackfill.DefaultBatchSize)
    {
        using var scope = Provider.CreateScope();
        return await RecordTimeBackfill.RunAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), Log, batchSize);
    }

    /// <summary>Sets the agency's zone through the real command, as an administrator would.</summary>
    protected Task SetAgencyTimeZoneAsync(string zoneId)
        => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, zoneId));

    protected Task SetAgencySettingAsync(string key, string value)
        => Send(new SetAgencyConfigurationCommand(key, value));

    protected async Task<Guid> CreateNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith", "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    protected async Task<Arrest> CreateArrestAsync(DateTime arrestedAt, Guid? nameId = null, AmbiguousTimeChoice? choice = null, bool timeUnknown = false)
    {
        var record = await Send(new CreateArrestCommand(nameId ?? await CreateNameAsync(), arrestedAt, [],
            ArrestedAtChoice: choice, ArrestedAtTimeUnknown: timeUnknown));
        return await Query(db => db.Arrests.AsNoTracking().SingleAsync(a => a.RecordNumber == record));
    }

    protected async Task<Citation> CreateCitationAsync(DateTime issuedAt, AmbiguousTimeChoice? choice = null, bool timeUnknown = false)
    {
        var record = await Send(new CreateCitationCommand("Speeding", issuedAt, [], IssueDateChoice: choice, IssueTimeUnknown: timeUnknown));
        return await Query(db => db.Citations.AsNoTracking().SingleAsync(c => c.RecordNumber == record));
    }

    protected async Task<Incident> CreateIncidentAsync(DateTime? occurredOnUtc)
    {
        var details = new IncidentDetails { Description = "Burglary of a habitation", IncidentNum = "", LocalNum = "" };
        var record = await Send(new CreateIncidentCommand(details));
        var id = await Query(db => db.Incidents.AsNoTracking().Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync());
        if (occurredOnUtc is not null)
        {
            var saved = await Query(db => db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id));
            await Send(Versioned(new SaveIncidentPageCommand(id, saved.Details, OccurredOn: occurredOnUtc)));
        }

        return await Query(db => db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id));
    }

    protected Task<Arrest> ArrestAsync(Guid id) => Query(db => db.Arrests.AsNoTracking().SingleAsync(a => a.Id == id));
    protected Task<Citation> CitationAsync(Guid id) => Query(db => db.Citations.AsNoTracking().SingleAsync(c => c.Id == id));
    protected Task<Incident> IncidentAsync(Guid id) => Query(db => db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id));

    public void Dispose()
    {
        Provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}

/// <summary>Keeps what was logged, so a test can check that a skipped or ambiguous row was reported.</summary>
public sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Add((logLevel, formatter(state, exception)));
}
