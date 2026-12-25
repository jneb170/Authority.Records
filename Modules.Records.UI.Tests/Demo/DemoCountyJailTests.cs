using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's jail interface (roadmap 1G.0 PR 15) through the real host, whose background services do not run: each step is a pass of the
/// delivery worker, of the simulated jail that calls back (<see cref="CountyJailSimulator"/>, over HTTP with its key) or of the inbound worker.
/// A fresh database sends one of its arrests and holds one back, and none of the weeks'; a visitor sees both lines, puts the second right and is
/// told nothing of a court order; what a restart or time takes comes back; what an administrator did stays; and a database seeded
/// before gains it all at its next start. Its own seeded host.
/// </summary>
public sealed class DemoCountyJailTests(DemoInterfacesTests.CallingHost host) : IClassFixture<DemoInterfacesTests.CallingHost>
{
    private readonly DemoInterfacesTests.MovableTime _time = host.Time;

    [Fact]
    public async Task One_arrest_is_sent_and_booked_and_one_is_held_back_until_a_visitor_puts_it_right()
    {
        host.Services.GetRequiredService<CourtOrderRestoreStatus>().Set(new CourtOrderRestoreReport(0, 0, 0, 0, 0));
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId);
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, agencyId, demoVisitor: true, jurisdictionId: jurisdictionId);

        // Set up, live, with one rule, and only the two arrests made for it are due. A second start changes none of it.
        await AssertSetUpAsync(admin, agencyId);
        await StartAgainAsync();
        await AssertSetUpAsync(admin, agencyId);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("jail", StringComparison.Ordinal));
        var jail = await ConnectionAsync(agencyId);
        var sent = await ArrestOfAsync(DemoCountyJail.SentLastName);
        var heldBack = await ArrestOfAsync(DemoCountyJail.HeldBackLastName);

        // The visitor sees one line sent and one held back with its reason, and is told that lines about court orders are left out.
        Assert.Equal(2, await DeliverAsync());
        var page = await host.SendAsAsync(visitor, new GetInterfaceLedgerPageQuery());
        Assert.Equal([(sent, InterfaceLedgerOutcome.Sent), (heldBack, InterfaceLedgerOutcome.Withheld)],
            page.Items.Where(i => i.StateReport is null).OrderBy(i => i.Outcome).Select(i => (i.RecordId!.Value, i.Outcome)));
        // Among them, the month's report to the state that the demo's clerk sent and the state answered (PR 16): the visitor works on those, so its page is open to them.
        var stateReport = Assert.Single(page.Items, i => i.StateReport is not null);
        Assert.Equal((InterfaceLedgerOutcome.Sent, 2), (stateReport.Outcome, stateReport.StateReport!.Reports!.New));
        Assert.Equal([InterfaceWithheldReason.AgeNotKnown], page.Items.Single(i => i.Outcome == InterfaceLedgerOutcome.Withheld).Reasons.Select(r => r.Reason));
        Assert.Equal((true, false), (page.CourtOrdersLeftOut, page.TellsOfCourtOrders));
        Assert.Equal((ArrestSendingAnswer.HeldBack, InterfaceWithheldReason.AgeNotKnown), await SendingAsync(visitor, heldBack));

        // The jail's answer brought a booking number. It books the person a little later, and says so once.
        var number = Assert.Single(await SaidAsync(visitor, sent));
        Assert.StartsWith("BK-", number.Value);
        Assert.Equal(0, await SimulateAsync());
        _time.Now += CountyJailSimulator.BookedAfter;
        // Down, by the secret stored for it, it calls nobody of what it took before; back, it does.
        await host.SendAsAsync(admin, new StoreInterfaceSigningSecretCommand(jail, CountyJail.SilentSecret + "0123456789abcdefghijklmnop"));
        Assert.Equal(0, await SimulateAsync());
        await host.SendAsAsync(admin, new StoreInterfaceSigningSecretCommand(jail, "a-first-secret-0123456789abcdefghijklmnop"));
        Assert.Equal(1, await SimulateAsync());
        Assert.Equal(0, await SimulateAsync());
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal([(InterfaceReferenceKind.BookingNumber, number.Value), (InterfaceReferenceKind.CustodyStatus, "In custody")],
            (await SaidAsync(visitor, sent)).OrderBy(r => r.Kind).Select(r => (r.Kind, r.Value)));
        Assert.Empty(await SaidAsync(visitor, heldBack));

        // The visitor learns the date of birth, copies the person to the arrest again, and it goes.
        await GiveDateOfBirthAsync(visitor, heldBack);
        Assert.Equal((ArrestSendingAnswer.Goes, null), await SendingAsync(visitor, heldBack));
        Assert.Equal(1, await DeliverAsync());
        Assert.Contains((await host.SendAsAsync(visitor, new GetInterfaceLedgerPageQuery())).Items, i => i.RecordId == heldBack && i.Outcome == InterfaceLedgerOutcome.Sent);

        // A court order holds the first back: no line the visitor sees says so, and what is said of lines left out is what it was before.
        var before = await host.SendAsAsync(visitor, new GetInterfaceLedgerPageQuery());
        await HoldForCourtOrderAsync(sent);
        Assert.Equal(1, await DeliverAsync());
        Assert.Equal(InterfaceWithheldReason.HeldForCourtOrder, (await LedgerAsync(jail)).Single(e => e.RecordId == sent && e.Outcome == InterfaceLedgerOutcome.Withheld).Reasons.Single());
        var after = await host.SendAsAsync(visitor, new GetInterfaceLedgerPageQuery());
        Assert.Equal((true, false), (after.CourtOrdersLeftOut, after.TellsOfCourtOrders));
        Assert.DoesNotContain(after.Items.SelectMany(i => i.Reasons), r => r.Reason == InterfaceWithheldReason.HeldForCourtOrder);
        Assert.True(after.Items.Count <= before.Items.Count);
        Assert.Empty((await host.SendAsAsync(visitor, new GetArrestSendingQuery(heldBack)))!.Destinations.Single().Reasons);
        Assert.Empty((await host.SendAsAsync(visitor, new GetInterfaceLedgerPageQuery(Outcome: InterfaceLedgerOutcome.Withheld))).Items.Where(i => i.RecordId == sent));

        // The other arrest is booked. A restart then takes the jail's key: the next start replaces it.
        _time.Now += CountyJailSimulator.BookedAfter;
        Assert.Equal(1, await SimulateAsync());
        ForgetKey(jail);
        await StartAgainAsync();
        Assert.Equal([InterfaceKeyState.Working, InterfaceKeyState.WorkingUntilReplaced],
            (await host.SendAsAsync(admin, new GetInterfaceKeysQuery(jail))).Keys.Select(k => k.State));
        Assert.NotNull(host.Services.GetRequiredService<SimulatedSystemKeys>().For(jail, InterfaceKeyMode.Live));

        // A jail that does not answer, by the secret an administrator stores: the arrest waits, and goes when another secret is stored.
        await host.SendAsAsync(admin, new StoreInterfaceSigningSecretCommand(jail, CountyJail.SilentSecret + "0123456789abcdefghijklmnop"));
        Assert.False((await host.SendAsAsync(admin, new CheckInterfaceConnectionCommand(jail))).Answered);
        await RaiseAsync(heldBack, sentDigest: null);
        await DeliverAsync();
        Assert.Equal(InterfaceFailureCause.NoAnswer, (await StateAsync(jail, heldBack)).LastCause);
        await StartAgainAsync();
        Assert.False((await host.SendAsAsync(admin, new CheckInterfaceConnectionCommand(jail))).Answered);
        await host.SendAsAsync(admin, new StoreInterfaceSigningSecretCommand(jail, "a-new-secret-0123456789abcdefghijklmnop"));
        Assert.True((await host.SendAsAsync(admin, new CheckInterfaceConnectionCommand(jail))).Answered);
        await DeliverAsync();
        Assert.Null((await StateAsync(jail, heldBack)).DueSinceUtc);

        // A secret about to end is replaced by the next start, and one with time left is not.
        var ends = (await host.SendAsAsync(admin, new GetInterfaceSendingQuery(jail))).SecretEndsUtc!.Value;
        await StartAgainAsync();
        Assert.Equal(ends, (await host.SendAsAsync(admin, new GetInterfaceSendingQuery(jail))).SecretEndsUtc);
        _time.Now = ends - DemoCountyJail.SecretRenewedBefore + TimeSpan.FromMinutes(1);
        await StartAgainAsync();
        admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId); // the earlier session is over
        Assert.True((await host.SendAsAsync(admin, new GetInterfaceSendingQuery(jail))).SecretEndsUtc > ends);

        // Orders that remove both arrests take what was due and sent of them as well: neither is made again.
        var made = await ArrestCountAsync();
        await InScopeAsync(async db => await db.InterfaceSendStates.IgnoreQueryFilters().Where(s => s.ConnectionId == jail).ExecuteDeleteAsync()
            + await db.InterfaceLedgerEntries.IgnoreQueryFilters().Where(e => e.ConnectionId == jail).ExecuteDeleteAsync());
        await StartAgainAsync();
        Assert.Equal(made, await ArrestCountAsync());

        // Paused or with its rule off, it stays so; retired, it is not made again, and no arrest is.
        await host.SendAsAsync(admin, new PauseInterfaceConnectionCommand(jail, await VersionAsync(admin, jail)));
        await StartAgainAsync();
        Assert.Equal(InterfaceConnectionStatus.Paused, (await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(jail))).Status);
        var rule = Assert.Single((await host.SendAsAsync(admin, new GetInterfaceRulesQuery(jail))).Rules);
        await host.SendAsAsync(admin, new TurnOffInterfaceRuleCommand(jail, rule.Id, rule.Revision));
        await host.SendAsAsync(admin, new ActivateInterfaceConnectionCommand(jail, await VersionAsync(admin, jail)));
        var arrests = await ArrestCountAsync();
        // The agency's list of jails is its own by then: a start neither misses the county's nor puts it back.
        await RenameJailAsync("CollinCounty", "Moved");
        await StartAgainAsync();
        Assert.Equal(1, await RenameJailAsync("Moved", "CollinCounty"));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not set up the simulated jail", StringComparison.Ordinal));
        Assert.DoesNotContain((await host.SendAsAsync(admin, new GetInterfaceRulesQuery(jail))).Rules, r => r.Status == InterfaceRuleStatus.Live);
        await host.SendAsAsync(admin, new RetireInterfaceConnectionCommand(jail, await VersionAsync(admin, jail)));
        await StartAgainAsync();
        Assert.Equal((InterfaceConnectionStatus.Retired, arrests), ((await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(await ConnectionAsync(agencyId)))).Status, await ArrestCountAsync()));

        // A database seeded before this: no connection to the jail, neither person, and a Supervisor without the page of what was sent.
        await ForgetAsync(agencyId);
        await StartAgainAsync();
        await AssertSetUpAsync(admin, agencyId);
        Assert.Equal(arrests + 2, await ArrestCountAsync());
        Assert.Contains(Permissions.InterfaceAudit, await SupervisorPermissionsAsync(agencyId));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not set up the simulated jail", StringComparison.Ordinal) || w.Contains("could not add the arrest", StringComparison.Ordinal));
    }

    private async Task AssertSetUpAsync(TestAccount admin, Guid agencyId)
    {
        var id = await ConnectionAsync(agencyId);
        var connection = await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(id));
        Assert.Equal((DemoCountyJail.ConnectionName, InterfaceConnectionStatus.Live, 0), (connection.Name, connection.Status, connection.BeforeLive.Count));
        Assert.Empty((await host.SendAsAsync(admin, new GetInterfaceSendingQuery(id))).Needs);
        Assert.Equal([(InterfaceKeyMode.Live, true)], (await host.SendAsAsync(admin, new GetInterfaceKeysQuery(id))).Keys.Select(k => (k.Mode, k.Works)));
        var rule = Assert.Single((await host.SendAsAsync(admin, new GetInterfaceRulesQuery(id))).Rules);
        Assert.Equal((InterfaceRuleStatus.Live, nameof(ArrestForBookingTrigger.Recorded), "Collin County Jail"), (rule.Status, rule.Trigger, rule.FacilityName));

        var due = await InScopeAsync(db => db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().Where(s => s.ConnectionId == id).Select(s => s.RecordId).ToListAsync());
        Assert.Equal(new[] { await ArrestOfAsync(DemoCountyJail.SentLastName), await ArrestOfAsync(DemoCountyJail.HeldBackLastName) }.Order(), due.Order());

        // What a visitor's role is given lets them look, and tells of no court order.
        var held = await SupervisorPermissionsAsync(agencyId);
        Assert.Contains(Permissions.InterfaceRead, held);
        Assert.Contains(Permissions.InterfaceAudit, held);
        Assert.DoesNotContain(held, p => p.StartsWith("court-order.", StringComparison.Ordinal));
        Assert.DoesNotContain(Permissions.InterfaceReplay, held);
        Assert.DoesNotContain(Permissions.InterfaceContent, held);
        Assert.DoesNotContain(Permissions.InterfaceKeys, held);
    }

    /// <summary>A pass of the delivery worker once what is due has been quiet for long enough.</summary>
    private async Task<int> DeliverAsync()
    {
        _time.Now += TimeSpan.FromMinutes(1);
        return await ActivatorUtilities.CreateInstance<OutboundDeliveryWorker>(host.Services).RunOnceAsync(CancellationToken.None);
    }

    private async Task<int> SimulateAsync() =>
        await ActivatorUtilities.CreateInstance<CountyJailSimulator>(host.Services).RunOnceAsync(CancellationToken.None);

    private async Task<(ArrestSendingAnswer, InterfaceWithheldReason?)> SendingAsync(TestAccount account, Guid arrestId)
    {
        var to = Assert.Single((await host.SendAsAsync(account, new GetArrestSendingQuery(arrestId)))!.Destinations);
        return (to.Answer, to.Reasons.SingleOrDefault()?.Reason);
    }

    private async Task<IReadOnlyList<ArrestOutsideReferenceDto>> SaidAsync(TestAccount account, Guid arrestId) =>
        (await host.SendAsAsync(account, new GetArrestTrackingQuery(arrestId)))!.SaidByOthers;

    /// <summary>As on the two pages: the date of birth on the name, then "Copy current Name" on the arrest.</summary>
    private async Task GiveDateOfBirthAsync(TestAccount visitor, Guid arrestId)
    {
        var name = await InScopeAsync(async db =>
        {
            var nameId = await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync();
            return await db.Names.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == nameId);
        });
        await host.SendAsAsync(visitor, new AcquireNameLockCommand(name.Id));
        await host.SendAsAsync(visitor, new UpdateNameDetailsCommand(
            name.Id, name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName, name.SexId, name.RaceId, new DateTime(1995, 3, 14), null, null,
            name.HeightInches, name.WeightLbs, name.HairColorId, name.EyeColorId, null, null, null, null, null, name.IsCitizen, null,
            ExpectedVersion: await InScopeAsync(db => db.Names.IgnoreQueryFilters().Where(n => n.Id == name.Id).Select(n => n.ContentVersion).SingleAsync())));
        await host.SendAsAsync(visitor, new ReleaseNameLockCommand(name.Id));

        await host.SendAsAsync(visitor, new AcquireArrestLockCommand(arrestId));
        var arrest = await InScopeAsync(db => db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == arrestId));
        await host.SendAsAsync(visitor, new SaveArrestPageCommand(
            arrestId, name.Id, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum!, arrest.LocationId, ExpectedVersion: arrest.ContentVersion, RefreshAtTimeOfName: true));
        await host.SendAsAsync(visitor, new ReleaseArrestLockCommand(arrestId));
    }

    /// <summary>The mark an open court order puts on a record, and the record due again, as each mark makes it.</summary>
    private async Task HoldForCourtOrderAsync(Guid arrestId)
    {
        await InScopeAsync(async db =>
        {
            var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == arrestId);
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrestId, arrest.JurisdictionId, arrest.AgencyId, RestrictableRecordTypes.Arrest,
                RecordRestrictions.HeldForCourtOrder, _time.Now.UtcDateTime));
            return await db.SaveChangesAsync();
        });
        await RaiseAsync(arrestId);
    }

    private Task RaiseAsync(Guid arrestId, string? sentDigest = "unchanged") => InScopeAsync(async db =>
    {
        var now = _time.Now.UtcDateTime;
        var states = db.InterfaceSendStates.IgnoreQueryFilters().Where(s => s.RecordId == arrestId);
        if (sentDigest is null) // As if the arrest had been corrected: what was sent is no longer what it says.
            await states.ExecuteUpdateAsync(u => u.SetProperty(s => s.SentDigest, (string?)null));
        return await states.ExecuteUpdateAsync(u => u.SetProperty(s => s.DueSinceUtc, now).SetProperty(s => s.RaisedUtc, now).SetProperty(s => s.Raises, s => s.Raises + 1));
    });

    private Task<InterfaceSendState> StateAsync(Guid connectionId, Guid arrestId) => InScopeAsync(db =>
        db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.ConnectionId == connectionId && s.RecordId == arrestId));

    private Task<List<InterfaceLedgerEntry>> LedgerAsync(Guid connectionId) => InScopeAsync(db =>
        db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.ConnectionId == connectionId).ToListAsync());

    private Task<Guid> ConnectionAsync(Guid agencyId) => InScopeAsync(db => db.InterfaceConnections.IgnoreQueryFilters()
        .Where(c => c.AgencyId == agencyId && c.ConnectorKey == CountyJailConnector.ConnectorKey).Select(c => c.Id).SingleAsync());

    private Task<Guid> ArrestOfAsync(string lastName) => InScopeAsync(db =>
        (from arrest in db.Arrests.IgnoreQueryFilters()
         join name in db.Names.IgnoreQueryFilters() on arrest.NameId equals name.Id
         where name.LastOrBusinessName == lastName
         select arrest.Id).SingleAsync());

    private Task<int> RenameJailAsync(string from, string to) => InScopeAsync(db => db.PicklistItems.IgnoreQueryFilters()
        .Where(p => p.PicklistType == PicklistTypes.BookingFacility && p.Value == from).ExecuteUpdateAsync(u => u.SetProperty(p => p.Value, to)));

    private Task<int> ArrestCountAsync() => InScopeAsync(db => db.Arrests.IgnoreQueryFilters().CountAsync());

    private async Task<long> VersionAsync(TestAccount admin, Guid connectionId) =>
        (await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(connectionId))).Version;

    private void ForgetKey(Guid connectionId)
    {
        var held = host.Services.GetRequiredService<SimulatedSystemKeys>();
        held.Forget(connectionId, InterfaceKeyMode.Live, held.For(connectionId, InterfaceKeyMode.Live)!);
    }

    /// <summary>Makes the database as one seeded before this: no jail connection, nobody of its two people, and no permission for what was sent.</summary>
    private async Task ForgetAsync(Guid agencyId)
    {
        var without = string.Join(AgencyRole.Separator, (await SupervisorPermissionsAsync(agencyId)).Where(p => p != Permissions.InterfaceAudit).Order(StringComparer.Ordinal));
        await InScopeAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(); // the pragma is the open connection's
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
            await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId && c.ConnectorKey == CountyJailConnector.ConnectorKey).ExecuteDeleteAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");
            await db.Names.IgnoreQueryFilters().Where(n => n.LastOrBusinessName == DemoCountyJail.SentLastName || n.LastOrBusinessName == DemoCountyJail.HeldBackLastName)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.LastOrBusinessName, "Somebody").SetProperty(n => n.DateOfBirth, new DateTime(1960, 1, 1)));
            return await db.AgencyRoles.IgnoreQueryFilters().Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, without));
        });
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
        Assert.DoesNotContain(Permissions.InterfaceAudit, await SupervisorPermissionsAsync(agencyId));
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoCountyJailTests)));

    private Task<IReadOnlySet<string>> SupervisorPermissionsAsync(Guid agencyId) => InScopeAsync(async db =>
        (await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor))
        .EffectivePermissions(RolePermissions.For(RoleNames.Supervisor).ToArray()));

    private async Task<(Guid Jurisdiction, Guid Agency)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = (await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode)).Id;
        return (jurisdiction, (await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction && a.Code == DemoUserDefaults.AgencyCode)).Id);
    }

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
