using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The output log (1.7) against SQLite with the real model: numbering per agency and year, the audit entry each
/// print or export writes in the same save, the edited-role grant of records.print, the logo store and the
/// print settings.
/// </summary>
public sealed class RecordOutputLogTests : IDisposable
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Tenant _tenant = new() { AgencyId = AgencyA, UserId = Clerk };

    public RecordOutputLogTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    private SqliteTestAppDbContext CreateContext() => new(_options, _tenant, new TestDomainEventDispatcher());

    private RecordOutputLog Log(SqliteTestAppDbContext db, string zone = "America/Chicago") =>
        new(db, _tenant, new FixedZone(TimeZoneInfo.FindSystemTimeZoneById(zone)));

    [Fact]
    public async Task A_print_is_numbered_saved_and_audited_in_one_save()
    {
        var incidentId = Guid.NewGuid();
        await using (var db = CreateContext())
        {
            var log = Log(db);
            var reservation = await log.ReserveAsync(CancellationToken.None);
            log.AddPrint(reservation, RecordOutputs.IncidentReport, RecordOutputs.Pdf, "Incident", incidentId, 12,
                [PrintSections.Front, PrintSections.Narratives], "Harris County DA");
            await db.SaveChangesAsync();
            Assert.Equal(1, reservation.Number);
        }

        await using var read = CreateContext();
        var row = await read.RecordOutputs.SingleAsync();
        Assert.Equal(incidentId, row.SubjectId);
        Assert.Equal(AgencyA, row.AgencyId);

        var audit = await read.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Printed");
        Assert.Equal("Incident", audit.RecordType);
        Assert.Equal(AgencyA, audit.AgencyId);
        Assert.Equal(Clerk, audit.UserId);
        Assert.Equal(row.Id, audit.AggregateId);
        Assert.Contains("Incident report (record 12) printed (PDF; front, narratives) for Harris County DA.", audit.Message);
        Assert.Contains($"Output P-{row.Year}-000001.", audit.Message);
        Assert.Contains(incidentId.ToString(), audit.Payload);
    }

    [Fact]
    public async Task Numbers_run_per_agency()
    {
        long a1, a2, b1;
        await using (var db = CreateContext())
        {
            a1 = (await Log(db).ReserveAsync(CancellationToken.None)).Number;
            a2 = (await Log(db).ReserveAsync(CancellationToken.None)).Number;
        }

        _tenant.AgencyId = AgencyB;
        await using (var db = CreateContext())
            b1 = (await Log(db).ReserveAsync(CancellationToken.None)).Number;

        Assert.Equal([1, 2, 1], new[] { a1, a2, b1 });
    }

    [Theory]
    [InlineData("2026-12-31T23:30:00Z", "Pacific/Kiritimati", 2027)] // already 1 January there
    [InlineData("2027-01-01T03:00:00Z", "America/Chicago", 2026)]    // still 31 December, 9 p.m.
    public async Task The_year_is_the_agencys_not_UTCs(string utc, string zone, int expectedYear)
    {
        await using var db = CreateContext();
        var clock = new FixedClock(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
        var reservation = await new RecordOutputLog(db, _tenant, new FixedZone(TimeZoneInfo.FindSystemTimeZoneById(zone)), clock)
            .ReserveAsync(CancellationToken.None);
        Assert.Equal(expectedYear, reservation.Year);
        Assert.Equal(expectedYear, (await db.AgencySequenceCounters.SingleAsync()).Year);
    }

    [Fact]
    public async Task An_export_and_a_refused_export_are_audited_with_their_counts()
    {
        await using (var db = CreateContext())
        {
            var log = Log(db);
            log.AddExport(await log.ReserveAsync(CancellationToken.None), RecordOutputs.NameList, RecordOutputs.Csv,
                "last name SMI", 214, 3);
            log.AddRefusedExport(await log.ReserveAsync(CancellationToken.None), RecordOutputs.IncidentList, RecordOutputs.Csv,
                new string('f', 400), 120_000);
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var audit = await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.RecordType == "Export").ToListAsync();
        var exported = Assert.Single(audit, a => a.ActionType == "Exported");
        Assert.Contains("Name list exported (CSV, 214 rows, 3 juvenile rows withheld; last name SMI).", exported.Message);
        var refused = Assert.Single(audit, a => a.ActionType == "ExportRefused");
        Assert.Equal("Warning", refused.Severity);
        Assert.Contains("120000 rows is over the agency's limit", refused.Message);
        Assert.True(refused.Message.Length <= 512);
    }

    [Fact]
    public async Task The_migration_grants_records_print_only_to_edited_roles_that_read_records()
    {
        AgencyRole Edited(string role, params string[] permissions)
        {
            var r = AgencyRole.Create(Jurisdiction, AgencyA, role);
            r.SetPermissions(permissions, RolePermissions.For(role).ToArray());
            return r;
        }

        await using (var db = CreateContext())
        {
            db.AgencyRoles.AddRange(
                Edited(RoleNames.Officer, Permissions.NameRead, Permissions.IncidentWrite),
                Edited(RoleNames.Dispatcher, Permissions.LocationRead),
                Edited(RoleNames.Records, Permissions.CaseRead, Permissions.RecordsPrint),
                AgencyRole.Create(Jurisdiction, AgencyA, RoleNames.Analyst));
            await db.SaveChangesAsync();
        }

        await using (var db = CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync(RecordsPrintGrant.Sqlite);
            await db.Database.ExecuteSqlRawAsync(RecordsPrintGrant.Sqlite); // idempotent
        }

        await using var read = CreateContext();
        var roles = await read.AgencyRoles.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(r => r.RoleName);
        IReadOnlySet<string> Held(string role) => roles[role].EffectivePermissions(RolePermissions.For(role).ToArray());

        Assert.Contains(Permissions.RecordsPrint, Held(RoleNames.Officer));
        Assert.DoesNotContain(Permissions.RecordsExport, Held(RoleNames.Officer));
        Assert.DoesNotContain(Permissions.RecordsPrint, Held(RoleNames.Dispatcher));
        Assert.Single(Held(RoleNames.Records), Permissions.RecordsPrint);
        Assert.False(roles[RoleNames.Analyst].IsCustomized); // follows the default, untouched
    }

    [Fact]
    public async Task A_logo_is_stored_under_a_server_key_replaced_and_removed()
    {
        var storage = new MemoryStorage();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9];

        await using (var db = CreateContext())
            await new SetAgencyPrintLogoHandler(db, _tenant, storage).Handle(new SetAgencyPrintLogoCommand(png), default);
        var firstKey = Assert.Single(storage.Files.Keys);

        await using (var db = CreateContext())
            await new SetAgencyPrintLogoHandler(db, _tenant, storage).Handle(new SetAgencyPrintLogoCommand(jpeg), default);
        Assert.DoesNotContain(firstKey, storage.Files.Keys);

        await using (var db = CreateContext())
        {
            var image = await new GetAgencyPrintLogoHandler(db, _tenant, storage).Handle(new GetAgencyPrintLogoQuery(), default);
            Assert.Equal("image/jpeg", image!.ContentType);
            Assert.Equal(jpeg, image.Content);
        }

        // Another agency has no logo, whatever this one holds.
        _tenant.AgencyId = AgencyB;
        await using (var db = CreateContext())
            Assert.Null(await new GetAgencyPrintLogoHandler(db, _tenant, storage).Handle(new GetAgencyPrintLogoQuery(), default));

        _tenant.AgencyId = AgencyA;
        await using (var db = CreateContext())
            await new RemoveAgencyPrintLogoHandler(db, _tenant, storage).Handle(new RemoveAgencyPrintLogoCommand(), default);
        Assert.Empty(storage.Files);

        await using var read = CreateContext();
        var audit = await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.RecordType == "Configuration").ToListAsync();
        Assert.Equal(2, audit.Count(a => a.ActionType == "PrintLogoSet"));
        Assert.Single(audit, a => a.ActionType == "PrintLogoRemoved");
    }

    [Fact]
    public async Task Settings_fall_back_to_the_agency_name_and_defaults()
    {
        await using (var db = CreateContext())
        {
            var defaults = await PrintSettings.ReadAsync(db, new Directory("Example PD"), AgencyA, default);
            Assert.Equal("Example PD", defaults.HeaderText);
            Assert.Equal(PrintSections.Incident, defaults.IncidentSections);
            Assert.Equal(ConfigurationKeys.DefaultExportMaxRows, defaults.ExportMaxRows);
            Assert.StartsWith(ConfigurationKeys.PrintInternalCopyLine, defaults.Marking);

            db.AgencyConfigurations.AddRange(
                new AgencyConfiguration(Jurisdiction, AgencyA, ConfigurationKeys.PrintHeaderText, "City of Example Police Department"),
                new AgencyConfiguration(Jurisdiction, AgencyA, ConfigurationKeys.IncidentPrintSections, "persons,case"),
                new AgencyConfiguration(Jurisdiction, AgencyA, ConfigurationKeys.ExportMaxRows, "2500"),
                new AgencyConfiguration(Jurisdiction, AgencyB, ConfigurationKeys.ExportMaxRows, "100"));
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var chosen = await PrintSettings.ReadAsync(read, new Directory("Example PD"), AgencyA, default);
        Assert.Equal("City of Example Police Department", chosen.HeaderText);
        Assert.Equal([PrintSections.Persons, PrintSections.Case], chosen.IncidentSections);
        Assert.Equal(PrintSections.Arrest, chosen.ArrestSections);
        Assert.Equal(2500, chosen.ExportMaxRows);
    }

    public void Dispose() => _connection.Dispose();

    private sealed class Tenant : ITenantProvider
    {
        public Guid AgencyId { get; set; }
        public Guid UserId { get; set; }
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetAgencyId() => AgencyId;
        public Guid GetUserId() => UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixedZone(TimeZoneInfo zone) : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => zone;
    }

    private sealed class Directory(string agencyName) : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(agencyName);
    }

    private sealed class MemoryStorage : IMugshotStorageService
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken)
        {
            var key = $"{jurisdictionId:N}/{mugshotId:N}{Path.GetExtension(fileName)}";
            Files[key] = content;
            return Task.FromResult(new MugshotStorageSaveResult(key, content.LongLength));
        }

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(Files.TryGetValue(storagePath, out var bytes) ? new MemoryStream(bytes) : null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken)
        {
            Files.Remove(storagePath);
            return Task.CompletedTask;
        }
    }
}
