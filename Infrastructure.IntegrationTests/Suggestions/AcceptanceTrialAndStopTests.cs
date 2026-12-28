using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The trial, the decision rows and the limits that stop a connection's acceptance (roadmap 1G.0 PR 23, automatic acceptance, A9, A10,
/// A16): each through the engine's own pass with no signed-in user.
/// </summary>
public sealed class AcceptanceTrialAndStopTests : SuggestionHarness
{
    private async Task PositionAsync(InterfaceConnection connection, string kind, InterfaceAcceptancePosition position)
    {
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        await Send(new SetInterfaceAcceptanceCommand(connection.Id, kind, position, null, shown.Kinds.Single(k => k.Kind == kind).Revision));
    }

    /// <summary>A call that needs a report, for the officer dispatch lists, at an address of its own (two at one address may be one event).</summary>
    private static Row Call(int number) => Needed($"26-{number:0000}") with { Badge = "412", Address = $"{number} Elm St" };

    /// <summary>The call as the connected system hands it in with its key: as an import, received from nobody. Then the engine's pass.</summary>
    private async Task SystemSendsAsync(InterfaceConnection connection, Row row)
    {
        AsAdmin();
        Time.Advance(TimeSpan.FromMinutes(1));
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id, File(row)));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.BatchId == receipt.BatchId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid())));
        await RunWorkerAsync();
        await MakeDraftsAsync();
    }

    private async Task<List<InterfaceAcceptanceDecision>> DecisionsAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceAcceptanceDecisions.IgnoreQueryFilters().AsNoTracking().OrderBy(d => d.DecidedUtc).ToListAsync();
    }

    private async Task<InterfaceConnection> StoredAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == connection.Id);
    }

    private async Task<InterfaceConnection> DraftsOnWithLimitAsync(int hourly)
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.AcceptanceHourlyLimit, hourly)));
        return connection;
    }

    [Fact]
    public async Task A_trial_writes_its_decisions_and_nothing_else_and_tells_the_queue_nothing()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        // A trial is no "on": the column the release before reads stays off, and nobody had to confirm it.
        Assert.False((await StoredAsync(connection)).AcceptsAutomatically);
        AsAdmin();
        await ImportAsync(connection, Call(1), Needed("26-0002") with { Address = "2 Elm St" });

        Assert.Equal(2, await MakeDraftsAsync());

        Assert.Empty(await ReportsAsync());
        // Both wait as with the kind off: no reason is shown for the one the engine would have left, or a reviewer could tell the two apart.
        Assert.All(await StoredSuggestionsAsync(), s =>
            Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (s.Status, s.Reason, s.DraftDueUtc)));
        var decisions = await DecisionsAsync();
        Assert.Equal(2, decisions.Count);
        Assert.All(decisions, d => Assert.Equal(("Trial", InterfaceAcceptanceKinds.ReportDraft, connection.Id), (d.Position, d.Kind, d.ConnectionId)));
        Assert.Equal((InterfaceAcceptanceOutcomes.WouldAccept, null), Assert.Single(decisions, d => d.Reason is null) is var clean ? (clean.Outcome, clean.Reason) : default);
        Assert.Equal(InterfaceAcceptanceOutcomes.Left, Assert.Single(decisions, d => d.Reason == nameof(InterfaceNoDraftReason.OfficerNotMatched)).Outcome);
        // Nothing stopped, and nothing of the connection changed.
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task Each_draft_started_leaves_a_decision_that_names_the_rule()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        AsAdmin();
        await ImportAsync(connection, Call(1), Needed("26-0002") with { Address = "2 Elm St" });

        await MakeDraftsAsync();

        Assert.Single(await ReportsAsync());
        var decisions = await DecisionsAsync();
        var accepted = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted);
        Assert.Equal(("On", 1, null, null), (accepted.Position, accepted.RuleRevision, accepted.Reason, accepted.PersonDid));
        // What was left says why on the suggestion and on its decision.
        var left = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.Left);
        Assert.Equal(nameof(InterfaceNoDraftReason.OfficerNotMatched), left.Reason);
        Assert.Equal(InterfaceNoDraftReason.OfficerNotMatched, (await StoredSuggestionsAsync()).Single(s => s.Id == left.SuggestionId).Reason);
    }

    [Fact]
    public async Task More_live_acceptances_in_an_hour_than_the_limit_stop_acceptance_and_not_one_before()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));

        // At the limit: five were made, and nothing stopped.
        Assert.Equal(5, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        await SystemSendsAsync(connection, Call(6));

        // The sixth would be more than five: it is not made, and the connection's acceptance stops. The connection itself keeps running.
        Assert.Equal(5, (await ReportsAsync()).Count);
        var stopped = await StoredAsync(connection);
        Assert.Equal((InterfaceAcceptanceStopReasons.TooMany, false, InterfaceConnectionStatus.Live),
            (stopped.AcceptanceStopReason, stopped.AcceptsAutomatically, stopped.Status));
        Assert.NotNull(stopped.AcceptanceStoppedUtc);
        await using (var db = CreateDb())
        {
            // One line of history by the system, which says what was found and names no record.
            var line = Assert.Single(await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectionId == connection.Id && c.Summary.StartsWith("Automatic acceptance stopped")).ToListAsync());
            Assert.Equal(InterfaceConnectionChange.TheSystem, line.ChangedByUserId);
            Assert.Contains("more than 5", line.Summary, StringComparison.Ordinal);
        }
        // The one that met the limit waits for a person with nothing said, and its decision says it was clean: it is what the stop left.
        var decisions = await DecisionsAsync();
        Assert.Equal(5, decisions.Count(d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted));
        var met = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept);
        Assert.Equal("On", met.Position);
        var waits = (await StoredSuggestionsAsync()).Single(s => s.Id == met.SuggestionId);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (waits.Status, waits.Reason, waits.DraftDueUtc));

        // Stopped, what arrives is decided as in a trial and waits; the stop is written once.
        await SystemSendsAsync(connection, Call(7));
        Assert.Equal(5, (await ReportsAsync()).Count);
        Assert.Equal(2, (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept));
        await using (var db = CreateDb())
            Assert.Single(await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectionId == connection.Id && c.Summary.StartsWith("Automatic acceptance stopped")).ToListAsync());
    }

    [Fact]
    public async Task A_file_a_person_uploaded_does_not_count_toward_the_limit_in_an_hour()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        AsAdmin();
        await ImportAsync(connection, Enumerable.Range(1, 7).Select(Call).ToArray());

        await MakeDraftsAsync();

        Assert.Equal(7, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        // And what came in the file leaves the hour's count of live traffic where it was: five more by the system's own key are made.
        for (var call = 8; call <= 12; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Equal(12, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task An_agreement_whose_review_date_has_passed_stops_acceptance_at_the_next_act()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.AgreementReviewDue, DateOnly.FromDateTime(Now.AddDays(-2)))));
        AsAdmin();
        await ImportAsync(connection, Call(1));

        await MakeDraftsAsync();

        Assert.Empty(await ReportsAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.AgreementDue, (await StoredAsync(connection)).AcceptanceStopReason);
    }
}
