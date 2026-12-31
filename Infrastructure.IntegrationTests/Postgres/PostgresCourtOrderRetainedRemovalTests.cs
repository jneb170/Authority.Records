using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// An order that destroys a record which an earlier one had let the agency keep closed (roadmap 1.20 PR 7b-4) on PostgreSQL, which production runs: from its logging
/// to its repeat after a restore, with what the register, the custodians' queue and the name index say to a clerk and to a custodian.
/// </summary>
public sealed class PostgresCourtOrderRetainedRemovalTests : CourtOrderEndingHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly PostgresTestDatabase? _accountsDatabase = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override Action<DbContextOptionsBuilder>? Accounts => _accountsDatabase is null ? null : o => o.UseNpgsql(_accountsDatabase.ConnectionString);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null || _accountsDatabase is null)
            return;
        using (var accounts = _accountsDatabase.CreateAuthContext())
            accounts.Database.EnsureCreated();
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors([new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), .. sp.GetServices<AuditRowMacInterceptor>()]).Options));
    }

    protected override void BackUpRecords() => _database!.BackUp();
    protected override void RestoreRecords() => _database!.Restore();

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _accountsDatabase?.Dispose();
    }

    [PostgresFact]
    public async Task A_record_kept_closed_goes_by_an_order_of_its_own_on_postgres_and_again_after_a_restore()
    {
        var first = await RetainedAsync();
        var (arrest, name) = (first.Kept.ArrestId, first.Kept.NameId);
        BackUp();

        var later = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, "EX-2028-00017", "Example", Today.AddDays(-40), Today.AddDays(-5), "Linus Harrowgate", new DateOnly(1988, 7, 3),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("The period to bring charges ended.", new DateOnly(2025, 3, 9), null, null, null, null)], OfRetainedLineId: first.LineId))).Id;
        await Send(new AddCourtOrderScopeLineCommand(later, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        Assert.Equal((false, true), await FoundAsync(later, name));
        Assert.Equal([name], (await GetAsync(later)).NamesLeft!.Select(n => n.NameId));
        Assert.Equal(first.OrderId, (await GetAsync(later)).OfRetainedLine!.OrderId);
        Assert.Equal(later, Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery())).Removal!.OrderId);

        await ConfirmAsync(later);
        await ReadTextsAsync(later);
        await CarryOutAsync(later);
        await EndAsync(later);
        await IsGoneAsync();

        await RestoreAsync();
        await CheckAsync();
        await IsGoneAsync();

        async Task IsGoneAsync()
        {
            await using (var db = CreateDb())
                Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == arrest));
            Assert.Equal((Sealed, None), (await MarksOfAsync(name), await MarksOfAsync(arrest)));
            Assert.Equal((false, true), await FoundAsync(later, name));
            Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
            Assert.Equal(CourtOrders.EndedAsRemoved, (await OrderInDbAsync(first.OrderId)).ScopeLines.Single(l => l.Id == first.LineId).EndedAs);
        }
    }

    [PostgresFact]
    public Task A_name_that_a_new_record_opens_is_as_any_other_on_postgres() => ReopenedNameIsAsAnyOtherAsync();

    /// <summary>Whether a clerk, and a custodian, finds the later order and the name of the person. Each finds both or neither.</summary>
    private async Task<(bool Clerk, bool Custodian)> FoundAsync(Guid orderId, Guid nameId)
    {
        async Task<bool> FindsAsync()
        {
            var order = await Send(new GetCourtOrderQuery(orderId)) is not null;
            Assert.Equal((order, order), (await Send(new GetNameByIdQuery(nameId)) is not null, (await Send(new SearchNamesQuery(NameContains: "Harrowgate"))).Any(n => n.Id == nameId)));
            return order;
        }
        AsClerk();
        var clerk = await FindsAsync();
        AsCustodian();
        return (clerk, await FindsAsync());
    }
}
