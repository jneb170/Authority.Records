using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.WorkNotices;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Who is told that a connection's automatic acceptance stopped (roadmap 1G.0 PR 23, automatic acceptance, A18): one line in the
/// interfaces alert, and one notification to each person who may start it again, written in the engine's own pass with nobody signed in.
/// </summary>
public sealed class AcceptanceStopToldTests : AcceptanceStopHarness
{
    private static readonly Guid Clerk = Guid.NewGuid(), FormerAdmin = Guid.NewGuid(), AdminElsewhere = Guid.NewGuid();

    private readonly GivenUserAgencyRoles _roles = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        // Two administrators of the agency, a records clerk, an administrator whose account is switched off and one of another agency.
        _roles.Give(UserA, RoleNames.Admin);
        _roles.Give(UserB, RoleNames.Admin);
        _roles.Give(Clerk, RoleNames.Records);
        _roles.Give(FormerAdmin, RoleNames.Admin);
        _roles.Give(AdminElsewhere, RoleNames.Admin);
        services.AddSingleton<IUserAgencyRoles>(_roles);
        services.AddSingleton<IUserRoleStore>(new GivenAccounts(
            Account(UserA, AgencyA, RoleNames.Admin), Account(UserB, AgencyA, RoleNames.Admin), Account(Clerk, AgencyA, RoleNames.Records),
            Account(FormerAdmin, AgencyA, RoleNames.Admin) with { IsActive = false }, Account(AdminElsewhere, AgencyB, RoleNames.Admin)));
    }

    private UserRoleAccount Account(Guid user, Guid agency, string role) => GivenAccounts.Of(user, JurisdictionId, agency, role);

    private async Task<List<WorkNotice>> NoticesAsync()
    {
        await using var db = CreateDb();
        return await db.WorkNotices.IgnoreQueryFilters().AsNoTracking().OrderBy(n => n.UserId).ToListAsync();
    }

    private async Task<MyNoticesDto> ToldAsync(Guid user, IReadOnlySet<string>? with = null)
    {
        ActAs(user, AgencyA);
        ActWith(with);
        try
        {
            return await Send(new GetMyNoticesQuery());
        }
        finally
        {
            AsAdmin();
        }
    }

    private async Task<InterfaceAlertDto> AlertAsync()
    {
        AsAdmin();
        return await Send(new GetInterfaceAlertQuery());
    }

    [Fact]
    public async Task A_stop_the_engine_made_tells_each_person_who_may_start_it_again_once_and_the_alert_names_the_connection()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));
        // Nothing stopped: nobody is told, and the alert has nothing.
        Assert.Empty(await NoticesAsync());
        Assert.Empty((await AlertAsync()).Problems);

        // The sixth meets the limit in the engine's pass, with nobody signed in.
        await SystemSendsAsync(connection, Call(6));

        var notices = await NoticesAsync();
        Assert.Equal(new[] { UserA, UserB }.Order(), notices.Select(n => n.UserId).Order());
        Assert.All(notices, n => Assert.Equal(
            (WorkNoticeKinds.AcceptanceStopped, WorkNoticeRecordTypes.InterfaceConnection, connection.Id, connection.Id, Guid.Empty, AgencyA, (DateTime?)null),
            (n.Kind, n.RecordType, n.RecordId, n.AboutId, n.ByUserId, n.AgencyId, n.ClearedAtUtc)));

        // Each reads it as the connection, by its name, from nobody.
        var told = Assert.Single((await ToldAsync(UserB)).Items);
        Assert.Equal((WorkNoticeKinds.AcceptanceStopped, WorkNoticeRecordTypes.InterfaceConnection, connection.Id, connection.Name, 0L, null),
            (told.Kind, told.RecordType, told.RecordId, told.Identifier, told.RecordNumber, told.ByName));
        Assert.Equal(AuditSubject.ById(WorkNoticeRecordTypes.InterfaceConnection, connection.Id), told.GetAuditSubject());

        // The alert: one line for the connection, from the moment of the stop, with why.
        var problem = Assert.Single((await AlertAsync()).Problems);
        var stopped = await StoredAsync(connection);
        Assert.Equal((connection.Id, true, InterfaceAcceptanceStopReasons.TooMany, stopped.AcceptanceStoppedUtc, stopped.AcceptanceStoppedUtc, 0, 0),
            (problem.ConnectionId, problem.AcceptanceStopped, problem.AcceptanceStopReason, problem.SinceUtc, problem.LatestUtc, problem.Held, problem.Failed));

        // What arrives while it is stopped tells nobody again.
        await SystemSendsAsync(connection, Call(7));
        Assert.Equal(2, (await NoticesAsync()).Count);
        Assert.Single((await AlertAsync()).Problems);
    }

    [Fact]
    public async Task The_stop_is_one_row_of_the_audit_log_by_nobody_and_starting_again_is_one_by_the_person_who_did()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        async Task<List<(Guid? User, string Message)>> AuditAsync()
        {
            await using var db = CreateDb();
            return [.. (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.AggregateId == connection.Id && a.Message.Contains("automatic acceptance"))
                    .OrderBy(a => a.OccurredOnUtc).ToListAsync())
                .Select(a => (a.UserId, a.Message))];
        }

        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Empty(await AuditAsync());

        // The engine's pass stops it: the notification beside it adds no row, and names nobody.
        await SystemSendsAsync(connection, Call(6));
        var stop = Assert.Single(await AuditAsync());
        Assert.True(stop.User is null || stop.User == Guid.Empty, $"The stop names {stop.User}.");
        Assert.Contains("automatic acceptance stopped", stop.Message, StringComparison.OrdinalIgnoreCase);
        // What arrives while it is stopped is no second stop.
        await SystemSendsAsync(connection, Call(7));
        Assert.Single(await AuditAsync());

        AsAdmin();
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.CauseFixed));
        var rows = await AuditAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(UserA, rows[1].User);
        Assert.Contains("automatic acceptance started again", rows[1].Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_stop_a_new_matching_had_follow_is_the_systems_in_the_audit_log_and_putting_it_live_is_the_persons()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);

        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);

        await using var db = CreateDb();
        var stop = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.AggregateId == connection.Id && a.Message.Contains("automatic acceptance stopped")).ToListAsync());
        Assert.Null(stop.UserId);
        Assert.Contains(Audit.Entries, e => e.EventType == nameof(PutInterfaceMappingLiveCommand) && e.UserId == UserA);
    }

    [Fact]
    public async Task Only_who_may_open_the_connection_and_start_it_again_reads_the_notification()
    {
        var connection = await StoppedByTheHourAsync();
        var admin = RolePermissions.For(RoleNames.Admin);

        Assert.Single((await ToldAsync(UserA)).Items);
        // The permission was taken since: the notification goes with it, uncounted and unexplained.
        foreach (var lost in new[] { Permissions.InterfaceActivate, Permissions.InterfaceRead })
        {
            var told = await ToldAsync(UserA, admin.Where(p => p != lost).ToHashSet(StringComparer.Ordinal));
            Assert.Equal((0, 0), (told.Items.Count, told.TotalCount));
        }
        // Nobody else was written one: not the clerk, the account that is switched off, or another agency's administrator.
        Assert.DoesNotContain(await NoticesAsync(), n => n.UserId == Clerk || n.UserId == FormerAdmin || n.UserId == AdminElsewhere);

        // A retired connection is nobody's to start again.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, InterfaceConnectionStatus.Retired)));
        Assert.Empty((await ToldAsync(UserA)).Items);
        Assert.Empty((await AlertAsync()).Problems);
    }

    [Fact]
    public async Task Starting_again_settles_it_for_everybody_and_a_later_stop_tells_them_anew()
    {
        var connection = await StoppedByTheHourAsync();
        Assert.Single((await ToldAsync(UserB)).Items);

        // One administrator answers it: the other has nothing left to do, and the alert is gone.
        AsAdmin();
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        Assert.All(await NoticesAsync(), n => Assert.NotNull(n.ClearedAtUtc));
        Assert.Empty((await ToldAsync(UserA)).Items);
        Assert.Empty((await ToldAsync(UserB)).Items);
        Assert.Empty((await AlertAsync()).Problems);

        // The stop's event delivered once more by the outbox, late, brings nothing back: the stop it told of is answered.
        await Publish(new InterfaceConnectionChangedDomainEvent(
            connection.Id, AgencyA, connection.Name, "automatic acceptance stopped", InterfaceAcceptanceTurn.Stopped));
        Assert.Empty((await ToldAsync(UserB)).Items);

        // It stops again an hour on, when five more have been accepted: the same two rows say so, as new.
        Time.Advance(TimeSpan.FromHours(2));
        for (var call = 11; call <= 16; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);
        var notices = await NoticesAsync();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, n => Assert.Null(n.ClearedAtUtc));
        Assert.Single((await ToldAsync(UserB)).Items);

        // And the same event twice while it stands tells nobody twice and clears nothing.
        await Publish(new InterfaceConnectionChangedDomainEvent(
            connection.Id, AgencyA, connection.Name, "automatic acceptance stopped", InterfaceAcceptanceTurn.Stopped)
        { OccurredOnUtc = notices[0].HappenedAtUtc });
        Assert.Equal(2, (await NoticesAsync()).Count(n => n.ClearedAtUtc is null));
    }

    [Fact]
    public async Task Whoever_put_the_new_matching_live_is_not_told_of_the_stop_that_followed()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);

        // As the first administrator, saying nothing about acceptance: the dialog told them.
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);

        Assert.Equal(InterfaceAcceptanceStopReasons.MappingChanged, (await StoredAsync(connection)).AcceptanceStopReason);
        var notice = Assert.Single(await NoticesAsync());
        Assert.Equal((UserB, UserA), (notice.UserId, notice.ByUserId));
        Assert.Empty((await ToldAsync(UserA)).Items);
        // The other administrator reads it from nobody: the stop is the system's.
        Assert.Null(Assert.Single((await ToldAsync(UserB)).Items).ByName);
        // The alert is for both.
        Assert.Equal(InterfaceAcceptanceStopReasons.MappingChanged, Assert.Single((await AlertAsync()).Problems).AcceptanceStopReason);
    }

    [Fact]
    public async Task The_engine_may_write_that_notification_and_no_other()
    {
        var (connectionId, report) = (Guid.NewGuid(), Guid.NewGuid());

        using (InterfaceEngineWork.Begin())
        {
            await using var db = CreateDb();
            db.WorkNotices.Add(new WorkNotice(
                JurisdictionId, AgencyA, UserB, WorkNoticeKinds.Returned, PinnedRecordTypes.Incident, report, report, UserA, Time.GetUtcNow().UtcDateTime));
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains(nameof(WorkNotice), refused.Message, StringComparison.Ordinal);
        }
        using (InterfaceEngineWork.Begin())
        {
            await using var db = CreateDb();
            db.WorkNotices.Add(new WorkNotice(
                JurisdictionId, AgencyA, UserB, WorkNoticeKinds.AcceptanceStopped, WorkNoticeRecordTypes.InterfaceConnection, connectionId, connectionId,
                Guid.Empty, Time.GetUtcNow().UtcDateTime));
            await db.SaveChangesAsync();
        }
        Assert.Equal(WorkNoticeKinds.AcceptanceStopped, Assert.Single(await NoticesAsync()).Kind);
    }
}
