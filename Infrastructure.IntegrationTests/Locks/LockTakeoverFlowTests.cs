using Modules.Records.Domain.Warrants;
using Modules.Records.Application.Warrants.Commands;
using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverLocks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Locks;

/// <summary>
/// Issue #127, second half, through the real MediatR pipeline against in-memory SQLite: a user in
/// one of the agency's LockTakeoverRoles takes over a live lock with a reason, the audit trail
/// records who took it from whom and why, the former holder is refused and told, and the role
/// setting is enforced by the handler.
/// </summary>
public sealed class LockTakeoverFlowTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _otherAgencyId = Guid.NewGuid();
    private readonly Guid _officer = Guid.NewGuid();
    private readonly Guid _supervisor = Guid.NewGuid();
    private readonly Guid _otherAgencyOfficer = Guid.NewGuid();
    private Guid _currentUser;
    private readonly RaceAhead _race = new();
    private string[] _currentRoles = [RoleNames.Officer];

    private const string Reason = "Officer went off shift with the report open";

    public LockTakeoverFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var users = new StubUsers(new()
        {
            [_officer] = ("Officer Riley", _agencyId),
            [_supervisor] = ("Sgt. Moreno", _agencyId),
            [_otherAgencyOfficer] = ("Deputy Hale", _otherAgencyId),
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserLookupService>(users);
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection).AddInterceptors(_race));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new SwitchableTenant(_jurisdictionId, _agencyId, () => _currentUser));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_currentUser));
        services.AddScoped<ICurrentUserContext>(_ => new TestCurrentUser(_currentRoles));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task Supervisor_TakesOverAnOfficersLiveLock_AndTheAuditNamesBothAndTheReason()
    {
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        AsSupervisor();
        Assert.True(await Send(new CanTakeOverLocksQuery()));
        await Send(new TakeOverIncidentLockCommand(incidentId, Reason));

        var dto = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.True(dto!.IsLocked);
        Assert.Equal(_supervisor, dto.LockedByUserId);
        await AssertReadModelHolder(incidentId, _supervisor);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == incidentId && a.ActionType == "LockOverridden");
        Assert.Equal("IncidentLockOverridden", row.EventType);
        Assert.Equal("Warning", row.Severity);
        Assert.Equal(_supervisor, row.UserId);
        Assert.Equal("Sgt. Moreno", row.UserDisplayName);
        Assert.Equal($"Incident lock taken over from Officer Riley. Reason: {Reason}", row.Message);
        Assert.Contains(_officer.ToString(), row.Payload);
        Assert.Contains(Reason, row.Payload);

        // The new holder works with the ordinary context: modify mode just goes on from here.
        await Send(new UpdateIncidentDetailsCommand(incidentId,
            new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Finished by the sergeant" }));
        await Send(new ReleaseIncidentLockCommand(incidentId));
    }

    [Fact]
    public async Task FormerHolder_IsRefusedOnSaveRenewAndRelease_AndToldWhoTookTheLock()
    {
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));
        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(incidentId)));

        AsSupervisor();
        await Send(new TakeOverIncidentLockCommand(incidentId, Reason));
        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(incidentId)));

        AsOfficer();
        var save = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(incidentId,
            new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Officer's late edit" })));
        Assert.StartsWith("record.lock.", save.Code);
        var renew = await Assert.ThrowsAsync<DomainException>(() => Send(new RenewIncidentLockCommand(incidentId)));
        Assert.Equal("record.lock.required", renew.Code);
        var release = await Assert.ThrowsAsync<DomainException>(() => Send(new ReleaseIncidentLockCommand(incidentId)));
        Assert.Equal("record.lock.release.denied", release.Code);

        var notice = await Send(new GetLockTakeoverNoticeQuery(incidentId));
        Assert.NotNull(notice);
        Assert.Equal(_supervisor, notice!.TakenByUserId);
        Assert.Equal("Sgt. Moreno", notice.TakenByName);
        Assert.Equal(Reason, notice.Reason);

        // Once the sergeant is done and the officer locks the record again, the notice is spent.
        AsSupervisor();
        await Send(new ReleaseIncidentLockCommand(incidentId));
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));
        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(incidentId)));
    }

    /// <summary>
    /// A lock taken over twice: the first holder is still told who took it from them, and why, not refused with a
    /// generic lock error because the latest takeover took it from someone else.
    /// </summary>
    [Fact]
    public async Task FormerHolder_IsStillTold_AfterTheLockIsTakenOverAgain()
    {
        var incidentId = await SeedIncidentAsync();
        var lieutenant = Guid.NewGuid();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));
        AsSupervisor();
        await Send(new TakeOverIncidentLockCommand(incidentId, Reason));
        As(lieutenant, RoleNames.Supervisor);
        await Send(new TakeOverIncidentLockCommand(incidentId, "Sergeant called out to a scene"));

        AsOfficer();
        var officersNotice = await Send(new GetLockTakeoverNoticeQuery(incidentId));
        Assert.Equal((_supervisor, Reason), (officersNotice!.TakenByUserId, officersNotice.Reason));

        AsSupervisor();
        var sergeantsNotice = await Send(new GetLockTakeoverNoticeQuery(incidentId));
        Assert.Equal((lieutenant, "Sergeant called out to a scene"), (sergeantsNotice!.TakenByUserId, sergeantsNotice.Reason));
    }

    /// <summary>
    /// 1.25 PR 7: a user whose lock was taken over and who takes it back in turn holds the lock again, so they are no
    /// longer told it was taken from them (the notice was stale: a takeover records LockOverridden, not LockAcquired).
    /// The one it is taken back from is told, and each takeover is still audited once, as LockOverridden.
    /// </summary>
    [Fact]
    public async Task AUserWhoTakesTheLockBack_IsNoLongerToldItWasTaken()
    {
        var incidentId = await SeedIncidentAsync();
        var lieutenant = Guid.NewGuid();
        AsSupervisor();
        await Send(new AcquireIncidentLockCommand(incidentId));
        As(lieutenant, RoleNames.Supervisor);
        await Send(new TakeOverIncidentLockCommand(incidentId, "Sergeant called out to a scene"));
        AsSupervisor();
        Assert.Equal(lieutenant, (await Send(new GetLockTakeoverNoticeQuery(incidentId)))!.TakenByUserId);

        await Send(new TakeOverIncidentLockCommand(incidentId, "Back from the scene"));

        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(incidentId)));
        As(lieutenant, RoleNames.Supervisor);
        var lieutenantsNotice = await Send(new GetLockTakeoverNoticeQuery(incidentId));
        Assert.Equal((_supervisor, "Back from the scene"), (lieutenantsNotice!.TakenByUserId, lieutenantsNotice.Reason));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lockTrail = await db.AuditLogReadModels
            .Where(a => a.AggregateId == incidentId && a.ActionType.StartsWith("Lock"))
            .OrderBy(a => a.OccurredOnUtc)
            .Select(a => new { a.ActionType, a.UserId })
            .ToListAsync();
        Assert.Equal(
            [("LockAcquired", (Guid?)_supervisor), ("LockOverridden", lieutenant), ("LockOverridden", _supervisor)],
            lockTrail.Select(a => (a.ActionType, a.UserId)));
    }

    [Fact]
    public async Task Officer_IsRefusedByDefault_AndTheLockStaysPut()
    {
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        As(Guid.NewGuid(), RoleNames.Officer);
        Assert.False(await Send(new CanTakeOverLocksQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new TakeOverIncidentLockCommand(incidentId, Reason)));

        await AssertReadModelHolder(incidentId, _officer);
        await AssertNoTakeoverAudited(incidentId);
    }

    [Fact]
    public async Task AgencySetting_DecidesWhichRolesMayTakeOver()
    {
        await SetConfigAsync(ConfigurationKeys.LockTakeoverRoles, "Officer");
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        // Supervisor is no longer in the list ...
        AsSupervisor();
        Assert.False(await Send(new CanTakeOverLocksQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new TakeOverIncidentLockCommand(incidentId, Reason)));

        // ... and an officer now is.
        var otherOfficer = Guid.NewGuid();
        As(otherOfficer, RoleNames.Officer);
        await Send(new TakeOverIncidentLockCommand(incidentId, Reason));
        await AssertReadModelHolder(incidentId, otherOfficer);
    }

    [Fact]
    public async Task A_role_the_agency_made_takes_over_where_the_setting_names_it_until_it_is_retired()
    {
        // Roadmap 1.3R, R16: named by the agency's name for it, stored and checked by its key. Nobody can be given such a role
        // before PR 5b, so the account here is told it holds one.
        const string key = "custom-abcdef123456";
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AgencyRoles.Add(AgencyRole.CreateCustom(_jurisdictionId, _agencyId, key, "Night sergeant", null, RoleNames.Supervisor,
                [Permissions.RecordsRead, Permissions.RecordsWrite], null));
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(_agencyId);
        }
        As(Guid.NewGuid(), RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Night sergeant"));
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        AsSupervisor();
        Assert.False(await Send(new CanTakeOverLocksQuery()));
        As(_supervisor, RoleNames.Officer, key);
        Assert.True(await Send(new CanTakeOverLocksQuery()));
        await Send(new TakeOverIncidentLockCommand(incidentId, Reason));
        await AssertReadModelHolder(incidentId, _supervisor);

        // Retiring is refused while the setting names the role; retired some other way, it confers nothing (R5).
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.AgencyRoles.SingleAsync(r => r.RoleName == key)).Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc));
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(_agencyId);
        }
        Assert.False(await Send(new CanTakeOverLocksQuery()));
    }

    [Fact]
    public async Task SettingNone_TurnsTakeoverOffForEveryone()
    {
        await SetConfigAsync(ConfigurationKeys.LockTakeoverRoles, "None");
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        As(Guid.NewGuid(), RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new TakeOverIncidentLockCommand(incidentId, Reason)));
        await AssertNoTakeoverAudited(incidentId);
    }

    [Fact]
    public async Task InvalidSetting_IsRefused()
    {
        As(Guid.NewGuid(), RoleNames.Admin);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Supervisor,Dispatcher")));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, " ")));
    }

    [Fact]
    public async Task Takeover_NeedsAReason()
    {
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        AsSupervisor();
        await Assert.ThrowsAsync<ValidationException>(() => Send(new TakeOverIncidentLockCommand(incidentId, "  ")));
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new TakeOverIncidentLockCommand(incidentId, new string('x', 251))));
        await AssertReadModelHolder(incidentId, _officer);
    }

    [Fact]
    public async Task UnlockedRecord_IsAcquiredNotTakenOver()
    {
        var incidentId = await SeedIncidentAsync();
        AsSupervisor();
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new TakeOverIncidentLockCommand(incidentId, Reason)));
        Assert.Equal("record.lock.takeover.free", ex.Code);
    }

    public static TheoryData<string> OtherRecordTypes => ["arrest", "citation", "name", "location", "narrative", "property", "protection-order", "vehicle"];

    [Theory]
    [MemberData(nameof(OtherRecordTypes))]
    public async Task EveryLockableRecordType_CanBeTakenOver_AndIsAudited(string type)
    {
        var id = await SeedAsync(type);
        AsOfficer();
        await AcquireAsync(type, id);
        Assert.False(await Send(new CanTakeOverRecordLockQuery(Record(type), id)));

        // The advice agrees with the takeover: offered to the supervisor, then not, once the lock is theirs.
        AsSupervisor();
        Assert.True(await Send(new CanTakeOverRecordLockQuery(Record(type), id)));
        await TakeOverAsync(type, id);
        Assert.False(await Send(new CanTakeOverRecordLockQuery(Record(type), id)));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == id && a.ActionType == "LockOverridden");
        Assert.Equal(_supervisor, row.UserId);
        Assert.Contains("taken over from Officer Riley", row.Message);
        Assert.Equal(_supervisor, await HolderAsync(db, type, id));

        AsOfficer();
        var notice = await Send(new GetLockTakeoverNoticeQuery(id));
        Assert.Equal(_supervisor, notice!.TakenByUserId);
    }

    [Fact]
    public async Task SharedNameLockedByAnotherAgency_CannotBeTakenOver()
    {
        var nameId = await SeedAsync("name");
        As(_otherAgencyOfficer, RoleNames.Officer);
        await Send(new AcquireNameLockCommand(nameId));

        AsSupervisor();
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Name, nameId)));
        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new TakeOverNameLockCommand(nameId, Reason)));
        Assert.Contains("another agency", ex.Message);
    }

    /// <summary>
    /// 1.25 PR 6: a record the caller cannot reach answers no, as the takeover refuses it: another agency's arrest
    /// (the agency filter hides it), and a narrative attached to no record (only its author reaches it), whose access
    /// check refuses it as not found.
    /// </summary>
    [Fact]
    public async Task ARecordTheCallerCannotReach_IsNotOfferedForTakeover()
    {
        Guid arrestId, narrativeId;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var arrest = new Arrest(_jurisdictionId, _otherAgencyId, null, DateTime.UtcNow.AddDays(-1), "AR-9", null);
            arrest.AcquireLock(new UserModificationContext(_otherAgencyOfficer), TimeSpan.FromMinutes(30));
            var narrative = new Narrative(_jurisdictionId, "Note", "Unattached");
            narrative.AcquireLock(new UserModificationContext(_officer), TimeSpan.FromHours(4), _agencyId);
            db.Arrests.Add(arrest);
            db.Narratives.Add(narrative);
            await db.SaveChangesAsync();
            (arrestId, narrativeId) = (arrest.Id, narrative.Id);
        }

        AsSupervisor();
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Arrest, arrestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TakeOverArrestLockCommand(arrestId, Reason)));
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Narrative, narrativeId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TakeOverNarrativeLockCommand(narrativeId, Reason)));
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Incident, Guid.NewGuid())));
    }

    /// <summary>
    /// 1.16 PR 4: a warrant's lock is taken over and audited like every other record's, by a supervisor from a records
    /// clerk (an officer cannot hold it: only writers edit a warrant's facts), and the former holder is told. A sealed
    /// warrant's lock is offered only to a reader of sealed warrants, and its takeover keeps no typed reason (D21).
    /// </summary>
    [Fact]
    public async Task AWarrantsLock_IsTakenOverAndAudited_AndASealedOnesOnlyByAReaderOfSealedWarrants()
    {
        var id = await SeedAsync("warrant");
        As(_officer, RoleNames.Records);
        await Send(new AcquireWarrantLockCommand(id));
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Warrant, id)));

        AsSupervisor();
        Assert.True(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Warrant, id)));
        await Send(new TakeOverWarrantLockCommand(id, Reason, ExpectedHolderUserId: _officer));
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == id && a.ActionType == "LockOverridden");
            Assert.Equal(_supervisor, row.UserId);
            Assert.Contains("taken over from Officer Riley", row.Message);
            Assert.Equal(_supervisor, await db.Warrants.Where(w => w.Id == id).Select(w => w.LockedByUserId).SingleAsync());
        }
        As(_officer, RoleNames.Records);
        var notice = await Send(new GetLockTakeoverNoticeQuery(id));
        Assert.Equal(_supervisor, notice!.TakenByUserId);
        Assert.Equal(Reason, notice.Reason);

        var sealedId = await SeedAsync("sealed-warrant");
        As(_officer, RoleNames.Records);
        await Send(new AcquireWarrantLockCommand(sealedId));
        AsSupervisor(); // reads warrants, not sealed ones: the warrant is not there for them
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Warrant, sealedId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TakeOverWarrantLockCommand(sealedId, Reason)));

        As(_supervisor, RoleNames.Supervisor, RoleNames.Records); // and now may read them
        Assert.True(await Send(new CanTakeOverRecordLockQuery(LockableRecord.Warrant, sealedId)));
        await Send(new TakeOverWarrantLockCommand(sealedId, Reason));
        As(_officer, RoleNames.Records);
        Assert.Equal(WarrantLockHandlers.SealedTakeoverReason, (await Send(new GetLockTakeoverNoticeQuery(sealedId)))!.Reason);
    }

    private static LockableRecord Record(string type) => type switch
    {
        "arrest" => LockableRecord.Arrest,
        "citation" => LockableRecord.Citation,
        "name" => LockableRecord.Name,
        "location" => LockableRecord.Location,
        "narrative" => LockableRecord.Narrative,
        "property" => LockableRecord.PropertyItem,
        "protection-order" => LockableRecord.ProtectionOrder,
        "vehicle" => LockableRecord.Vehicle,
        _ => LockableRecord.Incident,
    };

    [Fact]
    public async Task TheLoserOfTwoSimultaneousTakeovers_IsToldInWords()
    {
        var incidentId = await SeedIncidentAsync();
        AsOfficer();
        await Send(new AcquireIncidentLockCommand(incidentId));

        // Another supervisor's takeover lands between this one reading the incident and saving it.
        AsSupervisor();
        _race.Arm(incidentId);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new TakeOverIncidentLockCommand(incidentId, Reason)));

        Assert.Equal("record.lock.takeover.conflict", ex.Code);
        Assert.Equal("Someone else took over or changed this lock first. Reload and try again.", ex.Message);
        await AssertNoTakeoverAudited(incidentId);
    }

    // ---------------------------------------------------------------------------------------

    private void AsOfficer() => As(_officer, RoleNames.Officer);
    private void AsSupervisor() => As(_supervisor, RoleNames.Supervisor);

    private void As(Guid userId, params string[] roles)
    {
        _currentUser = userId;
        _currentRoles = roles;
    }

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task SetConfigAsync(string key, string value)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SeedIncidentAsync()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Theft" }
        });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    private async Task<Guid> SeedAsync(string type)
    {
        if (type == "narrative")
        {
            var incidentId = await SeedIncidentAsync();
            AsOfficer();
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Initial Report", "On arrival..."));
            using var s = _provider.CreateScope();
            return await s.ServiceProvider.GetRequiredService<AppDbContext>().Narratives.Select(n => n.Id).SingleAsync();
        }

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Guid id;
        switch (type)
        {
            case "arrest":
                var arrest = new Arrest(_jurisdictionId, _agencyId, null, DateTime.UtcNow.AddDays(-1), "AR-1", null);
                db.Arrests.Add(arrest);
                id = arrest.Id;
                break;
            case "citation":
                var citation = new Citation(_jurisdictionId, _agencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1");
                db.Citations.Add(citation);
                id = citation.Id;
                break;
            case "name":
                var name = new Name(_jurisdictionId, _agencyId, NameTypes.Person, "DOYLE", "MARTY", null, null, null,
                    new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
                db.Names.Add(name);
                id = name.Id;
                break;
            case "location":
                var location = new LocationFactory().Create(_jurisdictionId, "Main St", "Austin", streetNumber: "100");
                db.Locations.Add(location);
                id = location.Id;
                break;
            case "property":
                var item = new PropertyItem(_jurisdictionId, _agencyId, new PropertyItemDetails
                {
                    PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.None, Description = "Laptop"
                });
                db.PropertyItems.Add(item);
                id = item.Id;
                break;
            case "vehicle":
                var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails
                {
                    VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord"
                }, DateTime.UtcNow.Date);
                db.Vehicles.Add(vehicle);
                id = vehicle.Id;
                break;
            case "protection-order":
                var issued = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
                var order = new ProtectionOrderFactory().Create(_jurisdictionId, _agencyId, new ProtectionOrderDetails
                {
                    TypeId = Guid.NewGuid(),
                    IssuingCourtName = "County Court at Law No. 2",
                    IssuedOn = issued,
                    ReceivedOn = issued,
                    Parties =
                    [
                        new(null, ProtectionOrderPartyRole.Restrained, Guid.NewGuid()),
                        new(null, ProtectionOrderPartyRole.Protected, Guid.NewGuid()),
                    ],
                }, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, issued.AddDays(60)), issued.AddDays(2), _officer);
                db.ProtectionOrders.Add(order);
                id = order.Id;
                break;
            case "warrant" or "sealed-warrant":
                var today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
                var warrant = new WarrantFactory().Create(_jurisdictionId, _agencyId, new WarrantDetails
                {
                    TypeId = Guid.NewGuid(),
                    WarrantNumber = "W-TAKEOVER-1",
                    IssuingCourtName = "Sample County Court at Law No. 1",
                    IssuedOn = today.AddDays(-3),
                    ReceivedOn = today.AddDays(-2),
                    SubjectNameId = Guid.NewGuid(),
                    SubjectNameAsOnWarrant = "SAMPLE, PAT",
                    Level = WarrantLevel.Misdemeanor,
                    Charges = [new(null, "Theft")],
                    Extradition = ExtraditionLimit.Full,
                }, today, _supervisor);
                if (type == "sealed-warrant")
                    warrant.Seal("Sealed indictment", new UserModificationContext(_supervisor));
                db.Warrants.Add(warrant);
                id = warrant.Id;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }

        await db.SaveChangesAsync();
        return id;
    }

    private Task AcquireAsync(string type, Guid id) => type switch
    {
        "arrest" => Send(new AcquireArrestLockCommand(id)),
        "citation" => Send(new AcquireCitationLockCommand(id)),
        "name" => Send(new AcquireNameLockCommand(id)),
        "location" => Send(new AcquireLocationLockCommand(id)),
        "narrative" => Send(new AcquireNarrativeLockCommand(id)),
        "property" => Send(new AcquirePropertyItemLockCommand(id)),
        "protection-order" => Send(new AcquireProtectionOrderLockCommand(id)),
        "vehicle" => Send(new AcquireVehicleLockCommand(id)),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private Task TakeOverAsync(string type, Guid id) => type switch
    {
        "arrest" => Send(new TakeOverArrestLockCommand(id, Reason)),
        "citation" => Send(new TakeOverCitationLockCommand(id, Reason)),
        "name" => Send(new TakeOverNameLockCommand(id, Reason)),
        "location" => Send(new TakeOverLocationLockCommand(id, Reason)),
        "narrative" => Send(new TakeOverNarrativeLockCommand(id, Reason)),
        "property" => Send(new TakeOverPropertyItemLockCommand(id, Reason)),
        "protection-order" => Send(new TakeOverProtectionOrderLockCommand(id, Reason)),
        "vehicle" => Send(new TakeOverVehicleLockCommand(id, Reason)),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private static async Task<Guid?> HolderAsync(AppDbContext db, string type, Guid id) => type switch
    {
        "arrest" => await db.Arrests.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "citation" => await db.Citations.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "name" => await db.Names.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "location" => await db.Locations.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "narrative" => await db.Narratives.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "property" => await db.PropertyItems.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "protection-order" => await db.ProtectionOrders.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        "vehicle" => await db.Vehicles.Where(r => r.Id == id).Select(r => r.LockedByUserId).SingleAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private async Task AssertReadModelHolder(Guid incidentId, Guid holder)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rm = await db.IncidentReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == incidentId);
        Assert.True(rm.IsLocked);
        Assert.Equal(holder, rm.LockedByUserId);
    }

    private async Task AssertNoTakeoverAudited(Guid recordId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.AuditLogReadModels.AnyAsync(a => a.AggregateId == recordId && a.ActionType == "LockOverridden"));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>
    /// When armed, changes the incident's row version just before the next save, as another user's save
    /// committed in the meantime would, so that save fails its concurrency check.
    /// </summary>
    private sealed class RaceAhead : SaveChangesInterceptor
    {
        private Guid? _incidentId;

        public void Arm(Guid incidentId) => _incidentId = incidentId;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_incidentId is { } id && eventData.Context is { } db)
            {
                _incidentId = null;
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE Incidents SET RowVersion = randomblob(16) WHERE Id = {0}", [id], cancellationToken);
            }
            return result;
        }
    }

    private sealed class SwitchableTenant(Guid jurisdiction, Guid agency, Func<Guid> user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user();
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class StubUsers(Dictionary<Guid, (string Name, Guid AgencyId)> users) : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(users.TryGetValue(userId, out var u) ? u.Name : null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(
            IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(userIds.Where(users.ContainsKey).Distinct().ToDictionary(id => id, id => users[id].Name));

        public Task<Guid?> GetAgencyIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(users.TryGetValue(userId, out var u) ? u.AgencyId : (Guid?)null);
    }
}
