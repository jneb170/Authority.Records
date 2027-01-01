using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>What comes back (roadmap 1G.1 PR 18a, D11 to D13, D17, D25, D35): whom it is shown to, for how long, what the log says of it, and that it is written nowhere.</summary>
public sealed class LookupAnswerTests : LookupHarness
{
    [Fact]
    public async Task A_record_leads_and_no_record_no_answer_and_a_failure_each_read_as_what_they_are()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupTaken(), ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471", ("LIC", "KZR4471")),
            new LookupSourceFailed(ScriptedSwitch.Records));

        var under = await Send(new GetLookupQuery(held.Id));
        Assert.True(under is { Waiting: true, HeldUntilUtc: null, Outcome: LookupOutcome.Asked, Message: null });
        Assert.Equal([LookupSourceState.Answered, LookupSourceState.Waiting, LookupSourceState.Failed], under.Sources.Select(s => s.State));
        var hit = Assert.Single(under.Sources[0].Answers);
        Assert.Equal((LookupReading.Record, "STOLEN KZR4471", true, false), (hit.Reading, hit.Text, hit.NeedsConfirmation, hit.ArrivedLate));
        Assert.Equal(("LIC", "KZR4471"), (hit.Fields.Single().Name, hit.Fields.Single().Value));

        // The state's own file says nothing until its time is up: that is no answer, and never "no record".
        await PassAsync(held.WaitEndsAtUtc);
        await UntilAsync(() => !held.Waiting && !held.Unkept, "the wait ended");
        var ended = await Send(new GetLookupQuery(held.Id));
        Assert.Equal((LookupOutcome.Ended, false, LookupSourceState.NoAnswer), (ended.Outcome, ended.Waiting, ended.Sources[1].State));
        Assert.Empty(ended.Sources[1].Answers);
        Assert.Equal(held.WaitEndsAtUtc.AddMinutes(15), ended.HeldUntilUtc);
    }

    [Fact]
    public async Task Every_answer_of_a_source_that_sends_several_is_kept_and_a_late_one_comes_forward()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"), ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.license-plate", "STOLEN PLATE"));
        await PassAsync(held.WaitEndsAtUtc);
        await UntilAsync(() => !held.Waiting, "the wait ended");
        Time.Advance(TimeSpan.FromMinutes(5));

        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.State, "tcic.stolen-vehicle", "STOLEN IN TEXAS"));

        var answers = await Send(new GetLookupQuery(held.Id));
        Assert.Equal([LookupReading.NoRecord, LookupReading.Record], answers.Sources[0].Answers.Select(a => a.Reading));
        var late = Assert.Single(answers.Sources[1].Answers);
        Assert.True(late.ArrivedLate);
        Assert.Equal(LookupSourceState.Answered, answers.Sources[1].State);
        // The hold runs from the late answer, so it is not gone as it comes.
        Assert.Equal(Now.AddMinutes(15), answers.HeldUntilUtc);
        Assert.Equal(LookupSourceState.Answered, (await RowAsync(held.Id)).Sources.Single(s => s.SourceKey == ScriptedSwitch.State).State);
    }

    [Fact]
    public async Task Text_nobody_could_read_and_a_file_on_no_list_are_protected_and_shown_whole()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held,
            new LookupAnswer(ScriptedSwitch.National, ["ncic.vehicle"], LookupReading.Unreadable, "GARBLED %%", []),
            new LookupAnswer(ScriptedSwitch.National, ["ncic.something-new"], LookupReading.Record, "NEW FILE", []),
            new LookupAnswer(ScriptedSwitch.National, [null], LookupReading.NoRecord, "NO RECORD", []),
            ScriptedSwitch.Hit(ScriptedSwitch.Records, "tx.vehicle-registration", "REGISTERED TO"),
            ScriptedSwitch.Hit(ScriptedSwitch.State, "tcic.stolen-vehicle", "STOLEN"),
            new LookupAnswer("a-new-source", ["ncic.vehicle"], LookupReading.Record, "FROM ELSEWHERE", []));

        var answers = await Send(new GetLookupQuery(held.Id));

        Assert.Equal([LookupAnswerClass.Protected, LookupAnswerClass.Protected, LookupAnswerClass.Protected], answers.Sources[0].Answers.Select(a => a.Class));
        Assert.Equal((LookupReading.Unreadable, "GARBLED %%"), (answers.Sources[0].Answers[0].Reading, answers.Sources[0].Answers[0].Text));
        Assert.Empty(answers.Sources[0].Answers[1].Files);
        Assert.Equal(LookupAnswerClass.MotorVehicle, answers.Sources.Single(s => s.Key == ScriptedSwitch.Records).Answers.Single().Class);
        var another = Assert.Single(answers.Sources, s => s.Key == "a-new-source");
        Assert.Equal(("Another source", "FROM ELSEWHERE"), (another.Name, another.Answers.Single().Text));
    }

    [Fact]
    public async Task Only_the_person_who_asked_reads_the_answers_in_the_session_and_the_agency_they_asked_in()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));

        // Another session of theirs.
        Session = "another-session";
        Sessions.Open(Session, UserA, AgencyA);
        Assert.Equal(LookupEndedException.EndedCode, (await Assert.ThrowsAsync<LookupEndedException>(() => Send(new GetLookupQuery(held.Id)))).Code);
        // Another agency of theirs.
        Session = SessionA;
        ActAs(UserA, AgencyB);
        Assert.Equal(GetLookupHandler.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetLookupQuery(held.Id)))).Message);
        // Somebody else, whatever they hold, and a lookup there is none of: the same words.
        ActInRole(RoleNames.Admin);
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(GetLookupHandler.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetLookupQuery(held.Id)))).Message);
        Assert.Equal(GetLookupHandler.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetLookupQuery(Guid.NewGuid())))).Message);
        Assert.Null((await RowAsync(held.Id)).Sources.First().ShownAtUtc);

        ActInRole(RoleNames.Officer);
        ActAs(UserA, AgencyA);
        Assert.Equal("STOLEN KZR4471", (await Send(new GetLookupQuery(held.Id))).Sources[0].Answers.Single().Text);
    }

    [Theory]
    [InlineData("the session ended")]
    [InlineData("another agency")]
    [InlineData("the role was taken away")]
    [InlineData("the operator record ended")]
    [InlineData("the host stops")]
    public async Task The_answers_go_when(string what)
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await SweepAsync();
        Assert.False(held.Dropped);

        switch (what)
        {
            case "the session ended":
                Sessions.End(SessionA);
                break;
            case "another agency":
                Sessions.Switch(SessionA, AgencyB);
                break;
            case "the role was taken away":
                Roles.Give(UserA);
                break;
            case "the operator record ended":
                ActAs(UserB, AgencyA);
                ActWith(new HashSet<string> { Permissions.LookupOperators });
                var record = Assert.Single(await Send(new GetLookupOperatorsQuery()));
                await Send(new EndLookupOperatorCommand(record.Id, record.Version));
                // At once, without waiting for the sweep.
                Assert.True(held.Dropped);
                ActAs(UserA, AgencyA);
                ActInRole(RoleNames.Officer);
                break;
            case "the host stops":
                Hold.DropAll();
                break;
        }
        await SweepAsync();

        Assert.True(held.Dropped);
        // Whatever else is refused first: nothing hands them over any more.
        Assert.Null(held.For(held.Owner, Now));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetLookupQuery(held.Id)));
    }

    [Fact]
    public async Task A_locked_session_keeps_its_answers_and_is_shown_none()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        Sessions.Lock(SessionA);
        await SweepAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetLookupQuery(held.Id)));
        Sessions.Lock(SessionA, false);
        Assert.Single((await Send(new GetLookupQuery(held.Id))).Sources[0].Answers);
    }

    [Fact]
    public async Task Nothing_is_held_past_the_agencys_minutes_and_never_past_an_hour_from_the_ask()
    {
        await SetUpAsync();
        await SetAsync(ConfigurationKeys.LookupAnswerMinutes, "30");
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        await PassAsync(held.WaitEndsAtUtc);
        await UntilAsync(() => !held.Waiting && !held.Unkept, "the wait ended");
        Assert.Equal(held.WaitEndsAtUtc.AddMinutes(30), (await Send(new GetLookupQuery(held.Id))).HeldUntilUtc);
        Time.Advance(TimeSpan.FromMinutes(20));
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.State, "tcic.stolen-vehicle"));
        Assert.Equal(held.AskedAtUtc.AddMinutes(51), (await Send(new GetLookupQuery(held.Id))).HeldUntilUtc);
        Time.Advance(TimeSpan.FromMinutes(20));
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.Records, "tx.vehicle-registration"));
        Assert.Equal(held.AskedAtUtc.AddMinutes(60), (await Send(new GetLookupQuery(held.Id))).HeldUntilUtc);

        Time.Advance(TimeSpan.FromMinutes(19));
        await Assert.ThrowsAsync<LookupEndedException>(() => Send(new GetLookupQuery(held.Id)));
        Assert.True(held.Dropped);
    }

    [Fact]
    public async Task What_comes_after_the_answers_went_is_noted_by_its_time_and_discarded_unread()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupTaken());
        Sessions.End(SessionA);
        await SweepAsync();
        Assert.True(held.Dropped);
        Time.Advance(TimeSpan.FromSeconds(20));

        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.wanted-person", "WANTED QUILLFEATHER"));

        var source = (await RowAsync(held.Id)).Sources.Single(s => s.SourceKey == ScriptedSwitch.National);
        Assert.Equal((Now, (DateTime?)null), (source.ArrivedAfterUtc!.Value, source.ShownAtUtc));
        await using var db = CreateDb();
        await ReadEveryRowAsync(db, (_, _, value) => AssertHoldsNoSecret(value));
        Assert.All(Logs.Lines, AssertHoldsNoSecret);
    }

    [Fact]
    public async Task The_log_says_when_an_answer_was_shown_and_reads_the_same_for_a_record_and_for_none()
    {
        await SetUpAsync();
        var (hit, none) = (await RunAsync(), await RunAsync());
        await HearAsync(hit, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await HearAsync(none, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        Assert.All((await RowAsync(hit.Id)).Sources, s => Assert.Null(s.ShownAtUtc));

        Time.Advance(TimeSpan.FromSeconds(2));
        await Send(new GetLookupQuery(hit.Id));
        await Send(new GetLookupQuery(none.Id));
        var shownAt = Now;
        // Looking again says nothing new.
        Time.Advance(TimeSpan.FromSeconds(2));
        await Send(new GetLookupQuery(hit.Id));

        var (first, second) = (await RowAsync(hit.Id), await RowAsync(none.Id));
        Assert.Equal(shownAt, first.Sources.Single(s => s.SourceKey == ScriptedSwitch.National).ShownAtUtc);
        Assert.Equal(Told(first), Told(second));
        var (a, b) = (Assert.Single(await ViewsAsync(hit.Id)), Assert.Single(await ViewsAsync(none.Id)));
        Assert.Equal((AuditSubjects.Lookup, "An answer to a state and national lookup was shown: vehicle.", AuditOutcomes.Succeeded), (a.RecordType, a.Message, a.Outcome));
        Assert.Equal((a.Message, a.Payload, a.Outcome, a.Severity, a.EventType), (b.Message, b.Payload, b.Outcome, b.Severity, b.EventType));

        async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> ViewsAsync(Guid id) =>
            (await AuditRowsAsync(id)).Where(r => r.EventType == GetLookupHandler.AnswerShownAction).ToList();
        static string Told(Lookup row) => string.Join(";", row.Sources.OrderBy(s => s.Position).Select(s => $"{s.SourceKey} {s.State} {s.EndedAtUtc:O} {s.ShownAtUtc:O} {s.ArrivedAfterUtc:O}"))
            + $" {row.Outcome} {row.EndedAtUtc:O} {row.Refusal} {row.Version}";
    }

    [Fact]
    public async Task An_answer_nobody_can_say_was_shown_is_not_shown()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        Saves.Fails = db => db.ChangeTracker.Entries<LookupSource>().Any(e => e.State == EntityState.Modified);
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Send(new GetLookupQuery(held.Id)));
        Saves.Fails = null;
        Assert.Null((await RowAsync(held.Id)).Sources.First().ShownAtUtc);
        Assert.Single((await Send(new GetLookupQuery(held.Id))).Sources[0].Answers);
        Assert.All(Logs.Lines, AssertHoldsNoSecret);
    }

    [Fact]
    public async Task A_read_waits_for_the_next_change_and_no_longer_than_its_time()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupTaken());
        var first = await Send(new GetLookupQuery(held.Id));
        var waiting = Send(new GetLookupQuery(held.Id, first.Version));
        await UntilAsync(() => Time.IsWaitedForAt(Now + LookupClocks.LongestRead), "the read waits");
        Assert.False(waiting.IsCompleted);
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        var second = await waiting;
        Assert.True(second.Version > first.Version);
        Assert.Single(second.Sources[0].Answers);

        var nothing = Send(new GetLookupQuery(held.Id, second.Version));
        await PassAsync(Now + LookupClocks.LongestRead);
        Assert.Equal(second.Version, (await nothing).Version);
    }

    [Fact]
    public async Task A_read_that_waited_hands_nothing_to_a_session_that_ended_meanwhile()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupTaken());
        var version = (await Send(new GetLookupQuery(held.Id))).Version;
        var waiting = Send(new GetLookupQuery(held.Id, version));
        await UntilAsync(() => Time.IsWaitedForAt(Now + LookupClocks.LongestRead), "the read waits");
        Sessions.End(SessionA);
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await Assert.ThrowsAnyAsync<Exception>(() => waiting);
        Assert.Null((await RowAsync(held.Id)).Sources.First().ShownAtUtc);
    }

    [Fact]
    public async Task A_read_that_waited_hands_nothing_to_somebody_who_may_not_ask_any_more()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupTaken());
        var version = (await Send(new GetLookupQuery(held.Id))).Version;
        var may = new HashSet<string>(RolePermissions.For(RoleNames.Officer));
        ActWith(may);
        var waiting = Send(new GetLookupQuery(held.Id, version));
        await UntilAsync(() => Time.IsWaitedForAt(Now + LookupClocks.LongestRead), "the read waits");
        // The role is changed while the session goes on, and no pass of the sweep has been.
        may.Remove(Permissions.LookupRun);
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => waiting);
        Assert.Null((await RowAsync(held.Id)).Sources.First().ShownAtUtc);
    }

    [Fact]
    public async Task No_clock_runs_before_the_hand_over_however_long_the_log_takes()
    {
        await SetUpAsync();
        var asked = Now;
        // The save that says it is about to be handed over takes longer than the switch has to take an ask, and the sweep passes meanwhile.
        Saves.Meanwhile = async db =>
        {
            if (!db.ChangeTracker.Entries<Lookup>().Any(e => e.State == EntityState.Modified))
                return;
            Saves.Meanwhile = null;
            Time.Advance(LookupClocks.Taken + TimeSpan.FromSeconds(5));
            await SweepAsync();
        };

        var held = await RunAsync();

        var row = await RowAsync(held.Id);
        Assert.Equal((LookupOutcome.Asked, asked), (row.Outcome, row.HandedOverAtUtc!.Value));
        var answers = await Send(new GetLookupQuery(held.Id));
        Assert.Equal((LookupOutcome.Asked, (string?)null, Now.AddSeconds(60)), (answers.Outcome, answers.Message, answers.WaitEndsAtUtc));
    }

    [Fact]
    public async Task A_connector_is_let_go_of_once_nothing_more_is_listened_for()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));

        await PassAsync(held.AskedAtUtc + LookupClocks.Listening);
        await UntilAsync(() => !Desk.IsCarrying(held.Id) && !held.Unkept, "the desk let go of it");

        Assert.Equal(held.Id, Assert.Single(Switch.LeftBy));
        // It stopped as it was told to, and nothing went wrong in telling it.
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("did not end well", StringComparison.Ordinal) || l.Contains("did not stop", StringComparison.Ordinal)
            || l.Contains("broke off", StringComparison.Ordinal));
        Assert.Equal(LookupOutcome.Ended, (await RowAsync(held.Id)).Outcome);
    }

    [Fact]
    public async Task A_switch_that_did_not_say_it_took_the_ask_is_told_so_and_an_answer_that_comes_all_the_same_counts()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await PassAsync(held.HandedOverAtUtc + LookupClocks.Taken);
        await UntilAsync(() => held.Facts().Outcome == LookupOutcome.NotKnownTaken && !held.Unkept, "the taking's time was up");
        Assert.Equal("We do not know whether the search was made. Treat this as no answer. Run it again or use your terminal.",
            (await Send(new GetLookupQuery(held.Id))).Message);
        Assert.Equal(LookupOutcome.NotKnownTaken, (await RowAsync(held.Id)).Outcome);
        Assert.Single(Switch.Asked);

        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"),
            ScriptedSwitch.NoRecord(ScriptedSwitch.State, "tcic.stolen-vehicle"), ScriptedSwitch.NoRecord(ScriptedSwitch.Records, "tx.vehicle-registration"));
        var answers = await Send(new GetLookupQuery(held.Id));
        Assert.Equal((LookupOutcome.Ended, null), (answers.Outcome, answers.Message));
        Assert.True(answers.Sources[0].Answers.Single().ArrivedLate);
        Assert.Equal(LookupOutcome.Ended, (await RowAsync(held.Id)).Outcome);
    }

    [Theory]
    [InlineData(LookupStateRefusal.Operator, LookupOutcome.StateRefusedOperator, "The state system refused your operator ID. See your agency's terminal coordinator (TAC).")]
    [InlineData(LookupStateRefusal.Connection, LookupOutcome.StateRefusedConnection, "The state system refused this connection. Use your terminal or ask dispatch.")]
    [InlineData(LookupStateRefusal.Request, LookupOutcome.StateRefusedRequest, "The state system refused the lookup as it was written. Nothing was searched.")]
    public async Task What_the_state_refuses_is_said_and_no_source_reads_as_asked(LookupStateRefusal what, LookupOutcome outcome, string message)
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, new LookupRefusedByState(what, "INVALID LIC KZR4471"));

        var answers = await Send(new GetLookupQuery(held.Id));

        Assert.Equal((outcome, message, false), (answers.Outcome, answers.Message, answers.Waiting));
        Assert.Equal(what == LookupStateRefusal.Request ? "INVALID LIC KZR4471" : null, answers.StateReason);
        Assert.All(answers.Sources, s => Assert.Equal(LookupSourceState.NotAsked, s.State));
        var row = await RowAsync(held.Id);
        Assert.Equal(outcome, row.Outcome);
        Assert.All(row.Sources, s => Assert.Equal(LookupSourceState.NotAsked, s.State));
        await using var db = CreateDb();
        await ReadEveryRowAsync(db, (_, _, value) => AssertHoldsNoSecret(value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connector_that_stops_early_leaves_failed_sources_and_never_no_record(bool broken)
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        Switch.Finish(held.Id, broken ? new InvalidOperationException("Broke on KZR4471 QUILLFEATHER") : null);
        await UntilAsync(() => !held.Waiting && !held.Unkept, "the lookup ended");

        var answers = await Send(new GetLookupQuery(held.Id));
        Assert.Equal([LookupSourceState.Answered, LookupSourceState.Failed, LookupSourceState.Failed], answers.Sources.Select(s => s.State));
        Assert.Equal(LookupOutcome.Ended, (await RowAsync(held.Id)).Outcome);
        Assert.All(Logs.Lines, AssertHoldsNoSecret);
        Assert.Equal(broken, Logs.Lines.Any(l => l.Contains("broke off", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task How_it_ended_that_could_not_be_logged_is_logged_at_the_next_pass()
    {
        await SetUpAsync();
        var held = await RunAsync();
        Saves.Fails = _ => true;
        Switch.Say(held.Id, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"));
        await UntilAsync(() => Logs.Lines.Any(l => l.Contains("could not be saved to its log", StringComparison.Ordinal)), "the save failed");
        Assert.True(held.Unkept);
        Saves.Fails = null;
        await SweepAsync();
        Assert.False(held.Unkept);
        Assert.Equal(LookupSourceState.Answered, (await RowAsync(held.Id)).Sources.Single(s => s.SourceKey == ScriptedSwitch.National).State);
    }

    [Fact]
    public async Task It_is_forgotten_once_nothing_more_can_come()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await FinishAsync(held);
        await SweepAsync();
        Assert.NotNull(Hold.Find(held.Id));
        Time.Advance(TimeSpan.FromMinutes(16));
        await SweepAsync();
        Assert.Null(Hold.Find(held.Id));
    }

    /// <summary>Moves the clock to <paramref name="atUtc"/> once what runs beside the test waits for that moment.</summary>
    private async Task PassAsync(DateTime atUtc)
    {
        while (Now < atUtc)
        {
            // One wait at a time: the one after it begins only once the code has gone on.
            await UntilAsync(() => Time.NextWait() <= atUtc, $"something waits for {atUtc:O} or a moment before it");
            Time.Advance(Time.NextWait()!.Value - Now);
        }
    }
}
