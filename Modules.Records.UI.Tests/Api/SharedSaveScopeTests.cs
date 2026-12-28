using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>A host with a handler that records how each new name's event reached it.</summary>
public sealed class SharedSaveHost : ApiTestHost
{
    /// <summary>For each delivery of a new name's event: whether a shared save was open in the handler's scope, and whether the name was there to read.</summary>
    public List<(Guid NameId, bool SharedOpen, bool SawName)> Deliveries { get; } = [];

    /// <summary>Set by a test: the next delivery of a new name's event fails.</summary>
    public bool NextDeliveryFails { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddScoped<INotificationHandler<NameCreatedDomainEvent>>(sp => new Recorder(this, sp)));
    }

    private sealed class Recorder(SharedSaveHost host, IServiceProvider services) : INotificationHandler<NameCreatedDomainEvent>
    {
        public async Task Handle(NameCreatedDomainEvent created, CancellationToken cancellationToken)
        {
            if (host.NextDeliveryFails)
            {
                host.NextDeliveryFails = false;
                throw new InvalidOperationException("A handler that fails.");
            }
            var sharedOpen = services.GetRequiredService<ISharedSaveScope>().Current is not null;
            var db = services.GetRequiredService<IApplicationDbContext>();
            host.Deliveries.Add((created.NameId, sharedOpen,
                await db.Names.IgnoreQueryFilters().AnyAsync(n => n.Id == created.NameId, cancellationToken)));
        }
    }
}

/// <summary>
/// The shared save of roadmap 4.13 (entry by type, E20) on the real host, whose records database gives every context a
/// connection of its own: the commands sent while it is open share one context and one transaction, nothing is delivered
/// before the commit, a rollback leaves nothing, and it is opened only on a person's API request, one at a time.
/// </summary>
public sealed class SharedSaveScopeTests(SharedSaveHost host) : IClassFixture<SharedSaveHost>
{
    private static CreateNameCommand Person(string lastName) => new CreateNameRequest("Person", lastName).ToCommand();

    private async Task<(int Names, int ReadModels, int MatchKeys, int Outbox, int Undelivered, int AuditRows)> RowsAsync(string lastName)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (
            await db.Names.IgnoreQueryFilters().CountAsync(n => n.LastOrBusinessName == lastName),
            await db.NameReadModels.IgnoreQueryFilters().CountAsync(n => n.LastOrBusinessName == lastName),
            await db.NameMatchKeyReadModels.IgnoreQueryFilters().CountAsync(),
            await db.OutboxMessages.CountAsync(),
            await db.OutboxMessages.CountAsync(m => m.ProcessedOnUtc == null),
            await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task While_open_every_context_of_the_scope_is_the_shared_one_and_nothing_is_delivered_until_the_commit()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        const string lastName = "Sharedsavecommit";
        var before = await RowsAsync(lastName);

        var nameId = await host.InApiScopeAsync(officer, async services =>
        {
            var shared = services.GetRequiredService<ISharedSaveScope>();
            var contexts = services.GetRequiredService<IApplicationDbContextFactory>();
            Assert.Null(shared.Current);

            await using var save = await shared.OpenAsync(CancellationToken.None);
            Assert.Same(save.Context, shared.Current);
            Assert.Same(save.Context, services.GetRequiredService<IApplicationDbContext>());
            using (var lease = contexts.Create())
                Assert.Same(save.Context, lease.Context);

            // A command sent now saves on the shared context, inside its transaction, and dispatches nothing.
            var created = await services.GetRequiredService<ISender>().Send(Person(lastName));
            save.BetweenCommands();
            var id = await save.Context.Names.Where(n => n.RecordNumber == created.RecordNumber).Select(n => n.Id).SingleAsync();
            Assert.False(await save.Context.NameReadModels.IgnoreQueryFilters().AnyAsync(n => n.Id == id));
            Assert.False(await save.Context.NameMatchKeyReadModels.IgnoreQueryFilters().AnyAsync(k => k.NameId == id));
            Assert.DoesNotContain(host.Deliveries, d => d.NameId == id);

            await save.CommitAsync(CancellationToken.None);

            // Gone with the commit: the scope hands out ordinary contexts again, a new one each time.
            Assert.Null(shared.Current);
            var first = services.GetRequiredService<IApplicationDbContext>();
            Assert.NotSame(first, services.GetRequiredService<IApplicationDbContext>());
            using (var lease = contexts.Create())
                Assert.NotSame(first, lease.Context);
            return id;
        });

        // Delivered once, after the commit, to a handler on an ordinary context that could read the committed name.
        Assert.Equal([(nameId, false, true)], host.Deliveries.Where(d => d.NameId == nameId));
        var after = await RowsAsync(lastName);
        Assert.Equal(before.Names + 1, after.Names);
        Assert.Equal(before.ReadModels + 1, after.ReadModels);
        Assert.True(after.MatchKeys > before.MatchKeys);
        // Its outbox rows were written with it and marked delivered: the processor has nothing of it to deliver again.
        Assert.True(after.Outbox > before.Outbox);
        Assert.Equal(before.Undelivered, after.Undelivered);
    }

    [Fact]
    public async Task A_shared_save_that_is_not_committed_leaves_nothing()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        const string lastName = "Sharedsaverollback";
        var before = await RowsAsync(lastName);
        var deliveries = host.Deliveries.Count;

        await host.InApiScopeAsync(officer, async services =>
        {
            var shared = services.GetRequiredService<ISharedSaveScope>();
            await using (var save = await shared.OpenAsync(CancellationToken.None))
            {
                await services.GetRequiredService<ISender>().Send(Person(lastName));
                save.BetweenCommands();
                Assert.True(await save.Context.Names.AnyAsync(n => n.LastOrBusinessName == lastName));
            }
            Assert.Null(shared.Current);
            return true;
        });

        // No record, no read-model row, no match key, no outbox row, no change row; and no handler ran.
        Assert.Equal(before, await RowsAsync(lastName));
        Assert.Equal(deliveries, host.Deliveries.Count);
    }

    /// <summary>
    /// A save writes the rows and then who may see them. In the shared transaction a failure of the second would leave the first, so
    /// what followed a failed save is never committed, though the command that made it went on (a link does, on a lost race).
    /// </summary>
    [Fact]
    public async Task A_save_that_failed_on_the_shared_context_is_not_committed_with_what_followed_it()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        const string lastName = "Sharedsavefailed";
        var before = await RowsAsync(lastName);

        await host.InApiScopeAsync(officer, async services =>
        {
            var shared = services.GetRequiredService<ISharedSaveScope>();
            await using (var save = await shared.OpenAsync(CancellationToken.None))
            {
                await services.GetRequiredService<ISender>().Send(Person(lastName));
                save.BetweenCommands();

                // A row that is there already, saved again: caught, as a command may, and the next one saves.
                var context = (AppDbContext)save.Context;
                context.OutboxMessages.Add(await context.OutboxMessages.AsNoTracking().OrderByDescending(m => m.OccurredOnUtc).FirstAsync());
                await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
                save.BetweenCommands();
                await services.GetRequiredService<ISender>().Send(new CreateNameRequest("Person", lastName, "Second").ToCommand());
                save.BetweenCommands();

                // Answered as a lost race, 409, and not as a fault of the server.
                var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() => save.CommitAsync(CancellationToken.None));
                Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<ProblemHttpResult>(ApiProblems.ForException(refused)).StatusCode);
                Assert.Equal(AuditOutcomes.Rejected, RequestExceptionClassifier.Classify(refused));
            }
            Assert.Null(shared.Current);
            return true;
        });

        Assert.Equal(before, await RowsAsync(lastName));
    }

    [Fact]
    public async Task A_caller_who_left_before_the_commit_leaves_nothing()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        const string lastName = "Sharedsaveleft";
        var before = await RowsAsync(lastName);

        await host.InApiScopeAsync(officer, async services =>
        {
            using var caller = new CancellationTokenSource();
            await using var save = await services.GetRequiredService<ISharedSaveScope>().OpenAsync(caller.Token);
            await services.GetRequiredService<ISender>().Send(Person(lastName), caller.Token);
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save.CommitAsync(caller.Token));
            return true;
        });

        Assert.Equal(before, await RowsAsync(lastName));
    }

    /// <summary>A handler that fails after the commit takes nothing back: the save has succeeded, and the outbox processor delivers what is left.</summary>
    [Fact]
    public async Task A_delivery_that_fails_after_the_commit_leaves_the_save_and_its_outbox_rows()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        const string lastName = "Sharedsavedelivery";
        var before = await RowsAsync(lastName);

        await host.InApiScopeAsync(officer, async services =>
        {
            await using var save = await services.GetRequiredService<ISharedSaveScope>().OpenAsync(CancellationToken.None);
            await services.GetRequiredService<ISender>().Send(Person(lastName));
            host.NextDeliveryFails = true;
            await save.CommitAsync(CancellationToken.None);
            return true;
        });

        Assert.False(host.NextDeliveryFails);
        var after = await RowsAsync(lastName);
        Assert.Equal(before.Names + 1, after.Names);
        Assert.True(after.Undelivered > before.Undelivered);
        Assert.True(after.AuditRows > before.AuditRows);
    }

    [Fact]
    public async Task A_shared_save_cannot_nest_and_a_second_can_follow_the_first()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        await host.InApiScopeAsync(officer, async services =>
        {
            var shared = services.GetRequiredService<ISharedSaveScope>();
            await using (await shared.OpenAsync(CancellationToken.None))
                await Assert.ThrowsAsync<InvalidOperationException>(() => shared.OpenAsync(CancellationToken.None));
            await using (await shared.OpenAsync(CancellationToken.None))
                Assert.NotNull(shared.Current);
            return true;
        });
    }

    [Fact]
    public async Task A_scope_that_is_not_a_persons_api_request_opens_none_and_never_sees_anothers()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        await host.InApiScopeAsync(officer, async services =>
        {
            await using var save = await services.GetRequiredService<ISharedSaveScope>().OpenAsync(CancellationToken.None);

            // A scope of its own (a circuit's, the audit writer's, a worker's): no HTTP API request, so none is opened, and
            // its contexts are its own.
            using var other = host.Services.CreateScope();
            var http = other.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
            var request = http.HttpContext;
            http.HttpContext = null;
            try
            {
                var others = other.ServiceProvider.GetRequiredService<ISharedSaveScope>();
                Assert.Null(others.Current);
                await Assert.ThrowsAsync<InvalidOperationException>(() => others.OpenAsync(CancellationToken.None));
                Assert.NotSame(save.Context, other.ServiceProvider.GetRequiredService<IApplicationDbContext>());
                using var lease = other.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>().Create();
                Assert.NotSame(save.Context, lease.Context);
            }
            finally
            {
                http.HttpContext = request;
            }
            return true;
        });
    }
}
