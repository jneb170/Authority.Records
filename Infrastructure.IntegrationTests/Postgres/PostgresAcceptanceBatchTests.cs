using Infrastructure.IntegrationTests.Suggestions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Data accepted together by its count on PostgreSQL (roadmap 1G.0 PR 23, second part, A28), which production runs: each request with a connection of its
/// own, so that two confirmations really meet, and the reads of a batch, of a stop and of the page as the server runs them.
/// </summary>
public sealed class PostgresAcceptanceBatchTests : AcceptanceBatchHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddSingleton(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)).Options);
        services.AddTransient<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp, sp.GetRequiredService<DbContextOptions<AppDbContext>>()));
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Of_confirmations_of_one_count_at_once_one_is_made_on_postgres()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var file = await UploadAsync(connection, Calls(4));
        AsAdmin();
        Assert.Equal((file, InterfaceAcceptanceBatchState.WaitsForConfirmation, 4),
            Assert.Single(await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id))) is var read ? (read.Id, read.State, read.Reports!.Value) : default);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await Send(new ConfirmInterfaceFileCountCommand(file, 4, 0));
                return "confirmed";
            }
            // First: one that reads the count as the first confirmation is saved finds another, and that conflict is a refusal with a code too.
            catch (Exception conflict) when (conflict is DbUpdateConcurrencyException or RecordVersionConflictException)
            {
                return "conflict";
            }
            catch (DomainException refused)
            {
                return refused.Code;
            }
        })).WaitAsync(TimeSpan.FromMinutes(2));

        Assert.Single(answers, a => a == "confirmed");
        Assert.All(answers, a => Assert.Contains(a, new[] { "confirmed", "conflict", InterfaceAcceptanceBatch.LetThroughCode }));
        await WorkAsync();
        Assert.Equal(4, await MadeAsync());
        Assert.Single(await HistoryOfAsync(connection), h => h.Contains("4 new reports and 0 corrections confirmed", StringComparison.Ordinal));
        AsAdmin();
        Assert.Equal((4, 0, 0), (await ShownAsync(connection)).Week is var week ? (week.Accepted, week.LeftToPerson, week.Undone) : default);
    }

    [PostgresFact]
    public async Task Starting_again_after_a_stop_asks_about_a_file_that_is_not_done_and_about_what_the_stop_left_on_postgres()
    {
        var connection = await DraftsOnAskingAboveAsync(2, anySize: true);
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        // One file the engine has decided since the stop, and one it has not come to.
        await UploadAsync(connection, Calls(3));
        AsAdmin();
        var unfinished = (await ImportAsync(connection, Calls(4, from: 10))).BatchId;

        AsAdmin();
        Assert.Equal(3, (await ShownAsync(connection)).Stop!.LeftWaiting);
        var again = await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));
        await WorkAsync();

        Assert.Equal(0, await MadeAsync());
        AsAdmin();
        var asks = (await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id))).Where(b => b.State == InterfaceAcceptanceBatchState.WaitsForConfirmation).ToList();
        Assert.Equal(new[] { (unfinished, 4), (again.AcceptanceBatchId!.Value, 3) }.Order(), asks.Select(b => (b.Id, b.Reports!.Value)).Order());
        await Send(new ConfirmInterfaceFileCountCommand(unfinished, 4, 0));
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, again.AcceptanceBatchId.Value, 3, 0));
        await WorkAsync();
        Assert.Equal(7, await MadeAsync());
    }
}
