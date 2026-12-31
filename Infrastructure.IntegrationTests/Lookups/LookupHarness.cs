using System.Collections.Concurrent;
using Infrastructure.IntegrationTests.Interfaces;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Lookups;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>
/// State and national lookups (roadmap 1G.1 PR 18a) on SQLite with the real pipeline: a switch the test speaks for, the desk and the sweep as the host runs them, a clock the
/// test moves, the field key ring, a session for each person, and every log line captured. Agency A is connected, has an ORI, and User A is an operator there.
/// </summary>
public abstract class LookupHarness : MasterIndexHarness
{
    /// <summary>What is asked and answered here: none of it may reach a log line, an audit row, an event or the database in the clear.</summary>
    protected static readonly string[] Secrets = ["QUILLFEATHER", "KZR4471", "1990-04-12", "41235678"];

    protected const string Ori = "TX0430100";
    protected const string DeviceName = "AR.TEST-01";
    protected const string SessionA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1";

    /// <summary>In agency A beside the two of the base; an active account without an operator record.</summary>
    protected static readonly Guid UserC = Guid.NewGuid();

    /// <summary>An account of agency A that is no longer active, and one of agency B.</summary>
    protected static readonly Guid LeftTheAgency = Guid.NewGuid(), OfAgencyB = Guid.NewGuid();

    private protected readonly ManualClock Time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    protected readonly ScriptedSwitch Switch = new();

    /// <summary>The same, declared as what a real switch of Texas would be: before it is asked anything the host and the agency have to give it all it takes.</summary>
    protected readonly ScriptedSwitch RealSwitch = new()
    {
        Descriptor = ScriptedSwitch.Declared with
        {
            Key = "scripted-real-switch", Name = "Scripted switch beyond this server", Transport = InterfaceTransport.HttpsOut, ReachesRealSystem = true, NeedsAgreement = true,
            SignsRequests = true, State = "TX",
        },
    };

    protected readonly InterfaceHostOptions Host = new();
    protected readonly InterfaceConnectorContract.CapturingLogs Logs = new();
    protected readonly GivenUserAgencyRoles Roles = new();
    private protected readonly GivenSessions Sessions = new();
    protected readonly SaveStop Saves = new();
    private readonly TestFieldKeys _fieldKeys = new();

    /// <summary>The session the acting person's browser is in; null for work that has none.</summary>
    protected string? Session { get; set; } = SessionA;

    protected LookupHarness()
    {
        foreach (var user in new[] { UserA, UserB, UserC })
            Roles.Give(user, RoleNames.Officer);
        Sessions.Open(SessionA, UserA, AgencyA);
        ActInRole(RoleNames.Officer);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton(Logs.Factory);
        services.AddInterfaceConnectors();
        services.AddSingleton<IInterfaceConnector>(Switch);
        services.AddSingleton<IInterfaceConnector>(RealSwitch);
        services.AddSingleton(Options.Create(Host));
        services.AddSingleton<IOptionsMonitor<InterfaceHostOptions>>(new FixedMonitor(Host));
        services.AddSingleton<IFieldProtector>(_fieldKeys.Protector);
        services.AddSingleton<IAuditIdentifierTokenizer>(new HashingTokenizer());
        services.AddSingleton<IUserRoleStore>(new GivenAccounts(
            GivenAccounts.Of(UserA, JurisdictionId, AgencyA, RoleNames.Officer), GivenAccounts.Of(UserB, JurisdictionId, AgencyA, RoleNames.Officer),
            GivenAccounts.Of(UserC, JurisdictionId, AgencyA, RoleNames.Officer), GivenAccounts.Of(LeftTheAgency, JurisdictionId, AgencyA, RoleNames.Officer) with { IsActive = false },
            GivenAccounts.Of(OfAgencyB, JurisdictionId, AgencyB, RoleNames.Officer)));
        services.AddSingleton<IUserAgencyRoles>(Roles);
        services.AddSingleton<ISessionStore>(Sessions);
        services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor>(Saves);
        services.AddSingleton<LookupDesk>();
        services.AddSingleton<ILookupDesk>(sp => sp.GetRequiredService<LookupDesk>());
        services.AddScoped<ISessionGate>(_ => new OwnGate(this));
        // The same person as the base's, in a session.
        var user = services.Last(d => d.ServiceType == typeof(ICurrentUserContext)).ImplementationFactory!;
        services.AddScoped<ICurrentUserContext>(sp => new InSession((ICurrentUserContext)user(sp), Session));
    }

    protected LookupDesk Desk => Provider.GetRequiredService<LookupDesk>();
    protected LookupHold Hold => Provider.GetRequiredService<LookupHold>();
    protected DateTime Now => Time.UtcNow;

    protected static LookupFields Plate(string plate = "KZR 4471") => new() { PlateNumber = plate, PlateState = "TX" };

    protected static LookupFields Person() => new() { LastName = "Quillfeather", FirstName = "Marisol", DateOfBirth = new DateOnly(1990, 4, 12) };

    /// <summary>Agency A as it stands before a lookup: its ORI, a live connection to the scripted switch and an operator record for User A.</summary>
    protected async Task<InterfaceConnection> SetUpAsync(Guid? agencyId = null)
    {
        var agency = agencyId ?? AgencyA;
        await SetAsync(ConfigurationKeys.AgencyOri, Ori, agency);
        await OperatorAsync(UserA, "TX-A100", agency);
        return await ConnectAsync(agency);
    }

    protected async Task<InterfaceConnection> ConnectAsync(Guid? agencyId = null, string connectorKey = ScriptedSwitch.ConnectorKey)
    {
        var connection = InterfaceConnection.Create(JurisdictionId, agencyId ?? AgencyA, connectorKey, "State switch", UserB, Now, InterfaceSystemKind.StateSwitch);
        connection.NameDevice(DeviceName, UserB, Now);
        connection.StartTesting([], UserB, Now);
        connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.StateSwitch, false, false, false, UserB, DateOnly.FromDateTime(Now), Now));
        await using var db = CreateDb();
        db.InterfaceConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection;
    }

    protected async Task<Guid> OperatorAsync(Guid userId, string stateUserId, Guid? agencyId = null, DateOnly? certifiedThrough = null, DateOnly? trained = null)
    {
        var record = LookupOperator.Record(JurisdictionId, agencyId ?? AgencyA, userId,
            new LookupOperatorDetails(stateUserId, LookupAccessLevel.InquiryOnly, false, certifiedThrough ?? new DateOnly(2027, 6, 30), trained ?? new DateOnly(2026, 6, 1)),
            DateOnly.FromDateTime(Now), Guid.NewGuid(), Now);
        await using var db = CreateDb();
        db.LookupOperators.Add(record);
        await db.SaveChangesAsync();
        return record.Id;
    }

    protected async Task SetAsync(string key, string value, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId ?? AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    protected static RunLookupCommand Ask(LookupKind kind = LookupKind.Vehicle, LookupFields? asked = null, Guid? id = null, string? reason = "Stop on Main") =>
        new(id ?? Guid.NewGuid(), kind, asked ?? Plate(), Reason: reason);

    /// <summary>Runs a lookup and waits until the switch has it.</summary>
    protected async Task<HeldLookup> RunAsync(RunLookupCommand? command = null)
    {
        command ??= Ask();
        await Send(command);
        await UntilAsync(() => Switch.Asked.Concat(RealSwitch.Asked).Any(a => a.LookupId == command.Id), "the switch was asked");
        return Hold.Find(command.Id)!;
    }

    /// <summary>Has the switch say something, and waits until it is heard and the log says it.</summary>
    protected async Task HearAsync(HeldLookup lookup, params LookupPart[] parts)
    {
        foreach (var part in parts)
        {
            var before = lookup.Facts().Revision;
            Switch.Say(lookup.Id, part);
            await UntilAsync(() => lookup.Facts().Revision > before && !lookup.Unkept, $"the desk heard {part}");
        }
    }

    /// <summary>Has the switch say that it is done, and waits until the log says so too: the tests' database is one connection, and one save at a time goes through it.</summary>
    protected async Task FinishAsync(HeldLookup lookup)
    {
        Switch.Finish(lookup.Id);
        await UntilAsync(() => !Desk.IsCarrying(lookup.Id) && !lookup.Unkept, "the desk is done with it");
    }

    protected async Task<Lookup> RowAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Lookups.IgnoreQueryFilters().AsNoTracking().Include(l => l.Sources).Include(l => l.Tokens).SingleAsync(l => l.Id == id);
    }

    protected async Task<List<AuditLogReadModel>> AuditRowsAsync(Guid lookupId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Include(a => a.Subjects)
            .Where(a => a.AggregateId == lookupId || a.Subjects.Any(s => s.RecordId == lookupId)).OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    /// <summary>One pass of the sweep as the host runs it: of a host that has run since long before the lookups, or that began at <paramref name="hostBeganAtUtc"/>.</summary>
    protected Task SweepAsync(DateTime? hostBeganAtUtc = null) => AsTheHostAsync(() =>
        new LookupSweeper(Provider.GetRequiredService<IServiceScopeFactory>(), new StartedLifetime(), Hold, Desk, Sessions, Time, Logs.Factory.CreateLogger<LookupSweeper>())
        {
            StartedAtUtc = hostBeganAtUtc ?? DateTime.UnixEpoch,
        }.RunOnceAsync(CancellationToken.None));

    protected async Task AsTheHostAsync(Func<Task> work)
    {
        var (userId, agencyId, _) = Acting;
        var session = Session;
        ActAs(Guid.Empty, Guid.Empty);
        Session = null;
        try
        {
            await work();
        }
        finally
        {
            ActAs(userId, agencyId);
            Session = session;
        }
    }

    /// <summary>Waits for what code beside the test does. The time is a guard against hanging, never what is measured.</summary>
    protected static async Task UntilAsync(Func<bool> happened, string what)
    {
        var guard = System.Diagnostics.Stopwatch.StartNew();
        while (!happened())
        {
            if (guard.Elapsed > TimeSpan.FromSeconds(60))
                Assert.Fail($"Waited a minute until {what}.");
            await Task.Delay(5);
        }
    }

    protected static void AssertHoldsNoSecret(string? text)
    {
        foreach (var secret in Secrets)
            Assert.DoesNotContain(secret, text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    public override void Dispose()
    {
        Desk.StopAsync().GetAwaiter().GetResult();
        base.Dispose();
        _fieldKeys.Dispose();
    }

    private sealed class InSession(ICurrentUserContext user, string? session) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => user.IsInRole(roleName);
        public bool HasPermission(string permission) => user.HasPermission(permission);
        public PermissionScope? ScopeOf(string permission) => user.ScopeOf(permission);
        public bool IsDemoUser => user.IsDemoUser;
        public string? SessionId => session;
    }

    private sealed class OwnGate(LookupHarness harness) : ISessionGate
    {
        public Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(
            harness.Session is not { } id ? SessionGateResult.NoSession : new SessionGateResult(harness.Sessions.Status(id)));
    }

    /// <summary>A token that says nothing of the value and is the same for the same one, as the real one's.</summary>
    private sealed class HashingTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) =>
            "t:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{identifier}|{value}")))[..40];
    }

    /// <summary>A save the test makes fail, by what it is about to write.</summary>
    protected sealed class SaveStop : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        /// <summary>Whether a save with these changes fails. Null when none does.</summary>
        public Func<DbContext, bool>? Fails { get; set; }

        /// <summary>What happens elsewhere just before a save, which waits for it. Null for nothing.</summary>
        public Func<DbContext, Task>? Meanwhile { get; set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Meanwhile is { } meanwhile)
                await meanwhile(eventData.Context!);
            return Fails?.Invoke(eventData.Context!) == true
                ? throw new DbUpdateException($"The database is away; it was given {string.Join(", ", Secrets)}.")
                : await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

/// <summary>The accounts' sessions as a test says they are.</summary>
internal sealed class GivenSessions : ISessionStore
{
    private readonly ConcurrentDictionary<string, SessionState> _sessions = new();

    public void Open(string id, Guid userId, Guid agencyId) => _sessions[id] = new SessionState(
        id, userId.ToString(), agencyId, null, "password", DateTime.UnixEpoch, DateTime.UnixEpoch, null, null, [], agencyId, agencyId, [new SessionAgency(agencyId, Guid.Empty, "Its agency", "ITS")]);

    public void End(string id) => _sessions[id] = _sessions[id] with { EndedUtc = DateTime.UnixEpoch };

    public void Lock(string id, bool locked = true) => _sessions[id] = _sessions[id] with { LockedUtc = locked ? DateTime.UnixEpoch : null };

    public void Switch(string id, Guid agencyId) =>
        _sessions[id] = _sessions[id] with { ActiveAgencyId = agencyId, UsableAgencies = [.. _sessions[id].UsableAgencies, new SessionAgency(agencyId, Guid.Empty, "Another", "OTH")] };

    public SessionGateStatus Status(string id) => _sessions.GetValueOrDefault(id) switch
    {
        null or { Ended: true } => SessionGateStatus.Ended,
        { LockedUtc: not null } => SessionGateStatus.Locked,
        _ => SessionGateStatus.Open,
    };

    public Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default) => Task.FromResult(_sessions.GetValueOrDefault(sessionId));
    public Task<SessionState?> ReadAsync(string sessionId, CancellationToken cancellationToken = default) => FindAsync(sessionId, cancellationToken);
    public Task CreateAsync(UserSession session, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(
        string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> SetActiveAgencyAsync(
        string sessionId, string userId, Guid agencyId, Guid? expected, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> ClearActiveAgencyAsync(string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> RecordActivityAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> LockAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<bool> ReauthenticatedAsync(
        string sessionId, string userId, DateTime? passwordOnlySinceUtc, bool onlyUnlocked = false, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(
        DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(
        DateTime idleSinceUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) => throw Unasked();
    public Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default) => throw Unasked();

    private static InvalidOperationException Unasked() => new("The lookups do not ask this of the sessions.");
}
