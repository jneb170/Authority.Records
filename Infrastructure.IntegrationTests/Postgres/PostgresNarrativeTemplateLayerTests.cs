using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The narrative templates of the layers (roadmap 3.11 PR 13a) on a real PostgreSQL built by the migrations: the merged list is one
/// it can answer, and two saves at the same moment, the second landing between the first one's read and its write, leave one row
/// and one change row and never an error the person cannot act on.
/// </summary>
public sealed class PostgresNarrativeTemplateLayerTests : IDisposable
{
    private const string Prompt = "Summary:\n[what happened]";
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid Me = Guid.NewGuid();

    public PostgresNarrativeTemplateLayerTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    [PostgresFact]
    public async Task The_layers_are_merged_and_what_each_hides_is_left_out()
    {
        await using var context = Database.CreateAppContext();
        var region = Layered(NarrativeTemplateOwner.Region, "Region");
        var hiddenByAgency = Layered(NarrativeTemplateOwner.Region, "Hidden by the agency");
        var hiddenByMe = Layered(NarrativeTemplateOwner.Region, "Hidden by me");
        var agencys = NarrativeTemplate.Create(Database.TenantId, Database.AgencyId, "Agency", [], Prompt);
        context.NarrativeTemplates.Add(agencys);
        context.LayerNarrativeTemplates.AddRange(
            region, hiddenByAgency, hiddenByMe,
            Layered(NarrativeTemplateOwner.Role(Database.AgencyId, RoleNames.Officer), "Role"),
            Layered(NarrativeTemplateOwner.Role(Guid.NewGuid(), RoleNames.Officer), "Another agency's role"),
            Layered(NarrativeTemplateOwner.User(Me), "Mine"),
            Layered(NarrativeTemplateOwner.User(Guid.NewGuid()), "Somebody else's"));
        context.HiddenNarrativeTemplates.AddRange(
            Hidden(hiddenByAgency.Id, NarrativeTemplateOwner.Agency(Database.AgencyId)),
            Hidden(region.Id, NarrativeTemplateOwner.Agency(Guid.NewGuid())),
            Hidden(agencys.Id, NarrativeTemplateOwner.User(Guid.NewGuid())),
            Hidden(hiddenByMe.Id, NarrativeTemplateOwner.User(Me)));
        await context.SaveChangesAsync();

        var offered = await new GetNarrativeTemplatesForReportHandler(context, Tenant, new Person(), new DefaultRoles())
            .Handle(new GetNarrativeTemplatesForReportQuery([]), CancellationToken.None);

        Assert.Equal(["Mine", "Role", "Agency", "Region"], offered.Select(t => t.Name));
    }

    [PostgresFact]
    public async Task Hiding_and_then_showing_a_template_twice_at_once_is_done_and_recorded_once()
    {
        var id = await RegionTemplateAsync();

        await RaceAsync(context => HideAsync(context, id, true), () => HideAsync(id, true));
        Assert.Equal((1, 1), (await HiddenAsync(), await RowsAsync()));

        await RaceAsync(context => HideAsync(context, id, false), () => HideAsync(id, false));
        Assert.Equal((0, 2), (await HiddenAsync(), await RowsAsync()));
    }

    [PostgresFact]
    public async Task A_change_that_meets_another_of_the_same_template_is_refused_and_the_first_stands()
    {
        var id = await StoredAsync(NarrativeTemplateOwner.User(Me), "Mine");

        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => RaceAsync(context => ChangeAsync(context, id, "Second"), async () =>
            {
                await using var rival = Database.CreateAppContext();
                await ChangeAsync(rival, id, "First");
            }));

        Assert.Equal(RecordVersionConflictException.ConflictCode, refused.Code);
        await using var after = Database.CreateAppContext();
        Assert.Equal("First", (await after.LayerNarrativeTemplates.SingleAsync(t => t.Id == id)).Name);
        Assert.Equal(1, await RowsAsync());
    }

    [PostgresFact]
    public async Task Two_deletes_of_what_somebody_left_at_once_delete_it_and_record_it_once()
    {
        await StoredAsync(NarrativeTemplateOwner.User(Me), "One");
        await StoredAsync(NarrativeTemplateOwner.User(Me), "Two");
        await StoredAsync(NarrativeTemplateOwner.User(Guid.NewGuid()), "Somebody else's");

        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => RaceAsync(context => Own(context).DeleteAllAsync(Me, default), async () =>
            {
                await using var rival = Database.CreateAppContext();
                await Own(rival).DeleteAllAsync(Me, default);
            }));

        Assert.Equal(PeoplesOwnTemplates.ChangedMeanwhile, refused.Message);
        await using var after = Database.CreateAppContext();
        Assert.Equal("Somebody else's", (await after.LayerNarrativeTemplates.SingleAsync()).Name);
        Assert.Equal(1, await RowsAsync());

        PeoplesOwnTemplates Own(AppDbContext context) => new(context, Tenant, new DefaultRoles(), new PlainTokenizer());
    }

    private LayerNarrativeTemplate Layered(NarrativeTemplateOwner owner, string name) =>
        new(Database.TenantId, owner, NarrativeTemplateContent.Of(name, [], Prompt), DateTime.UtcNow);

    private HiddenNarrativeTemplate Hidden(Guid templateId, NarrativeTemplateOwner by) => new(Database.TenantId, templateId, by, DateTime.UtcNow);

    private Task<Guid> RegionTemplateAsync() => StoredAsync(NarrativeTemplateOwner.Region, "Region");

    private async Task<Guid> StoredAsync(NarrativeTemplateOwner owner, string name)
    {
        await using var context = Database.CreateAppContext();
        var template = Layered(owner, name);
        context.LayerNarrativeTemplates.Add(template);
        await context.SaveChangesAsync();
        return template.Id;
    }

    private async Task HideAsync(Guid id, bool hidden)
    {
        await using var context = Database.CreateAppContext();
        await HideAsync(context, id, hidden);
    }

    private Task HideAsync(AppDbContext context, Guid id, bool hidden) =>
        new HideNarrativeTemplateFromMeHandler(context, Tenant, new Person(), new DefaultRoles(), new PlainTokenizer())
            .Handle(new HideNarrativeTemplateFromMeCommand(id, hidden), CancellationToken.None);

    private Task ChangeAsync(AppDbContext context, Guid id, string name) =>
        new SaveMyNarrativeTemplateHandler(context, Tenant, new Person(), new DefaultRoles(), new PlainTokenizer())
            .Handle(new SaveMyNarrativeTemplateCommand(id, name, [], Prompt, Edition: 1), CancellationToken.None);

    /// <summary>Does <paramref name="first"/>, with <paramref name="rival"/> done on another connection in the middle of it.</summary>
    private async Task RaceAsync(Func<AppDbContext, Task> first, Func<Task> rival)
    {
        var interceptor = new RivalBeforeSave(rival);
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        try
        {
            await first(context);
        }
        finally
        {
            Assert.True(interceptor.Ran);
        }
    }

    private async Task<int> HiddenAsync()
    {
        await using var context = Database.CreateAppContext();
        return await context.HiddenNarrativeTemplates.CountAsync();
    }

    private async Task<int> RowsAsync()
    {
        await using var context = Database.CreateAppContext();
        return await context.AuditLogReadModels.IgnoreQueryFilters().CountAsync(a => a.EventType == "LayerNarrativeTemplateChanged");
    }

    private MyTenant Tenant => new(Database.TenantId, Database.AgencyId);

    private sealed class RivalBeforeSave(Func<Task> rival) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await rival();
            }
            return result;
        }
    }

    private sealed class MyTenant(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Me;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class Person : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Officer;
        public bool IsDemoUser => false;
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class PlainTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => value;
    }
}
