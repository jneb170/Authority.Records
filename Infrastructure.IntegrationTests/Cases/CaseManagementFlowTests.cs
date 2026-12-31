using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.ReopenCase;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Case management end to end: real handlers, validators, the authorization behavior, EF Core
/// on SQLite (owned history tables, query filters), the outbox/audit path and the projection.
/// </summary>
public sealed partial class CaseManagementFlowTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid ReportingOfficer = Guid.NewGuid();
    private static readonly Guid DetectiveA = Guid.NewGuid();
    private static readonly Guid DetectiveB = Guid.NewGuid();
    private static readonly Guid OtherAgencySergeant = Guid.NewGuid();
    private static readonly Guid Dispatcher = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();
    private readonly FakeDirectory _directory = new();

    public CaseManagementFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_actor);
        services.AddSingleton<ICaseAssigneeDirectory>(_directory);
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(sp => new UserModificationContext(sp.GetRequiredService<Actor>().UserId));
        services.AddScoped<ICurrentUserContext>(sp => new ActorUserContext(sp.GetRequiredService<Actor>()));
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddSingleton<IMugshotStorageService, NoStoredFiles>(); // the case report print reads the agency's logo
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<AuditInterceptor>();
        services.AddScoped<ILifecyclePolicy<Incident>>(_ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        // Closing an incident checks its arrests and citations (IncidentLifecycleFlowTests closes some).
        services.AddScoped<IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<IArrestRepository, Shared.Infrastructure.Arrests.EfArrestRepository>();
        services.AddScoped<ICitationRepository, Shared.Infrastructure.Citations.EfCitationRepository>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(
            (sp, o) => o.UseSqlite(_connection).AddInterceptors(sp.GetRequiredService<AuditInterceptor>()),
            ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();

        // These flows open reports directly, as before report review (roadmap 1.1).
        TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA, AgencyB);

        _directory.Add(DetectiveA, AgencyA);
        _directory.Add(DetectiveB, AgencyA);
        _directory.Add(ReportingOfficer, AgencyA);
        _directory.Add(Sergeant, AgencyA);
    }

    [Fact]
    public async Task Opening_an_incident_opens_an_unassigned_case_in_the_queue()
    {
        var incident = await CreateOpenIncidentAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var unassigned = await Send(new GetCasesQuery(CaseQueue.Unassigned));
        var row = Assert.Single(unassigned);
        Assert.Equal(incident.Id, row.IncidentId);
        Assert.Equal(incident.RecordNumber, row.IncidentRecordNumber);
        Assert.Equal("Burglary of a business", row.IncidentSummary);
        Assert.Equal(nameof(CaseStatus.Unassigned), row.Status);

        // Idempotent: opening again by hand returns the same case.
        var again = await Send(new OpenCaseCommand(incident.Id));
        Assert.Equal(row.Id, again);
        await using var db = CreateDb();
        Assert.Equal(1, await db.Cases.CountAsync());
    }

    [Fact]
    public async Task Manual_intake_opens_no_case_until_a_supervisor_does()
    {
        await SetIntakeModeAsync(CaseIntakeModes.Manual);
        var incident = await CreateOpenIncidentAsync();

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.All)));

        await Send(new OpenCaseCommand(incident.Id));
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Unassigned)));
    }

    [Fact]
    public async Task Reporting_officer_intake_assigns_the_report_author()
    {
        await SetIntakeModeAsync(CaseIntakeModes.ReportingOfficer);
        await CreateOpenIncidentAsync(author: ReportingOfficer);

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.Equal(nameof(CaseStatus.Active), mine.Status);
        Assert.Equal(ReportingOfficer, mine.PrimaryInvestigatorUserId);
    }

    [Fact]
    public async Task Assign_and_reassign_persist_history_and_move_the_case_between_queues()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, "Property crimes rotation"));
        await Send(new AssignCaseCommand(caseId, DetectiveB, null, "Workload"));

        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Unassigned)));

        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        var mine = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.Equal(nameof(CaseStatus.Active), mine.Status);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Mine)));

        var detail = await Send(new GetCaseByIncidentQuery(incident.RecordNumber));
        Assert.NotNull(detail);
        Assert.Equal(4, detail.History.Count); // opened, assigned, active, reassigned
        Assert.Equal("Assignment", detail.History[0].Kind);
        Assert.Equal("Workload", detail.History[0].Reason);
        Assert.Equal("Case opened", detail.History[^1].Title);

        await using var db = CreateDb();
        var stored = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId);
        Assert.Equal(2, stored.Assignments.Count);
        Assert.Equal(2, stored.StatusChanges.Count);

        // The audit trail names the change, and copies the free-text reason only among its values, for who may open the case.
        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == caseId).ToListAsync();
        Assert.Contains(audit, a => a.RecordType == "Case" && a.ActionType == "Assigned");
        Assert.DoesNotContain(audit, a => AuditLogValues.WithoutValues(a.Payload).Contains("Workload"));
        Assert.Contains(audit, a => a.Payload.Contains("Workload"));
    }

    [Fact]
    public async Task Only_case_holders_can_be_assigned_and_only_managers_can_assign()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AssignCaseCommand(caseId, Dispatcher, null, null)));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AssignCaseCommand(caseId, DetectiveA, null, null)));
    }

    [Fact]
    public async Task Only_the_primary_investigator_or_a_supervisor_changes_status()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, null));

        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new ChangeCaseStatusCommand(caseId, CaseStatus.PendingLab, null)));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new ChangeCaseStatusCommand(caseId, CaseStatus.PendingLab, "Prints submitted"));

        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Mine)));
        Assert.Equal(nameof(CaseStatus.PendingLab), row.Status);
    }

    [Fact]
    public async Task Suspend_close_and_reopen_follow_the_rules()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, null));

        // No arrest is linked, so "cleared by arrest" is refused.
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested")));

        await Send(new SuspendCaseCommand(caseId, CaseDispositions.LeadsExhausted, "Canvass negative."));
        var suspended = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Suspended)));
        Assert.Equal(CaseDispositions.LeadsExhausted, suspended.Disposition);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Mine))); // suspended cases leave the caseload

        // Detective A has left: the reopened case goes back to the queue.
        _directory.Remove(DetectiveA);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReopenCaseCommand(caseId, "Pawn hit."));
        var reopened = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Unassigned)));
        Assert.Null(reopened.PrimaryInvestigatorUserId);
        Assert.Null(reopened.Disposition);
    }

    [Fact]
    public async Task Another_agency_cannot_see_or_change_the_case()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        _directory.Add(OtherAgencySergeant, AgencyB);

        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.All)));
        Assert.Null(await Send(new GetCaseByIncidentQuery(incident.RecordNumber)));
        Assert.DoesNotContain(await Send(new GetCaseloadQuery()), r => r.Total > 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AssignCaseCommand(caseId, OtherAgencySergeant, null, null)));
    }

    [Fact]
    public async Task Rebuild_reproduces_the_case_read_model()
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, null));
        await Send(new SuspendCaseCommand(caseId, CaseDispositions.VictimUnreachable, "Three attempts."));

        var before = Assert.Single(await Send(new GetCasesQuery(CaseQueue.All)));

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        var result = await Send(new RebuildReadModelsCommand());
        Assert.Equal(1, result.CasesRebuilt);

        var after = Assert.Single(await Send(new GetCasesQuery(CaseQueue.All)));
        Assert.Equal(before with { AgeDays = 0, DaysInStatus = 0 }, after with { AgeDays = 0, DaysInStatus = 0 });
    }

    [Fact]
    public async Task Caseload_lists_every_case_holder_with_open_counts()
    {
        var first = await CreateOpenIncidentAsync();
        var second = await CreateOpenIncidentAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(await CaseIdAsync(first.Id), DetectiveA, null, null));
        await Send(new AssignCaseCommand(await CaseIdAsync(second.Id), DetectiveA, null, null));
        await Send(new ChangeCaseStatusCommand(await CaseIdAsync(second.Id), CaseStatus.PendingWarrant, null));

        var caseload = await Send(new GetCaseloadQuery());
        var a = caseload.Single(r => r.InvestigatorUserId == DetectiveA);
        Assert.Equal((1, 1, 2), (a.Active, a.Pending, a.Total));
        Assert.Equal(0, caseload.Single(r => r.InvestigatorUserId == DetectiveB).Total);
        Assert.Equal(DetectiveA, caseload[0].InvestigatorUserId);
    }

    // ---- helpers ----

    private async Task<Incident> CreateOpenIncidentAsync(Guid? author = null)
    {
        ActAs(author ?? ReportingOfficer, AgencyA, RoleNames.Officer);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails
            {
                IncidentNum = _numbers.Next("26-"),
                LocalNum = "",
                Description = "Burglary of a business",
                CFSNum = "",
            }
        });

        await using (var db = CreateDb())
        {
            db.Incidents.Add(incident);
            // These tests are about cases, not report content: the incident has no location or
            // narrative, so the agency requires nothing to open it (issue #123's rule is tested
            // in IncidentLifecycleFlowTests).
            if (!await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields))
                db.AgencyConfigurations.Add(new AgencyConfiguration(
                    JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
            await db.SaveChangesAsync();
        }

        await Send(new OpenIncidentCommand(incident.Id));

        await using var reload = CreateDb();
        return await reload.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
    }

    private async Task SetIntakeModeAsync(string mode)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseIntakeMode, mode));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> CaseIdAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
    }

    private void ActAs(Guid userId, Guid agencyId, params string[] roles)
    {
        _actor.UserId = userId;
        _actor.AgencyId = agencyId;
        _actor.Roles = roles.ToHashSet();
        _actor.Withheld = [];
        _actor.Permissions = null;
        _actor.Scopes = [];
    }

    /// <summary>Acts as a user whose role an agency has edited to hold exactly <paramref name="permissions"/>.</summary>
    private void ActAsWithPermissions(Guid userId, Guid agencyId, IEnumerable<string> permissions, params string[] roles)
    {
        ActAs(userId, agencyId, roles);
        _actor.Permissions = permissions.ToHashSet(StringComparer.Ordinal);
    }

    private AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    /// <summary>
    /// The refusal drain's next pass (roadmap 1.3, D22; #505), as the host's background service runs it: with no signed-in
    /// user. The acting user is put back.
    /// </summary>
    private async Task DrainRefusalChecksAsync()
    {
        var (userId, agencyId) = (_actor.UserId, _actor.AgencyId);
        (_actor.UserId, _actor.AgencyId) = (Guid.Empty, Guid.Empty);
        try
        {
            await _provider.GetRequiredService<Modules.Records.Application.Common.Audit.RestrictedRefusalProcessor>()
                .DrainAsync(CancellationToken.None);
        }
        finally
        {
            (_actor.UserId, _actor.AgencyId) = (userId, agencyId);
        }
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    private T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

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

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Actor
    {
        public Guid UserId { get; set; }
        public Guid AgencyId { get; set; }
        public HashSet<string> Roles { get; set; } = [];

        /// <summary>Permissions taken away from the actor's roles, as an agency can on its Roles page.</summary>
        public HashSet<string> Withheld { get; set; } = [];

        /// <summary>The permissions an edited role holds; null for the roles' defaults.</summary>
        public HashSet<string>? Permissions { get; set; }

        /// <summary>Permissions the actor's roles hold at a scope narrower than agency (roadmap 1.3, PR 5).</summary>
        public Dictionary<string, PermissionScope> Scopes { get; set; } = [];
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class ActorUserContext(Actor actor) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => actor.Roles.Contains(roleName);
        public bool HasPermission(string permission) =>
            !actor.Withheld.Contains(permission)
            && (actor.Permissions?.Contains(permission) ?? RolePermissions.IsGranted(permission, IsInRole));
        public PermissionScope? ScopeOf(string permission) =>
            !HasPermission(permission) ? null : actor.Scopes.TryGetValue(permission, out var scope) ? scope : PermissionScope.Agency;
        public bool IsDemoUser => false;
    }

    private sealed class FakeDirectory : ICaseAssigneeDirectory
    {
        private readonly Dictionary<Guid, Guid> _agencyByUser = [];

        public void Add(Guid userId, Guid agencyId) => _agencyByUser[userId] = agencyId;
        public void Remove(Guid userId) => _agencyByUser.Remove(userId);

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_agencyByUser
                .Where(x => x.Value == agencyId)
                .Select(x => new CaseAssigneeDto(x.Key, x.Key.ToString(), RoleNames.Investigator))
                .ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult(_agencyByUser.TryGetValue(userId, out var a) && a == agencyId);
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    /// <summary>No stored files: the case report prints without the agency's logo.</summary>
    private sealed class NoStoredFiles : IMugshotStorageService
    {
        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
