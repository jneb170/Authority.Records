using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4 end to end against in-memory SQLite through the real MediatR pipeline: a view, a search and a refused
/// request each write their access row with who, where, what and how it ended; a successful change writes only its
/// change rows, stamped with the request they were written in; and a read whose row cannot be written is refused.
/// </summary>
public sealed class AccessAuditFlowTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private ServiceProvider _provider;

    public AccessAuditFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _provider = Build();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private ServiceProvider Build(Action<IServiceCollection>? configure = null, params string[] roles)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext>(_ => new TestCurrentUser(roles));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IncidentFactory>();
        services.AddApplication();
        services.AddScoped<IAuditOrigin, WebOrigin>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_view_writes_its_access_row()
    {
        var recordNumber = await CreateIncidentAsync();

        await Send(new GetIncidentByRecordNumberQuery(recordNumber));

        var row = Assert.Single(await AccessRowsAsync("View"));
        Assert.Equal(nameof(GetIncidentByRecordNumberQuery), row.RequestName);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal("Incident", row.RecordType);
        Assert.Equal(recordNumber, row.RecordNumber);
        Assert.Equal((_jurisdictionId, _agencyId, _userId), (row.JurisdictionId!.Value, row.AgencyId!.Value, row.UserId!.Value));
        Assert.Equal((AuditSources.Web, "198.51.100.7", "sid-42"), (row.Source, row.ClientAddress, row.SessionId));
    }

    [Fact]
    public async Task A_search_lists_the_records_it_returned()
    {
        var first = await CreateIncidentAsync("Burglary of a habitation");
        var second = await CreateIncidentAsync("Burglary of a vehicle");

        await Send(new SearchIncidentsQuery("Burglary", 1, 25));

        var row = Assert.Single(await AccessRowsAsync("Search"));
        Assert.Equal(2, row.SubjectCount);
        Assert.Contains("Burglary", row.Payload);
        await using var db = Db();
        var subjects = await db.Set<AuditEntrySubjectReadModel>().Where(s => s.AuditEntryId == row.Id).ToListAsync();
        Assert.Equal([first, second], subjects.Select(s => s.RecordNumber!.Value).Order());
    }

    [Fact]
    public async Task A_refused_request_is_recorded_as_denied()
    {
        var recordNumber = await CreateIncidentAsync();
        await using var dispatcher = Build(roles: ["NoSuchRole"]);

        using var scope = dispatcher.CreateScope();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            scope.ServiceProvider.GetRequiredService<ISender>().Send(new GetIncidentByRecordNumberQuery(recordNumber)));

        var row = Assert.Single(await AccessRowsAsync("View"));
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal("Warning", row.Severity);
        Assert.Equal(recordNumber, row.RecordNumber);
    }

    [Fact]
    public async Task A_successful_change_writes_only_its_change_rows_stamped_with_the_request()
    {
        await CreateIncidentAsync();

        await using var db = Db();
        Assert.Empty(await db.AuditLogReadModels.Where(a => a.Category != AuditCategories.Change).ToListAsync());
        var change = await db.AuditLogReadModels.FirstAsync(a => a.Category == AuditCategories.Change);
        Assert.NotNull(change.CorrelationId);
        Assert.Equal((AuditSources.Web, "198.51.100.7", "sid-42"), (change.Source, change.ClientAddress, change.SessionId));
    }

    [Fact]
    public async Task The_viewers_Changes_filter_hides_access_rows_including_a_refused_change()
    {
        await CreateIncidentAsync();
        await using (var refused = Build(roles: ["NoSuchRole"]))
        {
            using var scope = refused.CreateScope();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new CreateIncidentCommand(new IncidentDetails { Description = "Theft", IncidentNum = "", LocalNum = "" })));
        }

        // A refused change wrote no change rows, so its access row is a Command row, not a Change row.
        var denied = Assert.Single(await AccessRowsAsync(AuditCategories.Command));
        Assert.Equal(AuditOutcomes.Denied, denied.Outcome);

        await using var viewer = Build(services => services.AddScoped<IUserLookupService, NoUserNames>());
        var changes = await SendWith(viewer, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Changes)));
        var access = await SendWith(viewer, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));

        var changeRowIds = (await AccessRowsAsync(AuditCategories.Change)).Select(r => r.Id).ToHashSet();
        Assert.NotEmpty(changes.Items);
        Assert.All(changes.Items, item => Assert.Contains(item.Id, changeRowIds));
        Assert.Contains(access.Items, item => item.Id == denied.Id);
        Assert.DoesNotContain(access.Items, item => changeRowIds.Contains(item.Id));

        // The Changes view offers only what it can show.
        Assert.DoesNotContain(nameof(AuditKind.View), changes.AvailableActionTypes);
        Assert.DoesNotContain(nameof(AuditKind.Change), changes.AvailableActionTypes);
        Assert.DoesNotContain(string.Empty, changes.AvailableRecordTypes);
    }

    [Fact]
    public async Task The_viewer_links_an_access_row_only_to_a_record_its_actor_may_see()
    {
        // Agency A's incident. A user of agency B, in the same jurisdiction, asks for it by id and is told it is not
        // there; and asks for its charges, which a query filtered by jurisdiction only answers (empty here), so that
        // read succeeds. B's audit reader must not learn A's record number from either row's link.
        var recordNumber = await CreateIncidentAsync();
        Guid incidentId;
        await using (var db = Db())
            incidentId = await db.Incidents.Where(i => i.RecordNumber == recordNumber).Select(i => i.Id).SingleAsync();
        var otherAgency = Guid.NewGuid();
        await using var agencyB = Build(services =>
        {
            services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, otherAgency, _userId));
            services.AddScoped<IUserLookupService, NoUserNames>();
        });

        Assert.Null(await SendWith(agencyB, new GetIncidentByIdQuery(incidentId)));
        await SendWith(agencyB, new GetChargesByIncidentQuery(incidentId));
        var page = await SendWith(agencyB, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));

        var probes = page.Items.Where(i => i.AggregateId == incidentId).ToList();
        Assert.Equal(2, probes.Count);
        Assert.All(probes, p => Assert.Null(p.NavigationUrl));
        Assert.All(probes, p => Assert.Null(p.RecordNumber));

        // Agency A's own view of it is linked.
        await using var agencyA = Build(services => services.AddScoped<IUserLookupService, NoUserNames>());
        Assert.NotNull(await SendWith(agencyA, new GetIncidentByIdQuery(incidentId)));
        var own = await SendWith(agencyA, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));
        var view = Assert.Single(own.Items, i => i.AggregateId == incidentId);
        Assert.Equal(recordNumber, view.RecordNumber);
        Assert.Equal($"/app/incidents/by-number/{recordNumber}", view.NavigationUrl);
    }

    [Fact]
    public async Task The_viewer_links_a_citation_row_to_the_React_citation_by_its_number()
    {
        // The classic citation page went in classic retirement B6: a citation's row opens the React citation by its
        // number, as an incident's opens the React incident.
        Guid citationId;
        long recordNumber;
        await using (var db = Db())
        {
            var citation = new Modules.Records.Domain.Entities.Citation(_jurisdictionId, _agencyId, "Speeding", new DateTime(2026, 6, 2), "CT-AUDIT-1");
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            citationId = citation.Id;
            recordNumber = citation.RecordNumber;
        }

        await using var reader = Build(services => services.AddScoped<IUserLookupService, NoUserNames>());
        Assert.NotNull(await SendWith(reader, new GetCitationByIdQuery(citationId)));
        var page = await SendWith(reader, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));

        var view = Assert.Single(page.Items, i => i.AggregateId == citationId);
        Assert.Equal(recordNumber, view.RecordNumber);
        Assert.Equal($"/app/citations/by-number/{recordNumber}", view.NavigationUrl);
    }

    [Fact]
    public async Task The_viewer_links_an_arrest_row_to_the_React_arrest_by_its_number()
    {
        // The classic arrest page, the last classic record page, went in classic retirement B11: an arrest's row opens the
        // React arrest by its number, as a citation's opens the React citation.
        Guid arrestId;
        long recordNumber;
        await using (var db = Db())
        {
            var arrest = new Modules.Records.Domain.Entities.Arrest(_jurisdictionId, _agencyId, null, new DateTime(2026, 6, 2, 14, 30, 0), "AR-AUDIT-1", null);
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
            recordNumber = arrest.RecordNumber;
        }

        await using var reader = Build(services => services.AddScoped<IUserLookupService, NoUserNames>());
        Assert.NotNull(await SendWith(reader, new Modules.Records.Application.Arrests.Queries.GetArrestById.GetArrestByIdQuery(arrestId)));
        var page = await SendWith(reader, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));

        var view = Assert.Single(page.Items, i => i.AggregateId == arrestId);
        Assert.Equal(recordNumber, view.RecordNumber);
        Assert.Equal($"/app/arrests/by-number/{recordNumber}", view.NavigationUrl);
    }

    [Fact]
    public async Task The_viewer_links_a_name_row_to_the_React_name_by_its_number()
    {
        // The classic name page went in classic retirement B8: a name's row opens the React name by its number, as a
        // citation's opens the React citation.
        Guid nameId;
        long recordNumber;
        await using (var db = Db())
        {
            var name = new Modules.Records.Domain.Entities.Name(_jurisdictionId, _agencyId, Modules.Records.Domain.Common.NameTypes.Person,
                "DOYLE", "MARTY", null, null, null, new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null,
                null, true, null);
            db.Names.Add(name);
            await db.SaveChangesAsync();
            nameId = name.Id;
            recordNumber = name.RecordNumber;
        }

        await using var reader = Build(services => services.AddScoped<IUserLookupService, NoUserNames>());
        Assert.NotNull(await SendWith(reader, new Modules.Records.Application.Names.Queries.GetNameById.GetNameByIdQuery(nameId)));
        var page = await SendWith(reader, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditLogCategoryFilters.Access)));

        var view = Assert.Single(page.Items, i => i.AggregateId == nameId);
        Assert.Equal(recordNumber, view.RecordNumber);
        Assert.Equal($"/app/names/by-number/{recordNumber}", view.NavigationUrl);
    }

    [Fact]
    public async Task A_read_of_the_audit_log_is_shown_only_to_those_who_manage_the_log()
    {
        // D20 (CJIS AU-9(4)): who searched the audit log, and for whom, is for audit.manage holders (PR 5c), not every audit
        // reader: Command reads the log, and does not see who read it.
        await CreateIncidentAsync();
        await using var command = Build(services => services.AddScoped<IUserLookupService, NoUserNames>(), RoleNames.Command);
        await using var manager = Build(services => services.AddScoped<IUserLookupService, NoUserNames>(), RoleNames.Admin);

        await SendWith(command, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(UserId: _userId, SearchText: "123-45-6789",
            FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15))));
        var commandSees = await SendWith(command, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest()));
        var reads = await AccessRowsAsync(AuditCategories.AuditRead);
        var managerSees = await SendWith(manager, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest()));

        Assert.Equal(2, reads.Count);
        Assert.DoesNotContain(commandSees.Items, item => reads.Any(r => r.Id == item.Id));
        Assert.DoesNotContain(nameof(AuditKind.AuditRead), commandSees.AvailableActionTypes);
        Assert.All(reads, r => Assert.Contains(managerSees.Items, item => item.Id == r.Id));
        Assert.Contains(nameof(AuditKind.AuditRead), managerSees.AvailableActionTypes);
        // Free text typed into the log's search is never kept.
        // Not a bare DoesNotContain: the criteria hold the user id searched for, a random GUID (it failed on "…5d-6789-4f…").
        Assert.All(reads, r => IdentifierLeakAssert.NotInJson(r.Payload, "6789"));
    }

    [Fact]
    public async Task An_identifier_lookup_finds_a_row_made_under_any_readable_key_and_looks_nothing_up_when_none_can_be_read()
    {
        // Roadmap 1.4 PR 6b2: a configured identifier key set over a generated one leaves two readable keys, the current
        // first; a row holding either token is found, in its payload or its message, and a row holding another is not.
        const string current = "idt-bbbbbbbb-cccccccccccccccccccccccc";
        const string earlier = "idt-dddddddd-ffffffffffffffffffffffff";
        const string other = "idt-gggggggg-hhhhhhhhhhhhhhhhhhhhhhhh";
        AuditLogReadModel Row(string payload, string message) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = nameof(AuditKind.Search),
            ActionType = nameof(AuditKind.Search),
            EventType = "AccessAuditFlowTests",
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Source = AuditSources.Web,
            Message = message,
            Payload = payload,
        }, userDisplayName: null);
        var underEarlier = Row($"{{\"Ssn\":\"{earlier}\"}}", "Searched names.");
        var underCurrent = Row("{}", $"Reopened. Reason: caller gave [SSN:{current}].");
        var another = Row($"{{\"Ssn\":\"{other}\"}}", "Searched names.");
        await using (var db = Db())
        {
            db.AuditLogReadModels.AddRange(underEarlier, underCurrent, another);
            await db.SaveChangesAsync();
        }

        var lookup = new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            IdentifierKind: nameof(AuditIdentifier.SocialSecurityNumber), Identifier: "123-45-6789", PageSize: 200));
        await using (var command = Build(services =>
                     {
                         services.AddScoped<IUserLookupService, NoUserNames>();
                         services.AddSingleton<IAuditIdentifierTokenLookup>(new FixedTokens([current, earlier]));
                     }, RoleNames.Command))
        {
            var found = (await SendWith(command, lookup)).Items.Select(i => i.Id).ToHashSet();
            Assert.Contains(underEarlier.Id, found);
            Assert.Contains(underCurrent.Id, found);
            Assert.DoesNotContain(another.Id, found);
        }

        // No readable key, no token: nothing is looked up, rather than every row or none being answered as found.
        await using var keyless = Build(services =>
        {
            services.AddScoped<IUserLookupService, NoUserNames>();
            services.AddSingleton<IAuditIdentifierTokenLookup>(new FixedTokens([]));
        }, RoleNames.Command);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendWith(keyless, lookup));
    }

    private sealed class FixedTokens(IReadOnlyList<string> tokens) : IAuditIdentifierTokenLookup
    {
        public Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken) =>
            Task.FromResult(tokens);
    }

    [Fact]
    public async Task An_integrity_row_is_shown_only_to_those_who_manage_the_log()
    {
        // D20: what the trail's own protection found (a break, an epoch) is for audit.manage holders (PR 5c).
        await using (var db = Db())
        {
            db.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = AuditCategories.Integrity,
                ActionType = IntegrityActions.BreakDetected,
                EventType = "AuditIntegrity",
                Outcome = AuditOutcomes.Succeeded,
                Severity = "Critical",
                OccurredOnUtc = DateTime.UtcNow,
                JurisdictionId = _jurisdictionId,
                AgencyId = _agencyId,
                Source = AuditSources.System,
                Message = "Audit integrity break (missing rows) at entry 3 of the agency's access log.",
            }, userDisplayName: null));
            await db.SaveChangesAsync();
        }
        await using var command = Build(services => services.AddScoped<IUserLookupService, NoUserNames>(), RoleNames.Command);
        await using var manager = Build(services => services.AddScoped<IUserLookupService, NoUserNames>(), RoleNames.Admin);

        var commandSees = await SendWith(command, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditCategories.Integrity)));
        var managerSees = await SendWith(manager, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(Category: AuditCategories.Integrity)));

        var row = Assert.Single(await AccessRowsAsync(AuditCategories.Integrity));
        Assert.Empty(commandSees.Items);
        Assert.DoesNotContain(IntegrityActions.BreakDetected, commandSees.AvailableActionTypes);
        Assert.Equal(row.Id, Assert.Single(managerSees.Items).Id);
        Assert.Contains(IntegrityActions.BreakDetected, managerSees.AvailableActionTypes);
    }

    [Fact]
    public async Task A_read_is_refused_when_its_row_cannot_be_written()
    {
        var recordNumber = await CreateIncidentAsync();
        await using var failing = Build(services => services.AddScoped<IAuditWriter, FailingWriter>());

        using var scope = failing.CreateScope();
        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            scope.ServiceProvider.GetRequiredService<ISender>().Send(new GetIncidentByRecordNumberQuery(recordNumber)));
    }

    [Fact]
    public async Task The_infrastructure_writer_uses_a_context_of_its_own()
    {
        // A failed command can leave changes tracked on its context; the access row's save must not write them. The
        // host's registration: an AppDbContext with its own options, and the owned-context factory.
        var recordNumber = await CreateIncidentAsync();
        await using var provider = Build(services =>
        {
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
            services.AddScoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>();
            services.AddScoped<IAuditWriter, AppDbContextAuditWriter>();
        });

        using (var scope = provider.CreateScope())
        {
            var requestContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var incident = await requestContext.Incidents.SingleAsync(i => i.RecordNumber == recordNumber);
            requestContext.Entry(incident).Property(i => i.Version).CurrentValue = 999;

            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new GetIncidentByRecordNumberQuery(recordNumber));
        }

        Assert.Single(await AccessRowsAsync("View"));
        await using var db = Db();
        Assert.NotEqual(999, (await db.Incidents.SingleAsync(i => i.RecordNumber == recordNumber)).Version);
    }

    private async Task<long> CreateIncidentAsync(string description = "Burglary of a habitation") =>
        await Send(new CreateIncidentCommand(new IncidentDetails { Description = description, IncidentNum = "", LocalNum = "" }));

    private async Task<List<AuditLogReadModel>> AccessRowsAsync(string category)
    {
        await using var db = Db();
        return await db.AuditLogReadModels.AsNoTracking().Where(a => a.Category == category).ToListAsync();
    }

    private AppDbContext Db() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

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

    private sealed class WebOrigin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "198.51.100.7";
        public string? SessionId => "sid-42";
    }

    private sealed class FailingWriter : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("database is locked");
    }

    private static async Task<T> SendWith<T>(ServiceProvider provider, IRequest<T> request)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
