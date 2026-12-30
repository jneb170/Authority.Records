using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>The reach suite (roadmap 1.20 PR 10b) on PostgreSQL, which production runs: the columns, the foreign keys and the statements of the real schema.</summary>
public sealed class PostgresCourtOrderReachTests : CourtOrderReachHarness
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
    public Task Whole_matter() => A_whole_matter_and_the_person_leave_nothing_behind_once_the_order_has_ended();

    [PostgresFact]
    public Task Sealed_and_then_destroyed() => A_sealed_arrest_that_a_later_order_destroys_is_forgotten_by_both_orders();

    [PostgresFact]
    public Task Taken_out_of_a_report() => A_person_taken_out_of_a_report_that_stays_is_nowhere_once_the_order_has_ended();

    [PostgresFact]
    public Task Whole_matter_after_a_restore() => A_whole_matter_and_the_person_are_gone_again_after_a_restore(Unknown);

    [PostgresFact]
    public Task Taken_out_of_a_report_after_a_restore() => A_person_taken_out_of_a_report_that_stays_is_nowhere_once_the_order_has_ended(Unknown);
}
