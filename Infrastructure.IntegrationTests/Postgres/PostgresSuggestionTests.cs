using Infrastructure.IntegrationTests.Suggestions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Accepting a suggestion on PostgreSQL (roadmap 1G.0, D15), which production runs and where two requests really run at once: the
/// harness of the pipeline tests with its records database on the server, so each request has a connection of its own.
/// </summary>
public sealed class PostgresSuggestionTests : SuggestionHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly BeforeTheReport _hook = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        // As the host registers it: a context for each request that asks for one.
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddSingleton(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)).AddInterceptors(_hook).Options);
        services.AddTransient<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp, sp.GetRequiredService<DbContextOptions<AppDbContext>>()));
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Two_workers_at_once_make_one_draft_of_each_call_on_postgres()
    {
        var dispatch = await DispatchAsync();
        await DraftsOnAsync(dispatch);
        var numbers = Enumerable.Range(1, 6).Select(n => $"26-{n:D4}").ToArray();
        // Each at its own address: two calls for one officer at the same address within half an hour may be one call (PR 22).
        await ImportAsync(dispatch, [.. numbers.Select((n, i) => Needed(n) with { Badge = "412", Address = $"{500 + i} Oak St" })]);

        await MakeDraftsAsync(workers: 3).WaitAsync(TimeSpan.FromMinutes(2));
        // One that lost to another worker's try, or for the agency's next number, is made on the pass after its wait.
        Time.Advance(InterfaceSuggestion.DraftTryWait);
        await MakeDraftsAsync();

        var reports = await ReportsAsync();
        Assert.Equal(numbers, reports.Select(r => r.CFSNum).Order());
        Assert.Equal(numbers.Length, reports.Select(r => r.IncidentNum).Distinct().Count());
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal((InterfaceSuggestionStatus.Accepted, (Guid?)Officer), (s.Status, s.DraftedForUserId)));
        Assert.DoesNotContain(Logs.Lines, l => l.StartsWith("[Error]", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task Two_workers_at_once_write_each_correction_once_on_postgres()
    {
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        var numbers = Enumerable.Range(1, 6).Select(n => $"26-{n:D4}").ToArray();
        await ImportAsync(connection, [.. numbers.Select(n => new Row(n) { Seq = "1" })]);
        foreach (var number in numbers)
            await StartAsync(Officer, number);
        AsAdmin();
        await ImportAsync(connection, [.. numbers.Select(n => new Row(n) { Seq = "2", Received = "12/20/2026 13:45" })]);

        await MakeDraftsAsync(workers: 3).WaitAsync(TimeSpan.FromMinutes(2));
        // One that lost to another worker's try is made on the pass after its wait.
        Time.Advance(InterfaceSuggestion.DraftTryWait);
        await MakeDraftsAsync();

        Assert.All(await ReportsAsync(), r => Assert.Equal(new DateTime(2026, 12, 20, 19, 45, 0), r.ReportedOnUtc));
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal((InterfaceSuggestionStatus.Accepted, (Guid?)null), (s.Status, s.AnsweredByUserId)));
        await using var db = CreateDb();
        Assert.Equal(numbers.Length, await db.InterfaceRecordSources.CountAsync());
        Assert.DoesNotContain(Logs.Lines, l => l.StartsWith("[Error]", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task Two_accepts_at_once_make_one_report_on_postgres()
    {
        var rows = Enumerable.Range(1, 6).Select(n => Needed($"26-{n:D4}")).ToArray();
        await ImportAsync(await DispatchAsync(), rows);
        As(Supervisor);

        foreach (var suggestion in await StoredSuggestionsAsync())
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => TryAsync(suggestion.Id))).WaitAsync(TimeSpan.FromMinutes(2));

            var report = Assert.Single(await ReportsAsync(), r => r.CFSNum == Proposed(suggestion, "call-number"));
            Assert.Contains(answers, a => a.Made is not null);
            Assert.All(answers, a => Assert.True(a.Made?.IncidentId == report.Id
                || a.Refusal is InterfaceSuggestion.BeingAcceptedCode or InterfaceSuggestion.AnsweredCode, a.Refusal));
        }

        await using var db = CreateDb();
        Assert.Equal((6, 6, 6), (await db.Incidents.CountAsync(), await db.CallIncidentLinks.CountAsync(), await db.InterfaceRecordSources.CountAsync()));
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal(InterfaceSuggestionStatus.Accepted, s.Status));
        // No refused one took a number.
        Assert.Equal([1L, 2, 3, 4, 5, 6], (await ReportsAsync()).Select(r => long.Parse(r.IncidentNum[^4..], System.Globalization.CultureInfo.InvariantCulture)));
    }

    [PostgresFact]
    public async Task An_accept_so_slow_that_another_took_its_place_makes_no_second_report_on_postgres()
    {
        await ImportAsync(await DispatchAsync(), Needed("26-0001"));
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);
        AcceptedSuggestionDto? other = null;
        _hook.Act = async () =>
        {
            // Its report is ready to be saved, and it has taken so long that the next accept no longer waits for it.
            Time.Advance(InterfaceSuggestion.AcceptTimeout);
            other = await Send(new AcceptSuggestionCommand(suggestion.Id, 1));
        };

        var slow = await Send(new AcceptSuggestionCommand(suggestion.Id, 1));

        Assert.Equal(other, slow);
        Assert.Equal(other!.IncidentId, Assert.Single(await ReportsAsync()).Id);
        await using var db = CreateDb();
        Assert.Equal((1, 1), (await db.CallIncidentLinks.CountAsync(), await db.InterfaceRecordSources.CountAsync()));
    }

    [PostgresFact]
    public async Task The_queue_a_change_and_its_undo_run_on_postgres()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" }, Needed("26-0002") with { Seq = "1", Address = "100 Oak St" });
        await CreateLocationAsync("Oak", "Plano");
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });

        As(Supervisor);
        Assert.Equal(["26-0001", "26-0002"], (await QueueAsync()).Items.Select(i => i.CallNumber).Order(StringComparer.Ordinal));
        Assert.Equal(new SuggestionCountsDto(2, 0, 0), await Send(new GetSuggestionCountsQuery()));
        var suggestions = await StoredSuggestionsAsync();
        var change = suggestions.Single(s => s.Kind == InterfaceSuggestionKind.ReportChange);
        var made = suggestions.Single(s => s.Kind == InterfaceSuggestionKind.NewReport);
        Assert.Single((await Send(new GetSuggestionQuery(made.Id)))!.PossiblePlaces);

        await AcceptAsync(change.Id);
        Assert.Equal(new DateTime(2026, 12, 20, 19, 45, 0), (await ReportAsync(report)).ReportedOnUtc);
        Assert.Single((await Send(new GetIncidentSourcesQuery(report)))!);
        await Send(new UndoSuggestionCommand(change.Id));
        Assert.Equal(new DateTime(2026, 12, 20, 20, 5, 0), (await ReportAsync(report)).ReportedOnUtc);

        var draft = await AcceptAsync(made.Id);
        AsAdmin();
        await Send(new UndoSuggestionCommand(made.Id));
        Assert.True((await ReportAsync(draft.IncidentId)).IsDeleted);
        foreach (var (view, count) in new[] { (SuggestionQueueView.Open, 0), (SuggestionQueueView.Accepted, 0), (SuggestionQueueView.Undone, 2), (SuggestionQueueView.Settled, 0) })
            Assert.Equal(count, (await QueueAsync(view)).TotalCount);
    }

    private async Task<(AcceptedSuggestionDto? Made, string? Refusal)> TryAsync(Guid suggestionId)
    {
        try
        {
            return (await Send(new AcceptSuggestionCommand(suggestionId, 1)), null);
        }
        catch (DomainException refusal)
        {
            return (null, refusal.Code);
        }
    }

    /// <summary>Runs <see cref="Act"/> once, as the first save that adds a report starts.</summary>
    private sealed class BeforeTheReport : SaveChangesInterceptor
    {
        public Func<Task>? Act { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Act is { } act && eventData.Context!.ChangeTracker.Entries<Incident>().Any(e => e.State == EntityState.Added))
            {
                Act = null;
                await act();
            }
            return result;
        }
    }
}
