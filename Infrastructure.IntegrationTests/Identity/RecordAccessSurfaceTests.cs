using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Queries.GetDashboardCounts;
using Modules.Records.Application.Common.Queries.GetRecentActivity;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3: a record type the user cannot read (here, its module switched off) is absent from the surfaces that
/// show it beside other records, not only from its own pages. Runs the real pipeline and the real database context
/// over SQLite, so it also proves the context receives the user's <see cref="RecordAccess"/> from the container.
/// </summary>
public sealed class RecordAccessSurfaceTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();
    private readonly Guid _incidentId = Guid.NewGuid();
    private readonly Guid _arrestId = Guid.NewGuid();
    private readonly Guid _nameId = Guid.NewGuid();

    public RecordAccessSurfaceTests()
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

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();

        var now = DateTime.UtcNow;
        var incident = ReadModelRows.Incident(_incidentId, 1001, JurisdictionId, AgencyA,
            new IncidentDetails { IncidentNum = "INC-1001", LocalNum = "", Description = "Burglary", CFSNum = "" }, RecordStatus.Open, now, _actor.UserId);
        incident.IncrementArrestCount();
        db.IncidentReadModels.Add(incident);
        db.ArrestReadModels.Add(ReadModelRows.Arrest(_arrestId, 2001, JurisdictionId, AgencyA, _nameId, now, now, _actor.UserId, "AR-2001", _incidentId));
        db.IncidentArrestLinkReadModels.Add(ReadModelRows.IncidentArrestLink(Guid.NewGuid(), JurisdictionId, _incidentId, 1001, "INC-1001", _arrestId, now));
        db.InvolvementReadModels.Add(ReadModelRows.Involvement(Guid.NewGuid(), JurisdictionId, AgencyA, MasterIndexTypes.Name, _nameId,
            InvolvementOwnerTypes.Incident, _incidentId, Guid.NewGuid(), null, 1, now, _actor.UserId));
        db.InvolvementReadModels.Add(ReadModelRows.Involvement(Guid.NewGuid(), JurisdictionId, AgencyA, MasterIndexTypes.Name, _nameId,
            InvolvementOwnerTypes.Arrest, _arrestId, Guid.NewGuid(), null, 1, now, _actor.UserId));
        db.SaveChanges();
    }

    [Fact]
    public async Task The_context_carries_the_users_access_from_the_container()
    {
        ActAs(RoleNames.Officer);
        await using (var db = CreateDb())
            Assert.True(db.Access.CanReadArrests);

        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        await using var after = CreateDb();
        Assert.False(after.Access.CanReadArrests);
        Assert.True(after.Access.CanReadIncidents);
        Assert.Equal(AgencyA, after.Access.AgencyId);
        Assert.Equal(_actor.UserId, after.Access.UserId);
    }

    [Fact]
    public async Task Dashboard_counts_leave_out_a_switched_off_module()
    {
        ActAs(RoleNames.Officer);
        var before = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-7)));
        Assert.Equal(1, before.NewArrests);

        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        var after = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-7)));
        // Withheld, not zero (QA, roadmap 1.3): a count of a type the reader cannot read is never shown as none.
        Assert.Null(after.NewArrests);
        Assert.Equal(1, after.NewIncidents);
    }

    [Fact]
    public async Task Recent_activity_leaves_out_a_switched_off_module()
    {
        ActAs(RoleNames.Officer);
        Assert.Contains(await Send(new GetRecentActivityQuery(_actor.UserId, JurisdictionId, IncludeAllUsers: true)), a => a.RecordId == _arrestId);

        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        var activity = await Send(new GetRecentActivityQuery(_actor.UserId, JurisdictionId, IncludeAllUsers: true));
        Assert.DoesNotContain(activity, a => a.RecordId == _arrestId);
        Assert.Contains(activity, a => a.RecordId == _incidentId);
    }

    [Fact]
    public async Task A_names_involvements_leave_out_reports_of_a_switched_off_module()
    {
        ActAs(RoleNames.Officer);
        Assert.Equal(2, (await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, _nameId))).Count);

        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        var involvements = await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, _nameId));
        Assert.Equal(InvolvementOwnerTypes.Incident, Assert.Single(involvements).OwnerType);
    }

    [Fact]
    public async Task The_incident_list_withholds_arrest_counts_and_does_not_sort_by_them()
    {
        // A later incident with no arrest: newest first puts it first, most arrests first puts the seeded one first.
        await using (var db = CreateDb())
        {
            db.IncidentReadModels.Add(ReadModelRows.Incident(Guid.NewGuid(), 1002, JurisdictionId, AgencyA,
                new IncidentDetails { IncidentNum = "INC-1002", LocalNum = "", Description = "Theft", CFSNum = "" },
                RecordStatus.Open, DateTime.UtcNow.AddHours(1), _actor.UserId));
            await db.SaveChangesAsync();
        }

        ActAs(RoleNames.Officer);
        var byArrests = (await Send(new GetIncidentsPageQuery(SortField: IncidentListSortFields.Arrests))).Page.Items;
        Assert.Equal([(1001L, (int?)1), (1002L, (int?)0)], byArrests.Select(i => (i.RecordNumber, i.ArrestCount)));

        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        var page = (await Send(new GetIncidentsPageQuery(SortField: IncidentListSortFields.Arrests))).Page.Items;
        // Withheld (null), not 0 (QA, roadmap 1.3): 0 would say the incident has no arrests.
        Assert.Equal([(1002L, (int?)null), (1001L, (int?)null)], page.Select(i => (i.RecordNumber, i.ArrestCount)));
    }

    [Fact]
    public async Task People_cannot_be_linked_to_a_report_of_a_switched_off_module()
    {
        // records.write is a core permission; it must not reach the records of a module that is off (roadmap 1.3).
        await SwitchOffArrests();

        ActAs(RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, _arrestId, _nameId, Guid.NewGuid())));
        Assert.Equal("Arrest record not found.", refused.Message);
    }

    private async Task SwitchOffArrests()
    {
        ActAs(RoleNames.Admin);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: false, ExpectedVersion: 0));
    }

    private void ActAs(string role)
    {
        _actor.Role = role;
        _actor.AgencyId = AgencyA;
    }

    private bool CurrentUserHas(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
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
