using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 1.13 PR 3a (D22, A1) that gives each existing agency the new organization defaults
/// (the <c>LegalName</c> and <c>TradeName</c> alias types, the <c>Premises</c> address type and the four organization
/// identifier types), on SQLite and on a real PostgreSQL, with the production row MAC interceptor and key ring: each missing
/// default is added once, after the agency's other items, as a system default, with one change row by the system in its
/// agency and jurisdiction, MAC'd and sealed without a break; a value the agency already holds (in another letter case, or
/// switched off) is left as it is; an agency holding no item of a list gets nothing of it. Run again, or on a fresh database,
/// it adds nothing: a default an agency later switches off is never given back.
/// </summary>
public sealed class OrganizationPicklistDefaultsTests
{
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();

    [Fact]
    public void The_step_adds_exactly_the_new_defaults_and_each_is_a_default_of_its_list()
    {
        Assert.Equal(
            new[] { PicklistTypes.AliasType, PicklistTypes.NameAddressType, PicklistTypes.NameIdentifierType }.Order(StringComparer.Ordinal),
            OrganizationPicklistDefaults.Added.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { AliasTypes.LegalName, AliasTypes.TradeName }, OrganizationPicklistDefaults.Added[PicklistTypes.AliasType]);
        Assert.Equal(new[] { NameAddressTypes.Premises }, OrganizationPicklistDefaults.Added[PicklistTypes.NameAddressType]);
        Assert.Equal(OrganizationIdentifierTypes.All, OrganizationPicklistDefaults.Added[PicklistTypes.NameIdentifierType]);
        foreach (var (type, values) in OrganizationPicklistDefaults.Added)
            Assert.All(values, value => Assert.Contains(PicklistDefaults.For(type), d => d.Value == value));
    }

    [Fact]
    public async Task On_SQLite_each_missing_default_is_added_once_and_audited()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await AddsEachOnceAndAuditsItAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_each_missing_default_is_added_once_and_audited()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await AddsEachOnceAndAuditsItAsync(h);
    }

    [Fact]
    public async Task A_fresh_database_only_marks_the_step_done()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync();

        await RunStepAsync(h);
        Assert.True(await DoneAsync(h));

        // An agency seeded after it (the demo seeder's, or a new one) gets the defaults when its lists are seeded, not here.
        await AddAsync(h, AuditIntegrityHarness.Jurisdiction, Guid.NewGuid(), PicklistTypes.AliasType, "Alias", "Alias");
        var before = await ItemsAsync(h);
        await RunStepAsync(h);
        Assert.Equal(before.Count, (await ItemsAsync(h)).Count);
    }

    private static async Task AddsEachOnceAndAuditsItAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();

        // Agency A holds every list as an older release seeded it, with its own "tradename" and "PREMISES" items (another
        // letter case, its own labels), one switched off; agency B, in another jurisdiction, holds only the identifier types;
        // agency C holds an item of another list only.
        var agencyA = Guid.NewGuid();
        await AddAsync(h, jurisdiction, agencyA, PicklistTypes.AliasType, AliasTypes.PriorName, "Prior name", sortOrder: 4);
        var ownTradeName = await AddAsync(h, jurisdiction, agencyA, PicklistTypes.AliasType, "tradename", "Doing business as", sortOrder: 7, off: true);
        await AddAsync(h, jurisdiction, agencyA, PicklistTypes.NameAddressType, "Home", "Home", sortOrder: 1);
        var ownPremises = await AddAsync(h, jurisdiction, agencyA, PicklistTypes.NameAddressType, "PREMISES", "Store", sortOrder: 2);
        await AddAsync(h, jurisdiction, agencyA, PicklistTypes.NameIdentifierType, "SID", "State ID", sortOrder: 2);
        var agencyB = Guid.NewGuid();
        await AddAsync(h, OtherJurisdiction, agencyB, PicklistTypes.NameIdentifierType, "SID", "State ID", sortOrder: 0);
        var agencyC = Guid.NewGuid();
        await AddAsync(h, jurisdiction, agencyC, PicklistTypes.ArrestType, "Custody", "Custody");

        var itemsBefore = await ItemsAsync(h);
        var rowsBefore = await PicklistRowsAsync(h);
        await RunStepAsync(h);

        var added = (await ItemsAsync(h)).Where(i => itemsBefore.All(b => b.Id != i.Id)).ToList();
        string Label(string type, string value) => PicklistDefaults.For(type).Single(d => d.Value == value).Label;
        var expected = new List<(Guid, Guid, string, string, string, int)>
        {
            (jurisdiction, agencyA, PicklistTypes.AliasType, AliasTypes.LegalName, Label(PicklistTypes.AliasType, AliasTypes.LegalName), 8),
        };
        expected.AddRange(OrganizationIdentifierTypes.All.Select((value, i) =>
            (jurisdiction, agencyA, PicklistTypes.NameIdentifierType, value, Label(PicklistTypes.NameIdentifierType, value), 3 + i)));
        expected.AddRange(OrganizationIdentifierTypes.All.Select((value, i) =>
            (OtherJurisdiction, agencyB, PicklistTypes.NameIdentifierType, value, Label(PicklistTypes.NameIdentifierType, value), 1 + i)));
        Assert.Equal(
            expected.Order(),
            added.Select(i => (i.JurisdictionId, i.AgencyId, i.PicklistType, i.Value, i.Label, i.SortOrder)).Order());
        Assert.All(added, i => Assert.True(i.IsActive && i.IsSystemDefault));
        Assert.DoesNotContain(added, i => i.AgencyId == agencyC);

        // The agency's own items are as they were.
        var after = (await ItemsAsync(h)).ToDictionary(i => i.Id);
        Assert.Equal(("tradename", "Doing business as", false), (after[ownTradeName].Value, after[ownTradeName].Label, after[ownTradeName].IsActive));
        Assert.Equal(("PREMISES", "Store", true), (after[ownPremises].Value, after[ownPremises].Label, after[ownPremises].IsActive));

        // One change row for each item added, as the Picklists page writes one, by the system, in the item's agency and
        // jurisdiction, MAC'd at write.
        var rows = (await PicklistRowsAsync(h)).Where(a => rowsBefore.All(b => b.Id != a.Id)).ToList();
        Assert.Equal(added.Select(i => i.Id).Order(), rows.Select(a => a.AggregateId).Order());
        foreach (var row in rows)
        {
            var item = added.Single(i => i.Id == row.AggregateId);
            Assert.Equal((item.JurisdictionId, item.AgencyId, (Guid?)null), (row.JurisdictionId, row.AgencyId!.Value, row.UserId));
            Assert.Equal((AuditCategories.Change, AuditOutcomes.Succeeded, AuditSources.System), (row.Category, row.Outcome, row.Source));
            Assert.Equal(("Picklist", "Created"), (row.RecordType, row.ActionType));
            Assert.NotNull(row.RowMac);
        }
        Assert.True(await DoneAsync(h));

        // Sealed without a break: the rows were written by the application, not inserted behind it.
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // A default switched off afterwards is never given back: run again, the step adds and writes nothing.
        var legalName = added.Single(i => i.AgencyId == agencyA && i.Value == AliasTypes.LegalName).Id;
        await using (var scope = h.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.PicklistItems.IgnoreQueryFilters().SingleAsync(i => i.Id == legalName)).Deactivate();
            await db.SaveChangesAsync();
        }
        var itemsOnce = await ItemsAsync(h);
        var rowsOnce = await PicklistRowsAsync(h);

        await RunStepAsync(h);

        Assert.Equal(itemsOnce.Select(i => (i.Id, i.IsActive)).Order(), (await ItemsAsync(h)).Select(i => (i.Id, i.IsActive)).Order());
        Assert.Equal(rowsOnce.Count, (await PicklistRowsAsync(h)).Count);
    }

    /// <summary>Runs the step as start-up does; it logs a failure rather than throw, so a test fails on one.</summary>
    private static async Task RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new FailureLogger();
        await OrganizationPicklistDefaults.RunAsync(h.Services, logger);
        Assert.Empty(logger.Failures);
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

    /// <summary>An item as an older release seeded it (or the agency added it): through a records context.</summary>
    private static async Task<Guid> AddAsync(
        AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string type, string value, string label, int sortOrder = 0, bool off = false)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var item = new PicklistItem(jurisdiction, agency, type, value, label, sortOrder, isSystemDefault: !off);
        db.PicklistItems.Add(item);
        if (off)
            item.Deactivate();
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static async Task<List<PicklistItem>> ItemsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.PicklistItems.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private static async Task<bool> DoneAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == OrganizationPicklistDefaults.StepKey);
    }

    private static async Task<List<AuditLogReadModel>> PicklistRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.RecordType == "Picklist").ToListAsync();
    }
}
