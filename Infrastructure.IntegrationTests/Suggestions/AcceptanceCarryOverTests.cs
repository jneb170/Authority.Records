using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The start-up step that keeps what the release before this one chose on its checkbox (roadmap 1G.0 PR 22, automatic acceptance A27):
/// after a rollback that image writes <c>AcceptsAutomatically</c> and knows no rule. Its "off" is taken over the rules; its "on" is not,
/// because accepting more takes a person on this release. Until the step has run, the engine accepts nothing for a connection whose
/// checkbox was cleared.
/// </summary>
public sealed class AcceptanceCarryOverTests : SuggestionHarness
{
    private static readonly Row Call = new("26-0001") { Seq = "1", Badge = "412", Dispo = "RPT" };

    private Task<int> StartUpAsync() => AsTheHost(() => AcceptanceCarryOver.RunAsync(Provider, Logs.Factory.CreateLogger("carry-over"), Time));

    private async Task<InterfaceConnection> ConnectionAsync(bool rulesOn)
    {
        var connection = await DispatchAsync();
        if (rulesOn)
        {
            await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);
            await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        }
        return connection;
    }

    /// <summary>What the image before writes when somebody ticks or clears its checkbox: the column, and nothing of a rule.</summary>
    private async Task OlderImageSetsAsync(InterfaceConnection connection, bool accepts)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.AcceptsAutomatically, accepts)));
    }

    private async Task<(bool Column, List<string> Positions, List<InterfaceConnectionChange> History)> StoredAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        var column = await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id).Select(c => c.AcceptsAutomatically).SingleAsync();
        var history = await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking().Where(h => h.ConnectionId == connection.Id)
            .OrderByDescending(h => h.ConnectionVersion).ToListAsync();
        return (column, [.. (await StoredRulesAsync(connection.Id)).Select(r => r.Position)], history);
    }

    [Fact]
    public async Task A_checkbox_cleared_on_the_image_before_turns_both_rules_off_and_meanwhile_nothing_is_accepted()
    {
        var connection = await ConnectionAsync(rulesOn: true);
        await OlderImageSetsAsync(connection, accepts: false);

        // Before the step has run (a start-up that failed, or the minutes until the next one): the engine goes by the stricter of the two.
        AsAdmin();
        await ImportAsync(connection, Call);
        await MakeDraftsAsync();
        Assert.Empty(await ReportsAsync());

        Assert.Equal(1, await StartUpAsync());

        var (column, positions, history) = await StoredAsync(connection);
        Assert.False(column);
        Assert.Equal(["Off", "Off"], positions);
        Assert.Equal((InterfaceConnectionChange.TheSystem, true),
            (history[0].ChangedByUserId, history[0].Summary.Contains("was cleared on the release before this one", StringComparison.Ordinal)));
        Assert.All(await StoredRulesAsync(connection.Id), r => Assert.Null(r.ChangedByUserId));
        // The page says so, with nobody's name, and a person can turn it on again.
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        Assert.All(shown.Kinds, k => Assert.Equal((InterfaceAcceptancePosition.Off, null), (k.Position, k.ChangedBy)));
        Assert.Equal("The system", (await Send(new GetInterfaceConnectionHistoryQuery(connection.Id)))[0].ChangedBy);
        // A second start finds the two agreeing and writes nothing.
        Assert.Equal(0, await StartUpAsync());
        Assert.Equal(history.Count, (await StoredAsync(connection)).History.Count);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);
        Assert.Equal(0, await StartUpAsync());
        Assert.Equal(["Off", "On"], (await StoredAsync(connection)).Positions);
    }

    [Theory]
    [InlineData("no rule")]
    [InlineData("one rule on")]
    [InlineData("both on, stopped")]
    public async Task A_checkbox_ticked_on_the_image_before_is_not_carried_over(string rules)
    {
        var connection = await ConnectionAsync(rulesOn: rules == "both on, stopped");
        if (rules == "one rule on")
            await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);
        if (rules == "both on, stopped")
        {
            await using var db = CreateDb();
            await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id).ExecuteUpdateAsync(c => c
                .SetProperty(x => x.AcceptanceStoppedUtc, Now).SetProperty(x => x.AcceptanceStopReason, "Volume").SetProperty(x => x.AcceptsAutomatically, false));
        }
        var before = await StoredAsync(connection);
        await OlderImageSetsAsync(connection, accepts: true);

        Assert.Equal(1, await StartUpAsync());

        var (column, positions, history) = await StoredAsync(connection);
        Assert.False(column);
        Assert.Equal(before.Positions, positions);
        Assert.Equal(before.History.Count + 1, history.Count);
        Assert.Equal((InterfaceConnectionChange.TheSystem, true),
            (history[0].ChangedByUserId, history[0].Summary.Contains("was not carried over", StringComparison.Ordinal)));
        if (rules == "both on, stopped")
        {
            await using var db = CreateDb();
            Assert.NotNull(await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id).Select(c => c.AcceptanceStoppedUtc).SingleAsync());
        }
        // Corrections were never turned on by a person of this release: a call's corrected time still waits.
        AsAdmin();
        await ImportAsync(connection, Call with { Badge = "", Dispo = "" });
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Call with { Badge = "", Dispo = "", Seq = "2", Received = "12/20/2026 13:45" });
        await MakeDraftsAsync();
        Assert.Equal(new DateTime(2026, 12, 20, 20, 5, 0), (await ReportAsync(report)).ReportedOnUtc);
        Assert.Equal(0, await StartUpAsync());
    }

    [Fact]
    public async Task Where_the_column_and_the_rules_agree_or_the_connection_is_retired_the_step_writes_nothing()
    {
        var on = await ConnectionAsync(rulesOn: true);
        var off = await ConnectionAsync(rulesOn: false);
        var retired = await ConnectionAsync(rulesOn: true);
        AsAdmin();
        await using (var db = CreateDb())
        {
            var version = await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == retired.Id).Select(c => c.Version).SingleAsync();
            await Send(new RetireInterfaceConnectionCommand(retired.Id, version));
        }
        var before = (await StoredAsync(on), await StoredAsync(off), await StoredAsync(retired));

        Assert.Equal(0, await StartUpAsync());

        Assert.Equal((true, 2), ((await StoredAsync(on)).Column, (await StoredAsync(on)).Positions.Count(p => p == "On")));
        Assert.Equal(before.Item1.History.Count, (await StoredAsync(on)).History.Count);
        Assert.Equal(before.Item2.History.Count, (await StoredAsync(off)).History.Count);
        Assert.Equal(before.Item3.History.Count, (await StoredAsync(retired)).History.Count);
        Assert.Equal(["On", "On"], (await StoredAsync(retired)).Positions);
    }
}
