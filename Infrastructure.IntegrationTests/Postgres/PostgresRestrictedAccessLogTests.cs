using System.Text.Json;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, D22, on PostgreSQL, which production runs and the pipeline tests do not: every query the restricted-record
/// access log makes on an open (records by id and by number, cases, filings and release copies resolved to their record,
/// the restrictions and the user's grants) is translated and run. An open of a restricted record that could not be read
/// there would fail every open with 503, so each shape runs here once, with rows and without.
/// </summary>
public sealed class PostgresRestrictedAccessLogTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresRestrictedAccessLogTests()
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

    private static readonly Guid Holder = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>A Juvenile incident of the test agency, stored with its restriction row; its id and number.</summary>
    private async Task<(Guid Id, long Number)> JuvenileIncidentAsync()
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-" + Random.Shared.Next(100000, 999999), Description = "Restricted", LocalNum = string.Empty },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        app.Set<RestrictedRecord>().Add(new RestrictedRecord(
            incident.Id, Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
        await app.SaveChangesAsync();
        return (incident.Id, incident.RecordNumber);
    }

    private RestrictedRecordAccessLog LogFor(Guid userId, Func<string, bool> holds, RecordingWriter writer) =>
        new(new Contexts(() => new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher(),
                recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, userId, holds)))),
            writer,
            new AuditReadCoalescer());

    private RestrictedAccessAttempt Attempt(Guid userId, AuditKind kind = AuditKind.View) =>
        new("GetIncidentByIdQuery", kind, Database.TenantId, Database.AgencyId, userId, AuditSources.Web, null, null, Guid.NewGuid());

    /// <summary>Every kind of subject the log resolves; those other than the incident name nothing stored, so their queries run empty.</summary>
    private static IReadOnlyList<AuditSubject> EveryShape(Guid incidentId, long incidentNumber) =>
    [
        AuditSubject.ById(AuditSubjects.Incident, incidentId),
        AuditSubject.ByNumber(AuditSubjects.Incident, incidentNumber),
        AuditSubject.ById(AuditSubjects.Arrest, Guid.NewGuid()),
        AuditSubject.ByNumber(AuditSubjects.Arrest, 987654321),
        AuditSubject.ById(AuditSubjects.Citation, Guid.NewGuid()),
        AuditSubject.ByNumber(AuditSubjects.Citation, 987654322),
        AuditSubject.ById(AuditSubjects.Case, Guid.NewGuid()),
        AuditSubject.ById(AuditSubjects.CaseFiling, Guid.NewGuid()),
        AuditSubject.ById(AuditSubjects.ReleaseCopy, Guid.NewGuid()),
    ];

    [PostgresFact]
    public async Task An_open_of_a_restricted_record_is_resolved_and_recorded_on_postgres()
    {
        var (incidentId, number) = await JuvenileIncidentAsync();
        var writer = new RecordingWriter();

        await LogFor(Holder, p => p is Permissions.IncidentRead or Permissions.RestrictedJuvenile, writer)
            .RecordOpenedAsync(Attempt(Holder, AuditKind.Print), EveryShape(incidentId, number), CancellationToken.None);

        var row = Assert.Single(writer.Entries);
        Assert.Equal(IRestrictedRecordAccessLog.Opened, row.EventType);
        Assert.Equal([new AuditSubject(AuditSubjects.Incident, incidentId, number)], row.Subjects);
        var qualifiedBy = JsonDocument.Parse(row.Payload).RootElement.GetProperty("Records")[0].GetProperty("QualifiedBy");
        Assert.Equal(Permissions.RestrictedJuvenile, qualifiedBy[0].GetString());
    }

    [PostgresFact]
    public async Task A_refused_attempt_is_recorded_on_postgres_and_a_grant_is_read_as_the_basis()
    {
        var (incidentId, number) = await JuvenileIncidentAsync();
        var writer = new RecordingWriter();
        var officer = LogFor(Officer, p => p is Permissions.IncidentRead, writer);

        await officer.RecordRefusedAsync(Attempt(Officer, AuditKind.Print), EveryShape(incidentId, number), CancellationToken.None);
        var refused = Assert.Single(writer.Entries);
        Assert.Equal(IRestrictedRecordAccessLog.Refused, refused.EventType);
        Assert.Equal(AuditOutcomes.Denied, refused.Outcome);

        // Once the officer takes part (a contributor grant), the record is theirs to open, and the row says why.
        await using (var app = Database.CreateAppContext())
        {
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incidentId, Officer, RecordAccessReason.Contributor, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }
        await officer.RecordOpenedAsync(Attempt(Officer, AuditKind.Print), [AuditSubject.ByNumber(AuditSubjects.Incident, number)], CancellationToken.None);
        var opened = writer.Entries[^1];
        Assert.Equal(IRestrictedRecordAccessLog.Opened, opened.EventType);
        var qualifiedBy = JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records")[0].GetProperty("QualifiedBy");
        Assert.Equal(nameof(RecordAccessReason.Contributor), qualifiedBy[0].GetString());
    }

    private sealed class Contexts(Func<AppDbContext> create) : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => new(create(), ownsContext: true);
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class RecordingWriter : IAuditWriter
    {
        public List<AuditAccessEntry> Entries { get; } = [];

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
