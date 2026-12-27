using System.Data.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Search;

/// <summary>
/// Roadmap 1.14 A6 and "Completeness": a search has a budget for the whole of it, waiting for a rebuild included, and
/// fails with its own typed failure when the budget runs out or a rebuild began while it read; a group that fails fails
/// the search, which never answers in part. A test that waits for the budget to run out shortens it, and waits for the
/// event that ends it (a statement held until the budget cancels it, a rebuild that does not end), never for a number of
/// seconds.
/// </summary>
public sealed class SearchAllBudgetTests : MasterIndexHarness
{
    private readonly CommandHook _hook = new();

    /// <summary>Read by each request's handler: a test that waits for the budget to run out shortens it first.</summary>
    private readonly SearchOptions _options = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(Options.Create(_options));
        services.ConfigureDbContext<SqliteTestAppDbContext>((_, o) => o.AddInterceptors(_hook));
    }

    private void ShortBudget() => _options.Budget = TimeSpan.FromMilliseconds(300);

    private async Task LocationAsync(string street)
    {
        await using var db = CreateDb();
        db.Locations.Add(new LocationFactory().Create(JurisdictionId, street, "Plano", streetNumber: "10"));
        await db.SaveChangesAsync();
    }

    private Task<SearchAllResult> SearchAsync(string term) => Send(new SearchAllQuery(term));

    private async Task<string> LastOutcomeAsync()
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.RequestName == nameof(SearchAllQuery))
            .ToListAsync()).OrderBy(a => a.OccurredOnUtc).Last().Outcome;
    }

    [Fact]
    public async Task A_search_still_reading_when_its_budget_runs_out_fails_as_timed_out()
    {
        await LocationAsync("Budget Ln");
        // The location group's statement waits until the search's budget cancels it.
        _hook.Before("\"LocationReadModels\"", (_, token) => Task.Delay(Timeout.Infinite, token));
        ShortBudget();

        var failure = await Assert.ThrowsAsync<SearchUnavailableException>(() => SearchAsync("Budget"));

        Assert.Equal(SearchUnavailableException.TimeoutCode, failure.Code);
        Assert.Equal("The search took too long. Add a word or search one kind.", failure.Message);
        Assert.NotEqual(AuditOutcomes.Succeeded, await LastOutcomeAsync());
    }

    [Fact]
    public async Task A_search_waiting_on_a_rebuild_that_outlasts_its_budget_fails_as_rebuilding()
    {
        using var rebuild = RebuildReadModelsHandler.Begin(JurisdictionId);
        ShortBudget();

        var failure = await Assert.ThrowsAsync<SearchUnavailableException>(() => SearchAsync("Anything"));

        Assert.Equal(SearchUnavailableException.RebuildingCode, failure.Code);
        Assert.Equal("The lists are being rebuilt. Try again shortly.", failure.Message);
    }

    [Fact]
    public async Task A_rebuild_that_begins_while_the_groups_are_read_fails_the_search()
    {
        await LocationAsync("Midway Rd");
        // A rebuild starts (and here ends at once) while the location group is read: rows it was about to add may have been missing.
        _hook.Before("\"LocationReadModels\"", (_, _) =>
        {
            RebuildReadModelsHandler.Begin(JurisdictionId).Dispose();
            return Task.CompletedTask;
        });

        var failure = await Assert.ThrowsAsync<SearchUnavailableException>(() => SearchAsync("Midway"));

        Assert.Equal(SearchUnavailableException.RebuildingCode, failure.Code);
    }

    [Fact]
    public async Task A_group_that_fails_fails_the_whole_search()
    {
        await LocationAsync("Failing Way");
        _hook.Before("\"ArrestReadModels\"", (_, _) => throw new InvalidOperationException("The arrest group failed."));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => SearchAsync("Failing"));

        Assert.Equal("The arrest group failed.", failure.Message);
        Assert.Equal(AuditOutcomes.Failed, await LastOutcomeAsync());
    }

    [Fact]
    public async Task A_search_the_caller_cancels_ends_as_cancelled_not_as_a_typed_failure()
    {
        await LocationAsync("Cancel Ct");
        using var caller = new CancellationTokenSource();
        // The caller goes away while the location group is read.
        _hook.Before("\"LocationReadModels\"", async (_, token) =>
        {
            await caller.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
        });

        using var scope = Provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<MediatR.ISender>();
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => sender.Send(new SearchAllQuery("Cancel"), caller.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
    }

    /// <summary>Runs an action before each statement whose text holds a table's name, once set.</summary>
    private sealed class CommandHook : DbCommandInterceptor
    {
        private (string Table, Func<DbCommand, CancellationToken, Task> Action)? _before;

        public void Before(string table, Func<DbCommand, CancellationToken, Task> action) => _before = (table, action);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_before is { } before && command.CommandText.Contains(before.Table, StringComparison.Ordinal))
                await before.Action(command, cancellationToken);
            return result;
        }
    }
}
