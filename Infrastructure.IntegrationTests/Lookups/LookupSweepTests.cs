using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>What a stop of the host leaves (roadmap 1G.1 PR 18a, D26, D28): its rows are ended with what is known, and nothing is ever asked from them.</summary>
public sealed class LookupSweepTests : LookupHarness
{
    [Fact]
    public async Task A_start_ends_the_rows_the_last_run_left_and_asks_nothing()
    {
        await SetUpAsync();
        var notSent = await LeftAsync(handedOver: false);
        var handedOver = await LeftAsync(handedOver: true, answered: ScriptedSwitch.National);
        var unknown = await LeftAsync(handedOver: true, ended: LookupOutcome.NotKnownTaken);
        Time.Advance(TimeSpan.FromSeconds(5));

        await SweepAsync(hostBeganAtUtc: Now);

        var row = await RowAsync(notSent);
        Assert.Equal((LookupOutcome.RestartedNotSent, Now), (row.Outcome, row.EndedAtUtc!.Value));
        Assert.All(row.Sources, s => Assert.Equal(LookupSourceState.NotAsked, s.State));
        row = await RowAsync(handedOver);
        Assert.Equal((LookupOutcome.RestartedNotShown, Now), (row.Outcome, row.EndedAtUtc!.Value));
        // One that had answered says so still, and that it was never shown; one that was waited for did not answer us.
        Assert.Equal([LookupSourceState.Answered, LookupSourceState.NoAnswer, LookupSourceState.NoAnswer], row.Sources.OrderBy(s => s.Position).Select(s => s.State));
        Assert.All(row.Sources, s => Assert.Null(s.ShownAtUtc));
        row = await RowAsync(unknown);
        Assert.Equal(LookupOutcome.NotKnownTaken, row.Outcome);
        Assert.All(row.Sources, s => Assert.Equal(LookupSourceState.NoAnswer, s.State));
        Assert.Empty(Switch.Asked);
    }

    [Fact]
    public async Task What_this_host_carries_or_is_about_to_send_stands()
    {
        var began = Now;
        await SetUpAsync();
        var carried = await RunAsync();
        var between = await LeftAsync(handedOver: false);
        // The desk has to be waiting before the clock is moved at all: a wait begun while it moves would end too late.
        await UntilAsync(() => Time.IsWaitedForAt(carried.NextClock!.Value), "the desk waits for the switch to take it");
        Time.Advance(TimeSpan.FromSeconds(9));

        await SweepAsync(hostBeganAtUtc: began);

        Assert.Equal(LookupOutcome.Asked, (await RowAsync(carried.Id)).Outcome);
        Assert.Equal(LookupOutcome.Asked, (await RowAsync(between)).Outcome);

        // Longer than any request lives: its second save failed, so nothing was sent.
        Time.Advance(TimeSpan.FromMinutes(3));
        // By then the desk has a save of its own to make, beside the test and on the one connection the tests' database is: it is made first.
        await UntilAsync(() => carried.Facts().Outcome == LookupOutcome.NotKnownTaken && !carried.Unkept, "the desk saved that the switch did not say it took it");
        await SweepAsync(hostBeganAtUtc: began);
        Assert.Equal(LookupOutcome.NotLogged, (await RowAsync(between)).Outcome);
        Assert.Equal(LookupOutcome.NotKnownTaken, (await RowAsync(carried.Id)).Outcome);
    }

    [Fact]
    public async Task Another_agencys_and_another_jurisdictions_rows_are_ended_as_well()
    {
        await SetUpAsync();
        var elsewhere = await LeftAsync(handedOver: true, agency: AgencyB);
        Time.Advance(TimeSpan.FromSeconds(5));
        await SweepAsync(hostBeganAtUtc: Now);
        Assert.Equal(LookupOutcome.RestartedNotShown, (await RowAsync(elsewhere)).Outcome);
    }

    /// <summary>A row as a run of the host that is gone left it.</summary>
    private async Task<Guid> LeftAsync(bool handedOver, string? answered = null, LookupOutcome? ended = null, Guid? agency = null)
    {
        var row = Lookup.Ask(
            new LookupAsking(Guid.NewGuid(), JurisdictionId, agency ?? AgencyA, UserA, LookupKind.Vehicle, 1, null, null, null, null, Now),
            new LookupSending(Guid.NewGuid(), ScriptedSwitch.ConnectorKey, Ori, "TX-A100", DeviceName), [1], [],
            [(ScriptedSwitch.National, "NCIC"), (ScriptedSwitch.State, "TCIC"), (ScriptedSwitch.Records, "Vehicle and license records")]);
        if (handedOver)
            row.HandOver(Now);
        if (answered is not null)
            row.Source(answered, "NCIC").Answered(Now);
        if (ended is { } outcome)
            row.End(outcome, Now);
        await using var db = CreateDb();
        db.Lookups.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }
}
