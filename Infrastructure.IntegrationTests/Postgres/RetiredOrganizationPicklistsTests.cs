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
/// The start-up step of roadmap 1.13 PR 2 (D4, A1, A2) that switches off every active item of the retired
/// <c>OrganizationType</c> and <c>OrganizationInvolvementRole</c> lists, on SQLite and on a real PostgreSQL, with the production
/// row MAC interceptor and key ring: each such item goes off in every agency, relabelled or not (a "Gang" type renamed
/// "Street crew"), and gets one change row by the system in its agency and jurisdiction, MAC'd and sealed without a break;
/// items of other lists and items already off are left alone. It runs at every start with no done mark: run again it changes
/// nothing, and an item switched back on in the database (an older image's Picklists page, during a rollback) is off after
/// the next run.
/// </summary>
public sealed class RetiredOrganizationPicklistsTests
{
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();

    [Fact]
    public void The_step_covers_exactly_the_two_retired_lists()
    {
        Assert.Equal(
            new[] { PicklistTypes.Retired.OrganizationInvolvementRole, PicklistTypes.Retired.OrganizationType }.Order(StringComparer.Ordinal),
            PicklistTypes.Retired.SwitchedOff.Order(StringComparer.Ordinal));
        Assert.All(PicklistTypes.Retired.SwitchedOff, type => Assert.DoesNotContain(type, PicklistTypes.All));
    }

    [Fact]
    public async Task On_SQLite_retired_items_go_off_at_every_start_and_each_is_audited()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await SwitchesOffAndAuditsEachAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_retired_items_go_off_at_every_start_and_each_is_audited()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await SwitchesOffAndAuditsEachAsync(h);
    }

    private static async Task SwitchesOffAndAuditsEachAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();

        // A start before any agency has an item writes nothing.
        var rowsAtStart = await PicklistRowsAsync(h);
        await RunStepAsync(h);
        Assert.Equal(rowsAtStart.Count, (await PicklistRowsAsync(h)).Count);

        // The retired lists as older releases seeded them, one "Gang" type relabelled by the agency; a role in another
        // jurisdiction; one item an agency had already switched off.
        var agency = Guid.NewGuid();
        var gang = await AddAsync(h, jurisdiction, agency, PicklistTypes.Retired.OrganizationType, "Gang", "Gang", relabel: "Street crew");
        var business = await AddAsync(h, jurisdiction, agency, PicklistTypes.Retired.OrganizationType, "Business", "Business");
        var otherAgency = Guid.NewGuid();
        var owner = await AddAsync(h, OtherJurisdiction, otherAgency, PicklistTypes.Retired.OrganizationInvolvementRole, "Owner", "Owner");
        var alreadyOff = await AddAsync(h, jurisdiction, agency, PicklistTypes.Retired.OrganizationInvolvementRole, "Employee", "Employee", off: true);
        // Another list, holding the same values: left on.
        var arrestType = await AddAsync(h, jurisdiction, agency, PicklistTypes.ArrestType, "Gang", "Gang");

        var rowsBefore = await PicklistRowsAsync(h);
        await RunStepAsync(h);

        var active = await ActiveAsync(h);
        Assert.Equal((false, false, false, false, true),
            (active[gang], active[business], active[owner], active[alreadyOff], active[arrestType]));

        // One change row for each item switched off, as the Picklists page writes one, by the system, in the item's agency and
        // jurisdiction, MAC'd at write.
        var added = (await PicklistRowsAsync(h)).Where(a => rowsBefore.All(b => b.Id != a.Id)).ToList();
        Assert.Equal(new[] { gang, business, owner }.Order(), added.Select(a => a.AggregateId).Order());
        foreach (var (item, itemAgency, inJurisdiction) in new[]
                 {
                     (gang, agency, jurisdiction), (business, agency, jurisdiction), (owner, otherAgency, OtherJurisdiction),
                 })
        {
            var row = added.Single(a => a.AggregateId == item);
            Assert.Equal((inJurisdiction, itemAgency, (Guid?)null), (row.JurisdictionId, row.AgencyId!.Value, row.UserId));
            Assert.Equal((AuditCategories.Change, AuditOutcomes.Succeeded, AuditSources.System), (row.Category, row.Outcome, row.Source));
            Assert.Equal(("Picklist", "Deactivated"), (row.RecordType, row.ActionType));
            Assert.NotNull(row.RowMac);
        }
        Assert.Contains("\"Gang\" (\"Street crew\") switched off", added.Single(a => a.AggregateId == gang).Message);

        // Sealed without a break: the rows were written by the application, not inserted behind it.
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Run again, it changes nothing and writes nothing.
        await RunStepAsync(h);
        Assert.Equal(rowsBefore.Count + added.Count, (await PicklistRowsAsync(h)).Count);
        Assert.Equal(active, await ActiveAsync(h));

        // An item switched back on (an older image's Picklists page during a rollback) goes off again at the next start.
        await using (var scope = h.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(OtherJurisdiction);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.PicklistItems.IgnoreQueryFilters().SingleAsync(i => i.Id == owner)).Activate();
            await db.SaveChangesAsync();
        }
        Assert.True((await ActiveAsync(h))[owner]);
        var rowsOn = await PicklistRowsAsync(h);

        await RunStepAsync(h);

        Assert.False((await ActiveAsync(h))[owner]);
        var again = (await PicklistRowsAsync(h)).Where(a => rowsOn.All(b => b.Id != a.Id)).ToList();
        Assert.Equal((owner, "Deactivated"), (Assert.Single(again).AggregateId, again[0].ActionType));
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    /// <summary>Runs the step as start-up does; it logs a failure rather than throw, so a test fails on one.</summary>
    private static async Task RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new FailureLogger();
        await RetiredOrganizationPicklists.RunAsync(h.Services, logger);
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

    /// <summary>An item as an older release seeded it (and its Picklists page changed it): through a records context.</summary>
    private static async Task<Guid> AddAsync(
        AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string type, string value, string label, string? relabel = null, bool off = false)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var item = new PicklistItem(jurisdiction, agency, type, value, label, sortOrder: 0, isSystemDefault: true);
        db.PicklistItems.Add(item);
        if (relabel is not null)
            item.UpdateLabel(relabel);
        if (off)
            item.Deactivate();
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static async Task<Dictionary<Guid, bool>> ActiveAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.PicklistItems.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.IsActive);
    }

    private static async Task<List<AuditLogReadModel>> PicklistRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.RecordType == "Picklist").ToListAsync();
    }
}
