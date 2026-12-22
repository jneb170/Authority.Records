using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 1.17 PR 2 that gives each existing agency the three field contact picklists, on
/// SQLite and on a real PostgreSQL, with the production row MAC interceptor and key ring: the whole of each list the agency
/// holds nothing of, as system defaults, with one change row by the system for each item, MAC'd and sealed without a break.
/// A list the agency already holds an item of is left as it is. Run again, or on a fresh database, it adds nothing.
/// </summary>
public sealed class FieldContactPicklistSeedTests
{
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();

    [Fact]
    public async Task On_SQLite_each_existing_agency_gets_the_lists_once_and_each_item_is_audited()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await AddsTheListsOnceAndAuditsThemAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_each_existing_agency_gets_the_lists_once_and_each_item_is_audited()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await AddsTheListsOnceAndAuditsThemAsync(h);
    }

    [Fact]
    public async Task A_fresh_database_only_marks_the_step_done()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync();

        await RunStepAsync(h);

        Assert.Empty(await ItemsAsync(h));
        // An agency seeded after it (the demo seeder's, or a new one) gets the lists with its others, not here.
        await AddAsync(h, AuditIntegrityHarness.Jurisdiction, Guid.NewGuid(), PicklistTypes.ArrestType, "Custody");
        await RunStepAsync(h);
        Assert.Single(await ItemsAsync(h));
    }

    private static async Task AddsTheListsOnceAndAuditsThemAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();

        // Two agencies as an older release left them, in two jurisdictions; one that already has a reason of its own; and one
        // that switched its only action off.
        var agencyA = Guid.NewGuid();
        await AddAsync(h, jurisdiction, agencyA, PicklistTypes.ArrestType, "Custody");
        await AddAsync(h, jurisdiction, agencyA, PicklistTypes.AliasType, "Alias");
        var agencyB = Guid.NewGuid();
        await AddAsync(h, OtherJurisdiction, agencyB, PicklistTypes.ArrestType, "Custody");
        var agencyC = Guid.NewGuid();
        await AddAsync(h, jurisdiction, agencyC, PicklistTypes.FieldContactReason, "OurReason");
        var agencyD = Guid.NewGuid();
        await AddAsync(h, jurisdiction, agencyD, PicklistTypes.FieldContactAction, "OurAction", off: true);

        var before = (await ItemsAsync(h)).Select(i => i.Id).ToHashSet();
        var rowsBefore = (await PicklistRowsAsync(h)).Select(a => a.Id).ToHashSet();
        await RunStepAsync(h);

        var added = (await ItemsAsync(h)).Where(i => !before.Contains(i.Id)).ToList();
        IEnumerable<(Guid, Guid, string, string, string, int)> Lists(Guid inJurisdiction, Guid agency, params string[] types) =>
            types.SelectMany(type => PicklistDefaults.For(type).Select((d, order) => (inJurisdiction, agency, type, d.Value, d.Label, order)));
        const string reason = PicklistTypes.FieldContactReason, role = PicklistTypes.FieldContactPersonRole, action = PicklistTypes.FieldContactAction;
        Assert.Equal(
            Lists(jurisdiction, agencyA, reason, role, action)
                .Concat(Lists(OtherJurisdiction, agencyB, reason, role, action))
                .Concat(Lists(jurisdiction, agencyC, role, action))
                .Concat(Lists(jurisdiction, agencyD, reason, role)).Order(),
            added.Select(i => (i.JurisdictionId, i.AgencyId, i.PicklistType, i.Value, i.Label, i.SortOrder)).Order());
        Assert.Equal((10, 4, 11), (PicklistDefaults.For(reason).Count, PicklistDefaults.For(role).Count, PicklistDefaults.For(action).Count));
        Assert.All(added, i => Assert.True(i.IsActive && i.IsSystemDefault));

        // One change row for each item, by the system, in the item's agency and jurisdiction, MAC'd at write.
        var rows = (await PicklistRowsAsync(h)).Where(a => !rowsBefore.Contains(a.Id)).ToList();
        Assert.Equal(added.Select(i => i.Id).Order(), rows.Select(a => a.AggregateId).Order());
        foreach (var row in rows)
        {
            var item = added.Single(i => i.Id == row.AggregateId);
            Assert.Equal((item.JurisdictionId, item.AgencyId, (Guid?)null), (row.JurisdictionId, row.AgencyId!.Value, row.UserId));
            Assert.Equal((AuditCategories.Change, AuditSources.System, "Created"), (row.Category, row.Source, row.ActionType));
            Assert.NotNull(row.RowMac);
        }
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: an agency that comes to hold a list later is not given it by this step.
        await AddAsync(h, jurisdiction, Guid.NewGuid(), PicklistTypes.ArrestType, "Custody");
        var count = (await ItemsAsync(h)).Count;
        await RunStepAsync(h);
        Assert.Equal(count, (await ItemsAsync(h)).Count);
    }

    /// <summary>Runs the step as start-up does; it logs a failure rather than throw, so a test fails on one.</summary>
    private static async Task RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new FailureLogger();
        await FieldContactPicklistSeed.RunAsync(h.Services, logger);
        Assert.Empty(logger.Failures);
        await using var db = h.RawRecords();
        Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == FieldContactPicklistSeed.StepKey));
    }

    private static async Task AddAsync(AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string type, string value, bool off = false)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var item = new PicklistItem(jurisdiction, agency, type, value, value, 0, isSystemDefault: !off);
        db.PicklistItems.Add(item);
        if (off)
            item.Deactivate();
        await db.SaveChangesAsync();
    }

    private static async Task<List<PicklistItem>> ItemsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.PicklistItems.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private static async Task<List<AuditLogReadModel>> PicklistRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.RecordType == "Picklist").ToListAsync();
    }

    private sealed class FailureLogger : ILogger
    {
        public List<string> Failures { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                Failures.Add($"{formatter(state, exception)} {exception}");
        }
    }
}
