using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The fields an agency adds to its reports (roadmap 4.11 PR 1) on a real PostgreSQL built by the migrations: one is stored and read
/// back, and two saves at the same moment, the second landing between the first one's check and its write, leave one field of a name
/// and an answer the person can act on.
/// </summary>
public sealed class PostgresAddedFieldTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresAddedFieldTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
            app.AgencyConfigurations.Add(new AgencyConfiguration(
                _database.TenantId, _database.AgencyId, ConfigurationKeys.AddedFieldsEnabled, AddedFieldsAvailability.On));
            app.SaveChanges();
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
    public async Task A_field_is_stored_changed_ordered_and_deleted()
    {
        var first = await SaveAsync(New("Portal report"));
        var second = await SaveAsync(New("Reporter's IP address"));
        await SaveAsync(New("Reporter's IP address") with { Id = second.Id, Edition = second.Edition, Help = "Where it came from", Required = true });

        // Another place is a change of the field, so the order answers with the editions it left.
        AddedFieldsDto ordered;
        await using (var context = Database.CreateAppContext())
            ordered = await new SetAddedFieldOrderHandler(context, Tenant).Handle(new SetAddedFieldOrderCommand([second.Id, first.Id]), default);
        Assert.Equal([second.Id, first.Id], ordered.Fields.Select(f => f.Id));
        await using (var context = Database.CreateAppContext())
            await new DeleteAddedFieldHandler(context, Tenant).Handle(new DeleteAddedFieldCommand(first.Id, ordered.Fields[1].Edition), default);

        await using var after = Database.CreateAppContext();
        var stored = await after.AddedFields.Include(f => f.Versions).SingleAsync();
        Assert.Equal(("Reporter's IP address", "Where it came from", 1), (stored.Name, stored.Wording.Help, stored.Position));
        Assert.Equal(DateTimeKind.Utc, stored.RequiredFromUtc!.Value.Kind);
        Assert.Equal(1, await after.AddedFieldVersions.IgnoreQueryFilters().CountAsync());
    }

    [PostgresFact]
    public async Task Two_saves_of_one_name_at_once_leave_the_first_and_tell_the_second()
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() => RaceAsync(
            context => new SaveAddedFieldHandler(context, Tenant).Handle(New("portal  REPORT"), default),
            () => SaveAsync(New("Portal report"))));

        Assert.Equal(nameof(SaveAddedFieldCommand.Name), Assert.Single(refused.Errors).PropertyName);
        await using var after = Database.CreateAppContext();
        Assert.Equal("Portal report", (await after.AddedFields.Include(f => f.Versions).SingleAsync()).Name);
    }

    [PostgresFact]
    public async Task A_change_that_meets_another_of_the_same_field_is_refused_and_the_first_stands()
    {
        var field = await SaveAsync(New("Portal report"));
        SaveAddedFieldCommand Change(string help) => New("Portal report") with { Id = field.Id, Edition = field.Edition, Help = help };

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            context => new SaveAddedFieldHandler(context, Tenant).Handle(Change("Second"), default),
            () => SaveAsync(Change("First"))));

        await using var after = Database.CreateAppContext();
        Assert.Equal("First", (await after.AddedFields.Include(f => f.Versions).SingleAsync()).Wording.Help);
    }

    /// <summary>Deleted while somebody saves it: the save is refused, and no wording is left behind.</summary>
    [PostgresFact]
    public async Task A_change_that_meets_the_fields_deletion_is_refused_and_leaves_nothing()
    {
        var field = await SaveAsync(New("Portal report"));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            context => new SaveAddedFieldHandler(context, Tenant).Handle(New("Portal report") with { Id = field.Id, Edition = field.Edition, Help = "Late" }, default),
            async () =>
            {
                await using var rival = Database.CreateAppContext();
                await new DeleteAddedFieldHandler(rival, Tenant).Handle(new DeleteAddedFieldCommand(field.Id, field.Edition), default);
            }));

        await using var after = Database.CreateAppContext();
        Assert.Equal((0, 0), (await after.AddedFields.IgnoreQueryFilters().CountAsync(), await after.AddedFieldVersions.IgnoreQueryFilters().CountAsync()));
    }

    private static SaveAddedFieldCommand New(string name) =>
        new(null, AddedFieldLimits.IncidentRecordType, name, null, AddedFieldKind.IpAddress, null, false, false, false, true);

    private async Task<AddedFieldDto> SaveAsync(SaveAddedFieldCommand command)
    {
        await using var context = Database.CreateAppContext();
        return await new SaveAddedFieldHandler(context, Tenant).Handle(command, default);
    }

    /// <summary>Runs the first change with the rival's whole change landing between its read and its write.</summary>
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
        private static readonly Guid Me = Guid.NewGuid();

        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Me;
        public void SetJurisdictionId(Guid id) { }
    }
}
