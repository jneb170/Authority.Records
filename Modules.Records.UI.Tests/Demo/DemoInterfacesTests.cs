using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's dispatch interface (roadmap 1G.0 PR 10) through the real host, whose background services do not run: each step is a
/// pass of the simulator (<see cref="NorthlineCadSimulator"/>), which calls the systems routes over HTTP with its key (PR 11), and
/// of the inbound worker. A fresh database gets one connection that is on and one in test, set up through the ordinary commands,
/// each with its key; the calls the simulator sends are five reports to review, topped up once fewer than three wait and never past
/// a day's limit; a connection paused or retired is sent nothing, nor is one whose key was revoked; and a database seeded before
/// (every demo database deployed until this) gains it all at its next start, unless the module is off. Its own seeded host.
/// </summary>
public sealed class DemoInterfacesTests(DemoInterfacesTests.CallingHost host) : IClassFixture<DemoInterfacesTests.CallingHost>
{
    private readonly MovableTime _time = host.Time;

    [Fact]
    public async Task The_demo_is_set_up_its_calls_arrive_and_are_topped_up_and_a_database_seeded_before_gains_it()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId);
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, agencyId, demoVisitor: true, jurisdictionId: jurisdictionId);

        // A fresh database: one connection on, one in test, both ready, and a visitor who may look and no more.
        await AssertSetUpAsync(admin, agencyId);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("dispatch", StringComparison.Ordinal));
        await StartAgainAsync();
        await AssertSetUpAsync(admin, agencyId);
        var liveKey = Assert.Single(await KeysAsync(admin, await ConnectionAsync(agencyId, DemoInterfaces.LiveName)));
        var trialKey = Assert.Single(await KeysAsync(admin, await ConnectionAsync(agencyId, DemoInterfaces.TrialName)));
        Assert.Equal((InterfaceKeyMode.Live, true, InterfaceKeyMode.Test, true), (liveKey.Mode, liveKey.Works, trialKey.Mode, trialKey.Works));

        // The first pass sends each its calls; a second, before they are worked through, sends nothing.
        Assert.Equal(DemoDispatchCalls.Opening.Count + DemoDispatchCalls.Trial.Count, await SimulateAsync());
        Assert.Equal(0, await SimulateAsync());
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal(0, await SimulateAsync());

        // Every live call was read, matched and applied; five wait for a report. Handed in with the connection's key, by nobody.
        var live = await ConnectionAsync(agencyId, DemoInterfaces.LiveName);
        var trial = await ConnectionAsync(agencyId, DemoInterfaces.TrialName);
        var messages = await MessagesAsync(live);
        Assert.Equal(DemoDispatchCalls.Opening.Count, messages.Count);
        Assert.All(messages, m => Assert.Equal((liveKey.Id, (Guid?)null, false), (m.ReceivedByKeyId, m.ReceivedByUserId, m.TestMode)));
        Assert.All(await MessagesAsync(trial), m => Assert.Equal((trialKey.Id, true), (m.ReceivedByKeyId, m.TestMode)));
        Assert.Equal((NorthlineCadSimulator.KeptWaiting, messages.Count - NorthlineCadSimulator.KeptWaiting),
            (messages.Count(m => m.Outcome == InterfaceMessageOutcome.Suggested), messages.Count(m => m.Outcome == InterfaceMessageOutcome.Stored)));
        var queue = await host.SendAsAsync(visitor, new GetSuggestionsPageQuery());
        Assert.Equal((NorthlineCadSimulator.KeptWaiting, 0), (queue.TotalCount, queue.Withheld));
        Assert.Equal(DemoDispatchCalls.Opening.Where(c => c.Disposition == DemoDispatchCalls.ReportNeeded).Select(c => c.Address), queue.Items.Select(i => i.CallAddress));
        Assert.All(queue.Items, i => Assert.True(i.CanAnswer));
        // The visitor sees the calls, each cleared by now.
        var calls = await host.SendAsAsync(visitor, new GetCallsPageQuery());
        Assert.Equal(DemoDispatchCalls.Opening.Count, calls.TotalCount);
        Assert.All(calls.Items, c => Assert.True(c.ClearedUtc <= _time.Now.UtcDateTime));

        // The one in test: two calls read, two held for one code, and no record of any of them.
        Assert.Equal([InterfaceMessageOutcome.Tested, InterfaceMessageOutcome.Held, InterfaceMessageOutcome.Tested, InterfaceMessageOutcome.Held],
            (await MessagesAsync(trial)).Select(m => m.Outcome));
        var cause = Assert.Single(await host.SendAsAsync(visitor, new GetInterfaceMessageGroupsQuery()));
        Assert.Equal((trial, true, InterfaceMessageOutcome.Held, InterfaceHeldCause.UnmatchedCode, 2),
            (cause.ConnectionId, cause.TestMode, cause.Outcome, cause.HeldCause, cause.Messages));

        // A visitor corrects a field and accepts: the report is theirs, and four waiting are enough.
        var first = queue.Items[0];
        var reported = first.CallReceivedUtc.AddMinutes(5);
        var accepted = await host.SendAsAsync(visitor, new AcceptSuggestionCommand(first.Id, first.Revision, new SuggestedReportValues(ReportedOn: reported)));
        var report = await InScopeAsync(db => db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == accepted.IncidentId));
        Assert.Equal((first.CallNumber, reported), (report.CFSNum, report.ReportedOnUtc));
        Assert.Equal(0, await SimulateAsync());

        // Below three it sends calls that need a report until five wait again, under the numbers that follow.
        foreach (var item in queue.Items.Skip(1).Take(2))
            await host.SendAsAsync(visitor, new RejectSuggestionCommand(item.Id, item.Revision, InterfaceSuggestionRejection.NoReportNeeded));
        _time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(3, await SimulateAsync());
        await host.ProcessInterfaceMessagesAsync();
        var after = await host.SendAsAsync(visitor, new GetSuggestionsPageQuery());
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, after.TotalCount);
        var numbers = await InScopeAsync(db => db.CallsForService.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId).Select(c => c.CallNumber).ToListAsync());
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        Assert.Contains("N" + (NorthlineCadSimulator.FirstNumber + DemoDispatchCalls.Opening.Count + DemoDispatchCalls.Trial.Count - 4 + 2), numbers);

        // One a person broke: its newest messages, held for want of a matching, count as waiting, so it is not sent more and more.
        await AnswerAllAsync(live);
        var newest = (await MessagesAsync(live)).TakeLast(3).Select(m => m.Id).ToList();
        await HoldAsync(newest);
        Assert.Equal(0, await SimulateAsync());
        // An hour later it tries again, though nobody sent those again: a matching mended since is not left without calls.
        _time.Now += NorthlineCadSimulator.HeldCounts + TimeSpan.FromMinutes(1);
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());
        // Nor do older ones count once newer ones went through: however many nobody puts right, the queue is filled.
        await AnswerAllAsync(live);
        await HoldAsync((await MessagesAsync(live)).Take(6).Select(m => m.Id).ToList());
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());
        await InScopeAsync(db => db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.ConnectionId == live)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Outcome, InterfaceMessageOutcome.Stored)));

        // A day has a limit, however fast its calls are answered; the next day goes on.
        while (await SimulateAsync() > 0)
            await AnswerAllAsync(live);
        Assert.Equal(NorthlineCadSimulator.MostInADay, (await MessagesAsync(live)).Count);
        _time.Now += TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1);
        admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId); // yesterday's session is over
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());

        // Drafts started by themselves (D17) leave nothing waiting: those of the last hour count, so it is not sent more and more.
        await host.ProcessInterfaceMessagesAsync();
        await DraftAllAsync(live);
        Assert.Equal(0, await SimulateAsync());
        _time.Now += NorthlineCadSimulator.HeldCounts + TimeSpan.FromMinutes(1);
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());

        // A restart forgets the keys: the next start replaces each, and the calls go on. The old one works on for its grace period.
        // An identifier that is no number of Northline's is passed over.
        await AnswerAllAsync(live);
        var earlier = (await MessagesAsync(live))[0].Id;
        await InScopeAsync(db => db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == earlier)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.SourceMessageId, "sent by x")));
        ForgetKeys(live, trial);
        Assert.Equal(0, await SimulateAsync());
        await StartAgainAsync();
        Assert.Equal([InterfaceKeyState.Working, InterfaceKeyState.WorkingUntilReplaced], (await KeysAsync(admin, live)).Select(k => k.State));
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());

        // Every key revoked, it is refused once, gives it up, and no start makes another; a new one, made on the page, is its own at once.
        await AnswerAllAsync(live);
        foreach (var key in (await KeysAsync(admin, live)).Where(k => k.CanRevoke))
            await host.SendAsAsync(admin, new RevokeInterfaceKeyCommand(live, key.Id));
        Assert.Equal(0, await SimulateAsync());
        Assert.Null(host.Services.GetRequiredService<SimulatedSystemKeys>().For(live, InterfaceKeyMode.Live));
        await StartAgainAsync();
        Assert.Equal(0, await SimulateAsync());
        Assert.DoesNotContain(await KeysAsync(admin, live), k => k.Works);
        var made = await host.SendAsAsync(admin, new MakeInterfaceKeyCommand(live, InterfaceKeyMode.Live));
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, await SimulateAsync());
        Assert.Equal(made.Key.Id, (await MessagesAsync(live))[^1].ReceivedByKeyId);

        // Another connector's key is never the simulator's to hold.
        var bench = await host.SendAsAsync(admin, new CreateInterfaceConnectionCommand("loopback", "Test bench"));
        await host.SendAsAsync(admin, new MakeInterfaceKeyCommand(bench, InterfaceKeyMode.Test));
        Assert.Null(host.Services.GetRequiredService<SimulatedSystemKeys>().For(bench, InterfaceKeyMode.Test));

        // With the module off nothing is sent, however little waits.
        await AnswerAllAsync(live);
        await SwitchModuleAsync(admin, on: false);
        Assert.Equal(0, await SimulateAsync());
        await SwitchModuleAsync(admin, on: true);

        // Paused or retired, a connection is sent nothing, and a start turns nothing on again.
        await host.SendAsAsync(admin, new PauseInterfaceConnectionCommand(live, await VersionAsync(admin, live)));
        Assert.Equal(0, await SimulateAsync());
        await StartAgainAsync();
        Assert.Equal(InterfaceConnectionStatus.Paused, (await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(live))).Status);

        // A database seeded before: no connection, and a Supervisor row without the permission. Its start while a configuration
        // keeps the module off gives the permission, and waits with the rest; the next sets it up, although an administrator has
        // deactivated an officer the calls name (the accounts outlive a reset): that badge is answered "not recorded".
        await ForgetAsync(agencyId);
        await StartWithModuleOffAsync();
        Assert.Contains(Permissions.InterfaceRead, await SupervisorPermissionsAsync(agencyId));
        Assert.Empty(await InScopeAsync(db => db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId && c.ConnectorKey == NorthlineCadConnector.ConnectorKey).ToListAsync()));
        Assert.Contains(host.Logs.Warnings, w => w.Contains("interfaces module is switched off", StringComparison.Ordinal));
        await DeactivateAsync(DemoOfficers.Ramirez);
        await StartAgainAsync();
        await AssertSetUpAsync(admin, agencyId);
        var badges = (await host.SendAsAsync(admin, new GetInterfaceCrosswalksQuery(await ConnectionAsync(agencyId, DemoInterfaces.LiveName))))
            .Single(l => l.ListKey == CallForServiceMessage.OfficerListKey).Entries.ToDictionary(e => e.TheirValue, e => e.Disposition);
        Assert.Equal((InterfaceCrosswalkDisposition.NotRecorded, InterfaceCrosswalkDisposition.MapTo),
            (badges[DemoOfficers.Ramirez.Badge], badges[DemoOfficers.Chen.Badge]));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not set up the simulated dispatch", StringComparison.Ordinal));

        // An answer that takes longer than the simulator waits is a cancelled call to it: it goes on to the next connection, and its
        // pass ends as any other, so it looks again. Last, for what it logs is a warning about the dispatch system.
        var slow = new Slow();
        using var line = new SimulatedSystemLine(slow, () => new Uri("https://localhost"));
        Assert.Equal(0, await ActivatorUtilities.CreateInstance<NorthlineCadSimulator>(host.Services, line).RunOnceAsync(CancellationToken.None));
        Assert.Equal(2, slow.Calls);
    }

    private async Task AssertSetUpAsync(TestAccount admin, Guid agencyId)
    {
        // The jail's is DemoCountyJailTests'.
        var connections = (await host.SendAsAsync(admin, new GetInterfaceConnectionsQuery(IncludeRetired: true)))
            .Where(c => c.ConnectorKey != CountyJailConnector.ConnectorKey).ToList();
        Assert.Equal([(DemoInterfaces.LiveName, InterfaceConnectionStatus.Live), (DemoInterfaces.TrialName, InterfaceConnectionStatus.Test)],
            connections.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => (c.Name, c.Status)));
        foreach (var connection in connections)
            Assert.Equal((NorthlineCadConnector.ConnectorKey, 0),
                (connection.ConnectorKey, (await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(connection.Id))).BeforeLive.Count));

        var held = await SupervisorPermissionsAsync(agencyId);
        Assert.Contains(Permissions.InterfaceRead, held);
        Assert.Contains(Permissions.InterfaceReview, held);
        Assert.Contains(Permissions.InterfaceAudit, held);
        Assert.DoesNotContain(Permissions.InterfaceReplay, held);
        Assert.DoesNotContain(Permissions.InterfaceContent, held);
        Assert.DoesNotContain(Permissions.InterfaceConfigure, held);
    }

    private async Task<int> SimulateAsync() =>
        await ActivatorUtilities.CreateInstance<NorthlineCadSimulator>(host.Services).RunOnceAsync(CancellationToken.None);

    /// <summary>A line whose every call runs out of time, as <see cref="HttpClient"/> reports it.</summary>
    private sealed class Slow : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.", new TimeoutException());
        }
    }

    private void ForgetKeys(params Guid[] connections)
    {
        var held = host.Services.GetRequiredService<SimulatedSystemKeys>();
        foreach (var connection in connections)
            foreach (var mode in Enum.GetValues<InterfaceKeyMode>())
                if (held.For(connection, mode) is { } key)
                    held.Forget(connection, mode, key);
    }

    private async Task<IReadOnlyList<InterfaceKeyDto>> KeysAsync(TestAccount admin, Guid connectionId) =>
        (await host.SendAsAsync(admin, new GetInterfaceKeysQuery(connectionId))).Keys;

    private Task HoldAsync(List<Guid> messages) => InScopeAsync(db => db.InterfaceMessages.IgnoreQueryFilters().Where(m => messages.Contains(m.Id))
        .ExecuteUpdateAsync(u => u.SetProperty(m => m.Outcome, InterfaceMessageOutcome.Held)));

    /// <summary>Everything sent has been worked through and answered, without the work.</summary>
    private Task AnswerAllAsync(Guid connectionId) => InScopeAsync(async db =>
    {
        await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.ConnectionId == connectionId && m.Outcome == InterfaceMessageOutcome.Waiting)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Outcome, InterfaceMessageOutcome.Stored));
        return await db.InterfaceSuggestions.IgnoreQueryFilters().Where(s => s.ConnectionId == connectionId && s.Status == InterfaceSuggestionStatus.Waiting)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, InterfaceSuggestionStatus.Rejected));
    });

    /// <summary>Every call that waits has had its draft started by itself, without the work.</summary>
    private Task DraftAllAsync(Guid connectionId) => InScopeAsync(db => db.InterfaceSuggestions.IgnoreQueryFilters()
        .Where(s => s.ConnectionId == connectionId && s.Status == InterfaceSuggestionStatus.Waiting)
        .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, InterfaceSuggestionStatus.Accepted)
            .SetProperty(s => s.DraftedForUserId, Guid.NewGuid()).SetProperty(s => s.AnsweredUtc, _time.Now.UtcDateTime)));

    private Task<List<InterfaceMessage>> MessagesAsync(Guid connectionId) => InScopeAsync(db =>
        db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.ConnectionId == connectionId).OrderBy(m => m.ReceivedUtc).ThenBy(m => m.SourceMessageId).ToListAsync());

    private Task<Guid> ConnectionAsync(Guid agencyId, string name) => InScopeAsync(db =>
        db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId && c.Name == name).Select(c => c.Id).SingleAsync());

    private async Task<long> VersionAsync(TestAccount admin, Guid connectionId) =>
        (await host.SendAsAsync(admin, new GetInterfaceConnectionQuery(connectionId))).Version;

    /// <summary>Makes the database as one seeded before this: no connection to it (what they received stays, naming nothing), no permission.</summary>
    private async Task ForgetAsync(Guid agencyId)
    {
        await InScopeAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(); // the pragma is the open connection's
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
            await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId && c.ConnectorKey != CountyJailConnector.ConnectorKey).ExecuteDeleteAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");
            var without = string.Join(AgencyRole.Separator, (await SupervisorPermissionsAsync(agencyId))
                .Where(p => p != Permissions.InterfaceRead && p != Permissions.InterfaceReview && p != Permissions.InterfaceAudit).Order(StringComparer.Ordinal));
            return await db.AgencyRoles.IgnoreQueryFilters().Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, without));
        });
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
        var left = await SupervisorPermissionsAsync(agencyId);
        Assert.DoesNotContain(Permissions.InterfaceRead, left);
        Assert.DoesNotContain(Permissions.InterfaceReview, left);
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoInterfacesTests)));

    private async Task DeactivateAsync(DemoOfficers.Officer officer)
    {
        using var scope = host.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.IgnoreQueryFilters()
            .Where(u => u.Email == officer.Email).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false)));
    }

    private async Task SwitchModuleAsync(TestAccount admin, bool on)
    {
        var module = (await host.SendAsAsync(admin, new Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules.GetAgencyModulesQuery()))
            .Single(m => m.Key == ModuleCatalog.Interfaces);
        await host.SendAsAsync(admin,
            new Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule.SetAgencyModuleCommand(ModuleCatalog.Interfaces, on, module.Version, ConfirmRestrictedAccess: on));
    }

    private async Task StartWithModuleOffAsync()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId);
        await SwitchModuleAsync(admin, on: false);
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration[DemoModules.ConfigKey] = ModuleCatalog.Interfaces;
        try
        {
            await StartAgainAsync();
        }
        finally
        {
            configuration[DemoModules.ConfigKey] = null;
        }
    }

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

    /// <summary>A host on the test's clock, whose simulator calls the in-memory server as it would call its own address.</summary>
    public sealed class CallingHost : DemoDatasetSeedTests.SeededHost
    {
        internal MovableTime Time { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Time));
                services.Replace(ServiceDescriptor.Singleton(_ => new SimulatedSystemLine(
                    Server.CreateHandler(http => http.Connection.RemoteIpAddress = IPAddress.Loopback), () => new Uri("https://localhost"))));
            });
        }
    }

    /// <summary>A clock the test moves. Each look at it is a moment later, so messages have the order they were sent in.</summary>
    internal sealed class MovableTime : TimeProvider
    {
        private long _looks;
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now.AddTicks(Interlocked.Increment(ref _looks) * TimeSpan.TicksPerMicrosecond);
    }
}
