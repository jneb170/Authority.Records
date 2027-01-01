using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Search;
using Modules.Records.Application.WorkNotices;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3, "Modules switched off": a module an agency switches off takes its permissions from everyone in that
/// agency, through the same check every guard asks, and only in that agency. Runs the real pipeline against SQLite
/// with a current user that asks the agency's roles and modules, as the UI host's does.
/// </summary>
public sealed class AgencyModulesTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();

    public AgencyModulesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddSingleton(_actor);
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.NewGuid()));
        services.AddScoped<ICurrentUserContext, AgencyRoleUser>();
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();
        services.AddSingleton<IUserRoleStore, NoAccountsRoleStore>(); // the role edit reads it (separation of duties)
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task An_agency_that_changed_nothing_uses_every_module()
    {
        ActAs(RoleNames.Admin, AgencyA);

        var modules = await Send(new GetAgencyModulesQuery());

        Assert.Equal(ModuleCatalog.All.Select(m => m.Key), modules.Select(m => m.Key));
        Assert.All(modules, m => Assert.True(m.IsSwitchedOn && m.IsEnabled));
        Assert.All(modules, m => Assert.Equal(0, m.Version));
        Assert.Contains(Permissions.ArrestWrite, modules.Single(m => m.Key == ModuleCatalog.Arrests).Permissions);
    }

    [Fact]
    public async Task Switching_records_release_off_refuses_the_request_log_but_keeps_recording_pseudonyms()
    {
        ActAs(RoleNames.Records, AgencyA);
        Assert.Empty((await Send(new GetReleaseRequestsQuery())).Items);

        ActAs(RoleNames.Admin, AgencyA);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Release, Enabled: false, ExpectedVersion: 0));

        ActAs(RoleNames.Records, AgencyA);
        // Refused as the agency's choice, naming the module, not as the user's role (roadmap 1.3).
        var off = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() => Send(new GetReleaseRequestsQuery()));
        Assert.Equal(ModuleCatalog.Release, off.Module.Key);
        Assert.False(CurrentUserHas(Permissions.ReleaseRead));
        Assert.False(CurrentUserHas(Permissions.ReleaseIssue));
        // A pseudonym protects the victim whether or not the agency uses the request log (D23).
        Assert.True(CurrentUserHas(Permissions.RecordsPseudonym));

        ActAs(RoleNames.Records, AgencyB);
        Assert.Empty((await Send(new GetReleaseRequestsQuery())).Items);
    }

    [Fact]
    public async Task Switching_a_module_off_refuses_its_requests_in_that_agency_only()
    {
        ActAs(RoleNames.Officer, AgencyA);
        Assert.Null(await Send(new GetArrestByIdQuery(Guid.NewGuid()))); // also caches agency A's modules

        ActAs(RoleNames.Admin, AgencyA);
        var version = await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: false, ExpectedVersion: 0));

        foreach (var role in new[] { RoleNames.Officer, RoleNames.Supervisor, RoleNames.Admin })
        {
            ActAs(role, AgencyA);
            // Refused as the agency's choice, naming the module, not as the user's role (roadmap 1.3).
            var off = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() => Send(new GetArrestByIdQuery(Guid.NewGuid())));
            Assert.Equal(ModuleCatalog.Arrests, off.Module.Key);
            Assert.Equal(ModuleCatalog.Arrests, off.Cause.Key);
            Assert.False(CurrentUserHas(Permissions.ArrestWrite));
            Assert.True(CurrentUserHas(Permissions.IncidentRead));
        }

        ActAs(RoleNames.Officer, AgencyB);
        Assert.Null(await Send(new GetArrestByIdQuery(Guid.NewGuid())));

        ActAs(RoleNames.Admin, AgencyA);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: true, ExpectedVersion: version));
        ActAs(RoleNames.Officer, AgencyA);
        Assert.Null(await Send(new GetArrestByIdQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task Switching_incidents_off_switches_cases_off_too()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Incidents, Enabled: false, ExpectedVersion: 0));

        var modules = await Send(new GetAgencyModulesQuery());
        var cases = modules.Single(m => m.Key == ModuleCatalog.Cases);
        Assert.True(cases.IsSwitchedOn);
        Assert.False(cases.IsEnabled);
        Assert.False(modules.Single(m => m.Key == ModuleCatalog.Incidents).IsEnabled);

        ActAs(RoleNames.Supervisor, AgencyA);
        Assert.False(CurrentUserHas(Permissions.CaseRead));
        var incidents = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() => Send(new GetIncidentByIdQuery(Guid.NewGuid())));
        Assert.Equal(ModuleCatalog.Incidents, incidents.Cause.Key);
        var casesOff = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() => Send(new GetCasesQuery(default(CaseQueue))));
        Assert.Equal(ModuleCatalog.Cases, casesOff.Module.Key);
        Assert.Equal(ModuleCatalog.Incidents, casesOff.Cause.Key);
        Assert.Equal("Cases is switched off for this agency, because it needs Incidents, which is switched off.", casesOff.Message);
    }

    [Fact]
    public async Task Search_leaves_out_the_group_of_a_switched_off_module_and_of_a_read_the_role_lost()
    {
        await using (var db = CreateDb())
        {
            db.Citations.Add(new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 12, 2), "CT-MOD-0001"));
            await db.SaveChangesAsync();
        }
        async Task<SearchAllResult> SearchAsOfficerAsync()
        {
            ActAs(RoleNames.Officer, AgencyA);
            var result = await Send(new SearchAllQuery("CT-MOD-0001"));
            ActAs(RoleNames.Admin, AgencyA);
            return result;
        }
        Assert.Contains(SearchKinds.Citation, (await SearchAsOfficerAsync()).Groups.Select(g => g.Kind));

        // Roadmap 1.14: the group goes with the module, from the groups and from the kinds searched (roadmap 1.3).
        var version = await Send(new SetAgencyModuleCommand(ModuleCatalog.Citations, Enabled: false, ExpectedVersion: 0));
        var off = await SearchAsOfficerAsync();
        Assert.Empty(off.Groups);
        Assert.DoesNotContain(SearchKinds.Citation, off.SearchedKinds);

        // And with the read, when the agency edits the role (1.3R), on the next request: the citation permissions go
        // together, as a role holds a write only with its read.
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Citations, Enabled: true, ExpectedVersion: version));
        await Send(RoleSaves.Of(
            RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => !p.StartsWith("citation.", StringComparison.Ordinal))],
            expectedVersion: 0));
        var lost = await SearchAsOfficerAsync();
        Assert.Empty(lost.Groups);
        Assert.DoesNotContain(SearchKinds.Citation, lost.SearchedKinds);
    }

    [Fact]
    public async Task Search_leaves_out_the_field_contacts_while_their_module_is_off()
    {
        long number;
        await using (var db = CreateDb())
        {
            var location = new LocationFactory().Create(JurisdictionId, "Module St", "Plano", streetNumber: "5");
            db.Locations.Add(location);
            var contact = TestFieldContacts.New(JurisdictionId, AgencyA, location.Id, Guid.NewGuid(), TestFieldContacts.Unidentified(30, 40));
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
            number = contact.RecordNumber;
        }
        async Task<SearchAllResult> SearchAsOfficerAsync()
        {
            ActAs(RoleNames.Officer, AgencyA);
            var result = await Send(new SearchAllQuery(number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            ActAs(RoleNames.Admin, AgencyA);
            return result;
        }
        // Roadmap 1.17, D22: a contact is found by its number, and goes with its module as the reports do.
        Assert.Contains(SearchKinds.FieldContact, (await SearchAsOfficerAsync()).Groups.Select(g => g.Kind));

        await Send(new SetAgencyModuleCommand(ModuleCatalog.FieldContacts, Enabled: false, ExpectedVersion: 0));
        var off = await SearchAsOfficerAsync();
        Assert.DoesNotContain(SearchKinds.FieldContact, off.Groups.Select(g => g.Kind));
        Assert.DoesNotContain(SearchKinds.FieldContact, off.SearchedKinds);
    }

    [Fact]
    public async Task Homes_notification_about_a_field_contact_goes_with_its_module()
    {
        ActAs(RoleNames.Officer, AgencyA);
        await using (var db = CreateDb())
        {
            var location = new LocationFactory().Create(JurisdictionId, "Module St", "Plano", streetNumber: "5");
            db.Locations.Add(location);
            var contact = TestFieldContacts.New(JurisdictionId, AgencyA, location.Id, Guid.NewGuid(), TestFieldContacts.Unidentified(30, 40));
            db.FieldContacts.Add(contact);
            db.WorkNotices.Add(new WorkNotice(JurisdictionId, AgencyA, _actor.UserId, WorkNoticeKinds.Returned, RestrictableRecordTypes.FieldContact,
                contact.Id, contact.Id, Guid.NewGuid(), DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, (await Send(new GetMyNoticesQuery())).TotalCount);

        ActAs(RoleNames.Admin, AgencyA);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.FieldContacts, Enabled: false, ExpectedVersion: 0));
        ActAs(RoleNames.Officer, AgencyA);
        Assert.Equal(0, (await Send(new GetMyNoticesQuery())).TotalCount);
    }

    [Fact]
    public async Task Search_leaves_out_the_vehicle_group_when_the_role_loses_the_vehicle_read()
    {
        // The vehicle index cannot be switched off (a shared index), so only the role takes the group away (roadmap 1.14, D6).
        await using (var db = CreateDb())
        {
            db.Vehicles.Add(new Vehicle(JurisdictionId, AgencyA, new VehicleDetails { ModelYear = 2015, MakeCode = "FORD", Model = "Modelmod" }, DateTime.UtcNow.Date));
            await db.SaveChangesAsync();
        }
        async Task<SearchAllResult> SearchAsOfficerAsync()
        {
            ActAs(RoleNames.Officer, AgencyA);
            var result = await Send(new SearchAllQuery("Modelmod"));
            ActAs(RoleNames.Admin, AgencyA);
            return result;
        }
        Assert.Contains(SearchKinds.Vehicle, (await SearchAsOfficerAsync()).Groups.Select(g => g.Kind));

        await Send(RoleSaves.Of(
            RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => !p.StartsWith("vehicle.", StringComparison.Ordinal))],
            expectedVersion: 0));
        var lost = await SearchAsOfficerAsync();
        Assert.Empty(lost.Groups);
        Assert.DoesNotContain(SearchKinds.Vehicle, lost.SearchedKinds);
        Assert.Contains(SearchKinds.Property, lost.SearchedKinds);
    }

    [Theory]
    [InlineData(ModuleCatalog.Administration)]
    [InlineData(ModuleCatalog.Names)]
    [InlineData(ModuleCatalog.Audit)]
    public async Task A_core_module_cannot_be_switched_off(string key)
    {
        ActAs(RoleNames.Admin, AgencyA);

        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyModuleCommand(key, false, 0)));
        Assert.Contains("core module", refused.Message);
    }

    [Fact]
    public async Task An_unknown_module_is_refused()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyModuleCommand("no-such-module", false, 0)));
    }

    [Fact]
    public async Task A_stored_row_for_a_core_module_is_ignored()
    {
        // A hand-edited row must not lock the agency out of its own administration.
        await using (var db = CreateDb())
        {
            var row = AgencyModule.Create(JurisdictionId, AgencyA, ModuleCatalog.Administration);
            row.SetEnabled(false);
            db.AgencyModules.Add(row);
            await db.SaveChangesAsync();
        }

        ActAs(RoleNames.Admin, AgencyA);
        Assert.True(CurrentUserHas(Permissions.AdminRoles));
        Assert.True((await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Administration).IsEnabled);
    }

    [Fact]
    public async Task Only_a_role_holder_may_change_modules()
    {
        ActAs(RoleNames.Supervisor, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetAgencyModulesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, false, 0)));
    }

    [Fact]
    public async Task A_change_is_audited_and_a_stale_version_is_refused()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var version = await Send(new SetAgencyModuleCommand(ModuleCatalog.Citations, Enabled: false, ExpectedVersion: 0));
        Assert.True(version > 0);

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new SetAgencyModuleCommand(ModuleCatalog.Citations, Enabled: true, ExpectedVersion: 0)));
        Assert.Contains("Someone else changed this module", stale.Message);

        await Send(new SetAgencyModuleCommand(ModuleCatalog.Citations, Enabled: true, ExpectedVersion: version));

        await using var db = CreateDb();
        var messages = await db.AuditLogReadModels.Where(a => a.RecordType == "Module").OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
        Assert.Equal(["Module Citations switched off.", "Module Citations switched on."], messages);
        Assert.All(await db.AuditLogReadModels.Where(a => a.RecordType == "Module").ToListAsync(), a => Assert.Equal(AgencyA, a.AgencyId));
    }

    [Fact]
    public async Task Switching_on_a_module_never_changed_needs_no_row()
    {
        ActAs(RoleNames.Admin, AgencyA);
        Assert.Equal(0, await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: true, ExpectedVersion: 0)));

        await using var db = CreateDb();
        Assert.False(await db.AgencyModules.AnyAsync());
    }

    [Fact]
    public void A_user_with_no_agency_holds_no_switchable_module_permission()
    {
        // "No agency" must not mean "every module on" (roadmap 1.3): no agency chose to use them.
        ActAs(RoleNames.Officer, Guid.Empty);
        Assert.False(CurrentUserHas(Permissions.IncidentRead));
        Assert.False(CurrentUserHas(Permissions.ArrestWrite));

        // Core modules stay as the roles give them: a new jurisdiction's first administrator has no agency yet and
        // must still be able to create one.
        ActAs(RoleNames.Admin, Guid.Empty);
        Assert.True(CurrentUserHas(Permissions.AdminAgencies));
        Assert.True(CurrentUserHas(Permissions.AdminUsers));
        Assert.False(CurrentUserHas(Permissions.CaseRead));

        // The Super role's powers belong to no module and do not depend on an agency.
        ActAs(RoleNames.Super, Guid.Empty);
        Assert.True(CurrentUserHas(Permissions.SuperJurisdictions));
    }

    private bool CurrentUserHas(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
    }

    private void ActAs(string role, Guid agencyId)
    {
        _actor.Role = role;
        _actor.AgencyId = agencyId;
    }

    private AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Actor
    {
        public string Role { get; set; } = RoleNames.Admin;
        public Guid AgencyId { get; set; }
        public Guid UserId { get; } = Guid.NewGuid();
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>Asks the active agency's roles and modules, like the UI host's current user.</summary>
    private sealed class AgencyRoleUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == actor.Role;
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, permission, IsInRole);
        public bool IsDemoUser => false;
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }
}
