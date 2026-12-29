using System.Globalization;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The other counts that stop a connection's acceptance, a correction on trial, and the stop's write when it meets somebody else's save
/// (roadmap 1G.0 PR 23, automatic acceptance, A10, A16): each through the engine's own pass with nobody signed in. The limit within an
/// hour, the agreement's date and a new matching are in <see cref="AcceptanceTrialAndStopTests"/>.
/// </summary>
public sealed class AcceptanceStopCountsTests : AcceptanceStopHarness
{
    private readonly Meanwhile _meanwhile = new();
    private readonly GivenUserAgencyRoles _roles = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<SaveChangesInterceptor>(_meanwhile);
        // One administrator, so that a stop's notification can be counted.
        _roles.Give(UserB, RoleNames.Admin);
        services.AddSingleton<IUserAgencyRoles>(_roles);
        services.AddSingleton<IUserRoleStore>(new GivenAccounts(GivenAccounts.Of(UserB, JurisdictionId, AgencyA, RoleNames.Admin)));
    }

    /// <summary>
    /// Runs once, before the next save that changes a connection, outside that save's flow: what somebody else saved between the engine's
    /// read of the connection and its own write.
    /// </summary>
    private sealed class Meanwhile : SaveChangesInterceptor
    {
        public Func<Task>? BeforeAConnectionIsSaved { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeAConnectionIsSaved is { } work
                && eventData.Context!.ChangeTracker.Entries<InterfaceConnection>().Any(e => e.State == EntityState.Modified))
            {
                BeforeAConnectionIsSaved = null;
                Task meanwhile;
                using (ExecutionContext.SuppressFlow())
                    meanwhile = Task.Run(work);
                await meanwhile;
            }
            return result;
        }
    }

    private async Task<int> NoticesAsync()
    {
        await using var db = CreateDb();
        return await db.WorkNotices.IgnoreQueryFilters().CountAsync(n => n.Kind == WorkNoticeKinds.AcceptanceStopped && n.ClearedAtUtc == null);
    }

    private async Task<int> AcceptedAsync() => (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted);

    [Fact]
    public async Task Three_of_the_latest_acceptances_undone_or_overruled_stop_acceptance_and_not_two()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        for (var call = 1; call <= 4; call++)
            await SystemSendsAsync(connection, Call(call));
        var made = (await StoredSuggestionsAsync()).Where(s => s.Status == InterfaceSuggestionStatus.Accepted).OrderBy(s => s.AnsweredUtc).ToList();
        Assert.Equal(4, made.Count);

        // A person deletes one automatic draft and undoes another: two of the latest four.
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(made[0].RecordId!.Value));
        await Send(new UndoSuggestionCommand(made[1].Id));
        await SystemSendsAsync(connection, Call(5));

        // One short of the limit: the fifth is made.
        Assert.Equal(5, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        // A third.
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(made[2].RecordId!.Value));
        await SystemSendsAsync(connection, Call(6));

        Assert.Equal(5, await AcceptedAsync());
        var stopped = await StoredAsync(connection);
        Assert.Equal((InterfaceAcceptanceStopReasons.OftenOverruled, false, InterfaceConnectionStatus.Live),
            (stopped.AcceptanceStopReason, stopped.AcceptsAutomatically, stopped.Status));
        // The history says what was found in numbers, and names no report.
        var line = Assert.Single(await HistoryOfAsync(connection), l => l.StartsWith("Automatic acceptance stopped", StringComparison.Ordinal));
        Assert.Contains("3 of the latest 5", line, StringComparison.Ordinal);
        Assert.DoesNotContain("26-", line, StringComparison.Ordinal);
        // The sixth was clean, and waits as what the stop left.
        Assert.Equal("On", Assert.Single(await DecisionsAsync(), d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept).Position);
        Assert.Equal(1, await NoticesAsync());
    }

    [Fact]
    public async Task An_acceptance_a_person_undid_after_more_than_seven_days_does_not_count()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        for (var call = 1; call <= 3; call++)
            await SystemSendsAsync(connection, Call(call));
        var made = await StoredSuggestionsAsync();
        Assert.All(made, s => Assert.Equal(InterfaceSuggestionStatus.Accepted, s.Status));

        Time.Advance(InterfaceConnection.OverruledWithin + TimeSpan.FromMinutes(1));
        AsAdmin();
        foreach (var suggestion in made)
            await Send(new UndoSuggestionCommand(suggestion.Id));
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal(InterfaceSuggestionStatus.Undone, s.Status));
        // A call of the day the clock now says.
        await SystemSendsAsync(connection, Call(4) with { Received = Time.GetUtcNow().ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) + " 00:05" });

        Assert.Equal(4, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task Five_tries_that_failed_on_our_side_one_after_another_stop_acceptance_and_not_four(int failing, bool stops)
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        // A second officer on dispatch's list, whose calls are clean.
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "731", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, [.. Enumerable.Range(1, failing).Select(Call)]);
        // The first officer's account can be read by nobody: each draft for them fails after its try was counted, and is tried again a
        // minute later.
        ChangeAccount(Officer, u => u with { Roles = null! });
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal(1, s.DraftTries));
        // Nothing stops for them alone, whatever their number: each try sees the others, one fewer than with itself.
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        // A call for the other officer, a minute on: clean, and the limit is counted before its draft is made.
        AsAdmin();
        await ImportAsync(connection, Call(failing + 1) with { Badge = "731" });
        await MakeDraftsAsync();

        var stored = await StoredAsync(connection);
        Assert.Equal(stops ? InterfaceAcceptanceStopReasons.OurErrors : null, stored.AcceptanceStopReason);
        Assert.Equal(stops ? 0 : 1, await AcceptedAsync());
        Assert.Equal(stops ? 1 : 0, await NoticesAsync());
        if (!stops)
            return;
        var line = Assert.Single(await HistoryOfAsync(connection), l => l.StartsWith("Automatic acceptance stopped", StringComparison.Ordinal));
        Assert.Contains("5 tries", line, StringComparison.Ordinal);
        // The one that met the limit was clean. It was not tried, so no try of it failed.
        var met = Assert.Single(await DecisionsAsync(), d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept);
        var left = (await StoredSuggestionsAsync()).Single(s => s.Id == met.SuggestionId);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null), (left.Status, left.Reason));
    }

    private static readonly DateTime Taken = new(2026, 12, 20, 20, 5, 0);

    /// <summary>The call 26-0001 as it came first (14:05), and as dispatch corrects it (13:45).</summary>
    private static readonly Row First = new("26-0001") { Seq = "1" }, Second = new("26-0001") { Seq = "2", Received = "12/20/2026 13:45" };

    [Fact]
    public async Task A_correction_on_trial_leaves_the_report_as_it_was_and_keeps_what_the_engine_would_have_done()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, InterfaceAcceptancePosition.Trial);
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        var before = await ReportAsync(report);
        Assert.Equal(Taken, before.ReportedOnUtc);

        // Dispatch corrects the call's time.
        AsAdmin();
        await ImportAsync(connection, Second);
        Assert.Equal(1, await MakeDraftsAsync());

        // Nothing of the report changed, and nobody's name is on it but the officer's.
        var after = await ReportAsync(report);
        Assert.Equal((before.ReportedOnUtc, before.Version, before.ModifiedBy), (after.ReportedOnUtc, after.Version, after.ModifiedBy));
        // The correction waits as with the kind off, with nothing said; what the engine would have done is on its decision alone.
        var waits = Assert.Single(await StoredSuggestionsAsync(), s => s.Kind == InterfaceSuggestionKind.ReportChange);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (waits.Status, waits.Reason, waits.DraftDueUtc));
        var decision = Assert.Single(await DecisionsAsync());
        Assert.Equal((waits.Id, InterfaceAcceptanceKinds.ReportCorrection, "Trial", InterfaceAcceptanceOutcomes.WouldAccept, null),
            (decision.SuggestionId, decision.Kind, decision.Position, decision.Outcome, decision.Reason));
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task A_stop_whose_write_meets_somebody_elses_save_is_made_again_and_nothing_is_accepted_meanwhile()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));

        // Between the engine's read of the connection and its write of the stop, the row is saved by somebody else: another name, and
        // another version, as an administrator's save leaves it.
        _meanwhile.BeforeAConnectionIsSaved = async () =>
        {
            await using var db = CreateDb();
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id).ExecuteUpdateAsync(c => c
                .SetProperty(x => x.Name, "Dispatch, north")
                .SetProperty(x => x.RowVersion, Guid.NewGuid().ToByteArray())));
        };
        await SystemSendsAsync(connection, Call(6));

        // The stop did not hold, and nothing of it is half written: no stop, no line of history, no decision, nobody told. The other save stands.
        Assert.Null(_meanwhile.BeforeAConnectionIsSaved);
        var meanwhile = await StoredAsync(connection);
        Assert.Equal((false, "Dispatch, north"), (meanwhile.AcceptanceIsStopped, meanwhile.Name));
        Assert.DoesNotContain(await HistoryOfAsync(connection), l => l.StartsWith("Automatic acceptance stopped", StringComparison.Ordinal));
        Assert.DoesNotContain(await DecisionsAsync(), d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept);
        Assert.Equal(0, await NoticesAsync());
        // Nor was the sixth accepted: it is to be tried again.
        Assert.Equal(5, await AcceptedAsync());
        var sixth = Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting);
        Assert.NotNull(sixth.DraftDueUtc);

        // Another call meanwhile meets the same limit, and its stop holds.
        await SystemSendsAsync(connection, Call(7));
        Assert.Equal(5, await AcceptedAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);

        // The sixth's next try finds acceptance stopped, and waits for a person as what the stop left. One stop, told once.
        Time.Advance(InterfaceSuggestion.DraftTryWait);
        await MakeDraftsAsync();
        Assert.Equal(5, await AcceptedAsync());
        Assert.Equal(2, (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept));
        Assert.Single(await HistoryOfAsync(connection), l => l.StartsWith("Automatic acceptance stopped", StringComparison.Ordinal));
        Assert.Equal(1, await NoticesAsync());
    }
}
