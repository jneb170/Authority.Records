using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Lookups;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>Asking (roadmap 1G.1 PR 18a, D5 to D11, D17, D26, D33): who may, what is logged before anything leaves, and what is refused before it does.</summary>
public sealed class RunLookupTests : LookupHarness
{
    [Fact]
    public async Task No_ask_leaves_before_its_row_and_its_audit_row_are_committed()
    {
        await SetUpAsync();
        Lookup? row = null;
        List<AuditLogReadModel> audit = [];
        Switch.OnAsked = async ask =>
        {
            row = await RowAsync(ask.LookupId);
            audit = await AuditRowsAsync(ask.LookupId);
        };

        await RunAsync();

        Assert.NotNull(row);
        Assert.Equal((LookupOutcome.Asked, Now), (row.Outcome, row.HandedOverAtUtc!.Value));
        Assert.Equal((ScriptedSwitch.ConnectorKey, Ori, "TX-A100", DeviceName), (row.ConnectorKey, row.Ori, row.StateUserId, row.DeviceName));
        Assert.Equal((UserA, AgencyA, LookupKind.Vehicle, 1), (row.AskedByUserId, row.AgencyId, row.Kind, row.KindVersion));
        var asked = Assert.Single(audit, a => a.EventType == "LookupAsked");
        Assert.Equal((AuditSubjects.Lookup, "State and national lookup asked: vehicle.", UserA), (asked.RecordType, asked.Message, asked.UserId!.Value));
    }

    [Fact]
    public async Task What_is_asked_goes_to_the_switch_in_its_normal_form_and_stands_nowhere_in_the_clear()
    {
        await SetUpAsync();

        var held = await RunAsync(Ask(LookupKind.Person, Person(), reason: "Quillfeather stopped on Main, KZR4471"));
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.wanted-person", "WANTED QUILLFEATHER 1990-04-12", ("OLN", "41235678")));

        var ask = Assert.Single(Switch.Asked);
        Assert.Equal(("QUILLFEATHER", "MARISOL", new DateOnly(1990, 4, 12)), (ask.Asked.LastName, ask.Asked.FirstName, ask.Asked.DateOfBirth!.Value));
        Assert.Equal((Ori, "TX-A100", LookupAccessLevel.InquiryOnly, DeviceName), (ask.Ori, ask.StateUserId, ask.AccessLevel, ask.DeviceName));
        await using (var db = CreateDb())
            await ReadEveryRowAsync(db, (_, _, value) => AssertHoldsNoSecret(value));
        Assert.All(Logs.Lines, AssertHoldsNoSecret);
        AssertHoldsNoSecret(ask.ToString());
        AssertHoldsNoSecret(held.ToString());
        AssertHoldsNoSecret(held.For(held.Owner, Now)!.ToString());

        // And opens with its own row's key alone.
        var row = await RowAsync(held.Id);
        var protector = Provider.GetRequiredService<IFieldProtector>();
        var text = LookupAskedText.From(await protector.RevealAsync(row.Asked!, Lookup.ProtectionContext(row.Id)));
        Assert.Equal(("QUILLFEATHER", "Quillfeather stopped on Main, KZR4471"), (text.Fields.LastName, text.Reason));
        await Assert.ThrowsAnyAsync<Exception>(() => protector.RevealAsync(row.Asked!, Lookup.ProtectionContext(Guid.NewGuid())));
        // A name with a birth date is found by its token.
        Assert.Single(row.Tokens);
    }

    [Theory]
    [InlineData("the lookup")]
    [InlineData("the hand-over")]
    public async Task Nothing_leaves_when_either_save_fails(string which)
    {
        await SetUpAsync();
        Saves.Fails = db => db.ChangeTracker.Entries<Lookup>().Any(e => which == "the lookup"
            ? e.State == EntityState.Added
            : e.State == EntityState.Modified && e.Entity.HandedOverAtUtc is not null);

        var command = Ask();
        var refused = await Assert.ThrowsAsync<LookupNotLoggedException>(() => Send(command));

        Assert.StartsWith("Not sent: the lookup could not be logged.", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Switch.Asked);
        Assert.Null(Hold.Find(command.Id));
        Assert.All(Logs.Lines, AssertHoldsNoSecret);

        Saves.Fails = null;
        await using var db = CreateDb();
        if (which == "the lookup")
        {
            Assert.False(await db.Lookups.AnyAsync());
            // The id is free: the same form can be sent again.
            await RunAsync(command);
            return;
        }
        // The same form sent again is told the same, and never that its lookup is under way: nothing was sent, and nothing of that id will be.
        await Assert.ThrowsAsync<LookupNotLoggedException>(() => Send(command));
        // The row that was left says so once the sweep has been: it was never sent.
        Time.Advance(TimeSpan.FromMinutes(3));
        await SweepAsync();
        await Assert.ThrowsAsync<LookupNotLoggedException>(() => Send(command));
        Assert.Empty(Switch.Asked);
        var row = await RowAsync(command.Id);
        Assert.Equal(LookupOutcome.NotLogged, row.Outcome);
        Assert.All(row.Sources, s => Assert.Equal(LookupSourceState.NotAsked, s.State));
    }

    [Fact]
    public async Task A_connection_that_stops_being_live_between_the_two_saves_is_sent_nothing()
    {
        var connection = await SetUpAsync();
        var command = Ask();
        // As the row is saved, somebody pauses it.
        Saves.Fails = db =>
        {
            if (!db.ChangeTracker.Entries<Lookup>().Any(e => e.State == EntityState.Added))
                return false;
            db.Database.ExecuteSqlRaw("UPDATE InterfaceConnections SET Status = 'Paused' WHERE AgencyId = {0}", AgencyA);
            return false;
        };

        var refused = await Assert.ThrowsAsync<LookupRefusedException>(() => Send(command));

        Assert.Equal(LookupRefusedException.SwitchDownCode, refused.Code);
        Assert.Empty(Switch.Asked);
        var row = await RowAsync(command.Id);
        Assert.Equal((LookupOutcome.NotConnected, LookupRefusal.NotConnected, (DateTime?)null), (row.Outcome, row.Refusal, row.HandedOverAtUtc));
        Assert.Equal(connection.Id, row.ConnectionId);
    }

    [Fact]
    public async Task Who_is_no_operator_or_whose_dates_passed_is_refused_in_words_and_logged_without_what_was_asked()
    {
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        await ConnectAsync();
        await RefusedAsync(LookupRefusal.NotAnOperator, LookupRefusedException.NotAnOperatorCode, "You are not recorded as an operator of the state system.");

        var id = await OperatorAsync(UserA, "TX-A100", certifiedThrough: new DateOnly(2026, 12, 20));
        await RefusedAsync(LookupRefusal.CertificationExpired, LookupRefusedException.CertificationExpiredCode, "Your certification date passed on December 20, 2026.");

        await ChangeOperatorAsync(id, new DateOnly(2026, 12, 21), trained: new DateOnly(2025, 12, 20));
        await RefusedAsync(LookupRefusal.TrainingExpired, LookupRefusedException.TrainingExpiredCode,
            "Your year of security awareness training ran out on December 20, 2026.");

        // The last day of each still counts.
        await ChangeOperatorAsync(id, new DateOnly(2026, 12, 21), trained: new DateOnly(2025, 12, 21));
        await RunAsync();
    }

    [Fact]
    public async Task An_operators_record_that_ended_or_is_another_agencys_is_none_here()
    {
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        await ConnectAsync();
        await OperatorAsync(UserA, "TX-A100", AgencyB);
        await RefusedAsync(LookupRefusal.NotAnOperator, LookupRefusedException.NotAnOperatorCode, "You are not recorded as an operator of the state system.");

        var ended = await OperatorAsync(UserA, "TX-A100");
        await using (var db = CreateDb())
        {
            (await db.LookupOperators.SingleAsync(o => o.Id == ended)).End(UserB, Now);
            await db.SaveChangesAsync();
        }
        await RefusedAsync(LookupRefusal.NotAnOperator, LookupRefusedException.NotAnOperatorCode, "You are not recorded as an operator of the state system.");

        // Recorded anew, beside the one that ended.
        await OperatorAsync(UserA, "TX-A101");
        await RunAsync();
        Assert.Equal("TX-A101", Assert.Single(Switch.Asked).StateUserId);
    }

    [Fact]
    public async Task Without_an_ORI_of_its_own_or_a_live_connection_the_agency_asks_nothing()
    {
        await OperatorAsync(UserA, "TX-A100");
        await RefusedAsync(LookupRefusal.NoOri, LookupRefusedException.NoOriCode, "The agency's ORI is not set");
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        await RefusedAsync(LookupRefusal.NotConnected, LookupRefusedException.SwitchDownCode, LookupRefusedException.NotConnected);

        var connection = await ConnectAsync();
        await using (var db = CreateDb())
        {
            (await db.InterfaceConnections.SingleAsync(c => c.Id == connection.Id)).Pause(UserB, Now);
            await db.SaveChangesAsync();
        }
        await RefusedAsync(LookupRefusal.NotConnected, LookupRefusedException.SwitchDownCode, LookupRefusedException.NotConnected);
        Assert.Empty(Switch.Asked);
    }

    [Fact]
    public async Task The_example_ORI_that_the_setting_shows_is_no_ORI()
    {
        await OperatorAsync(UserA, "TX-A100");
        await ConnectAsync();
        await SetAsync(ConfigurationKeys.AgencyOri, "TX0000000");
        await RefusedAsync(LookupRefusal.NoOri, LookupRefusedException.NoOriCode, "The agency's ORI is not set");
    }

    [Fact]
    public async Task Past_the_agencys_hourly_limit_a_person_waits_and_a_colleague_does_not()
    {
        await OperatorAsync(UserA, "TX-A100");
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        await SetAsync(ConfigurationKeys.LookupsPerHour, "10");
        // One that was refused was not run, and takes none of the hour's.
        for (var i = 0; i < 3; i++)
            await RefusedAsync(LookupRefusal.NotConnected, LookupRefusedException.SwitchDownCode, LookupRefusedException.NotConnected);
        await ConnectAsync();
        for (var i = 0; i < 10; i++)
            await FinishAsync(await RunAsync());

        await RefusedAsync(LookupRefusal.HourlyLimit, LookupRefusedException.LimitCode, "You have run 10 lookups in the last hour");

        await OperatorAsync(UserB, "TX-B200");
        ActAsUser(UserB);
        await FinishAsync(await RunAsync());
        // An hour on, the first ones no longer count.
        ActAsUser(UserA);
        Time.Advance(TimeSpan.FromMinutes(61));
        await RunAsync();
    }

    [Fact]
    public async Task The_eleventh_lookup_under_way_in_an_agency_waits_until_one_ends()
    {
        await SetUpAsync();
        var first = await RunAsync();
        for (var i = 1; i < LookupHold.AtOncePerAgency; i++)
            await RunAsync();

        await RefusedAsync(LookupRefusal.AgencyBusy, LookupRefusedException.LimitCode, "Your agency has 10 lookups under way.");
        // The places are the agency's: another's lookups wait for none of them.
        await SetUpAsync(AgencyB);
        ActAs(UserA, AgencyB);
        await RunAsync();
        ActAs(UserA, AgencyA);

        await HearAsync(first, ScriptedSwitch.NoRecord(ScriptedSwitch.National, "ncic.vehicle"), ScriptedSwitch.NoRecord(ScriptedSwitch.State, "tcic.stolen-vehicle"),
            ScriptedSwitch.NoRecord(ScriptedSwitch.Records, "tx.vehicle-registration"));
        await RunAsync();
    }

    [Fact]
    public async Task The_same_id_again_asks_nothing_twice_and_somebody_elses_is_no_id()
    {
        await SetUpAsync();
        var command = Ask();
        await RunAsync(command);

        var again = await Send(command);

        Assert.Equal((command.Id, 60), (again.Id, again.WaitSeconds));
        Assert.Single(Switch.Asked);
        await OperatorAsync(UserB, "TX-B200");
        ActAsUser(UserB);
        var malformed = await Assert.ThrowsAsync<ValidationException>(() => Send(command with { Id = Guid.Empty }));
        var another = await Assert.ThrowsAsync<ValidationException>(() => Send(command));
        Assert.Equal(malformed.Errors.Single().ErrorMessage, another.Errors.Single().ErrorMessage);
        Assert.Equal(malformed.Errors.Single().PropertyName, another.Errors.Single().PropertyName);
        // The switch still hears of it only once, and the agency's own rows are one.
        Assert.Single(Switch.Asked);
        // Nor is it one's own in another agency of one's own.
        await SetUpAsync(AgencyB);
        ActAs(UserA, AgencyB);
        Session = SessionA;
        another = await Assert.ThrowsAsync<ValidationException>(() => Send(command));
        Assert.Equal(malformed.Errors.Single().ErrorMessage, another.Errors.Single().ErrorMessage);
        // An id that a refusal used is refused again.
        ActAsUser(UserC);
        var refused = Ask();
        await Assert.ThrowsAsync<LookupRefusedException>(() => Send(refused));
        Assert.Equal(LookupRefusedException.NotAnOperatorCode, (await Assert.ThrowsAsync<LookupRefusedException>(() => Send(refused))).Code);
    }

    [Fact]
    public async Task The_same_press_twice_at_once_is_one_ask()
    {
        await SetUpAsync();
        var command = Ask();

        // The second arrives while the first has its place and no row yet: the moment only the hold can tell them apart. (Never both at will: the tests share one connection.)
        RunLookupResult? second = null;
        Saves.Meanwhile = async db =>
        {
            if (!db.ChangeTracker.Entries<Lookup>().Any(e => e.State == EntityState.Added))
                return;
            Saves.Meanwhile = null;
            Task<RunLookupResult> other;
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() => Send(command));
            second = await other;
        };
        var first = await Send(command);

        Assert.Equal((command.Id, command.Id), (first.Id, second!.Id));
        await UntilAsync(() => Switch.Asked.Count > 0, "the switch was asked");
        await using var db = CreateDb();
        Assert.Equal(1, await db.Lookups.CountAsync());
        Assert.Single(Switch.Asked);
    }

    [Fact]
    public async Task A_second_press_between_the_two_saves_is_told_the_lookup_is_under_way()
    {
        await SetUpAsync();
        var command = Ask();

        // The second arrives once the first's row is in the log and before that row says it was handed over: only the place the first holds says that it is on its way.
        RunLookupResult? second = null;
        Saves.Meanwhile = async db =>
        {
            if (!db.ChangeTracker.Entries<Lookup>().Any(e => e.State == EntityState.Modified))
                return;
            Saves.Meanwhile = null;
            Task<RunLookupResult> other;
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() => Send(command));
            second = await other;
        };
        var first = await Send(command);

        Assert.Equal((command.Id, command.Id), (first.Id, second!.Id));
        await UntilAsync(() => Switch.Asked.Count > 0, "the switch was asked");
        Assert.Single(Switch.Asked);
        Assert.NotNull((await RowAsync(command.Id)).HandedOverAtUtc);
    }

    [Fact]
    public async Task Only_a_person_in_a_session_asks()
    {
        await SetUpAsync();
        Session = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Ask()));
        Session = SessionA;
        using (SystemAccess.Begin())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Ask()));
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Except([Permissions.LookupRun])));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(Ask()));
        Assert.Empty(Switch.Asked);
        await using var db = CreateDb();
        Assert.False(await db.Lookups.AnyAsync());
    }

    [Fact]
    public async Task A_reason_is_a_record_one_may_open_or_words_unless_the_agency_asks_for_none()
    {
        await SetUpAsync();
        var none = await Assert.ThrowsAsync<ValidationException>(() => Send(Ask(reason: null)));
        Assert.Contains(none.Errors, e => e.PropertyName == nameof(RunLookupCommand.Reason));
        await Assert.ThrowsAsync<ValidationException>(() => Send(Ask(reason: "why")));

        var incident = await CreateIncidentAsync();
        var forRecord = Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = incident };
        await RunAsync(forRecord);
        var row = await RowAsync(forRecord.Id);
        Assert.Equal((AuditSubjects.Incident, incident), (row.RecordType, row.RecordId!.Value));

        var unseen = await Assert.ThrowsAsync<ValidationException>(() => Send(Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = Guid.NewGuid() }));
        Assert.Equal("Choose a record you can open.", unseen.Errors.Single().ErrorMessage);
        // Nor one there is that this person may not open: the same words, and nothing is sent or logged as asked.
        var sent = Switch.Asked.Count;
        await SealAsync(AuditSubjects.Incident, incident);
        ActAs(UserA, AgencyB);
        var elsewhere = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        foreach (var hidden in new[] { incident, elsewhere })
        {
            var command = Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = hidden };
            Assert.Equal("Choose a record you can open.", (await Assert.ThrowsAsync<ValidationException>(() => Send(command))).Errors.Single().ErrorMessage);
            Assert.Empty((await AuditRowsAsync(command.Id)).Where(r => r.EventType == "LookupAsked"));
        }
        // Nor one that a dispatcher, who may run a lookup and may read no report, happens to know the id of.
        var open = await CreateIncidentAsync();
        ActInRole(RoleNames.Dispatcher);
        Assert.Equal("Choose a record you can open.", (await Assert.ThrowsAsync<ValidationException>(
            () => Send(Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = open }))).Errors.Single().ErrorMessage);
        ActInRole(RoleNames.Officer);
        Assert.Equal(sent, Switch.Asked.Count);

        await SetAsync(ConfigurationKeys.LookupReasonRequired, "Off");
        await RunAsync(Ask(reason: null));
    }

    [Fact]
    public async Task The_colleague_it_is_run_for_is_one_of_this_agency_and_a_name_without_an_account_is_encrypted()
    {
        await SetUpAsync();
        var forColleague = Ask() with { RunForUserId = UserB };
        await RunAsync(forColleague);
        Assert.Equal(UserB, (await RowAsync(forColleague.Id)).RunForUserId);

        foreach (var nobodyHere in new[] { Guid.NewGuid(), LeftTheAgency, OfAgencyB })
            Assert.Equal(nameof(RunLookupCommand.RunForUserId),
                (await Assert.ThrowsAsync<ValidationException>(() => Send(Ask() with { RunForUserId = nobodyHere }))).Errors.Single().PropertyName);
        await Assert.ThrowsAsync<ValidationException>(() => Send(Ask() with { RunForUserId = UserB, RunForName = "Reserve officer Dale" }));

        var forName = Ask() with { RunForName = "Reserve officer Dale" };
        await RunAsync(forName);
        var row = await RowAsync(forName.Id);
        Assert.Null(row.RunForUserId);
        var text = LookupAskedText.From(await Provider.GetRequiredService<IFieldProtector>().RevealAsync(row.Asked!, Lookup.ProtectionContext(row.Id)));
        Assert.Equal("Reserve officer Dale", text.RunForName);
    }

    [Fact]
    public async Task Run_again_names_ones_own_earlier_lookup()
    {
        await SetUpAsync();
        var first = await RunAsync();
        var again = Ask() with { RunAgainOfId = first.Id };
        await RunAsync(again);
        Assert.Equal(first.Id, (await RowAsync(again.Id)).RunAgainOfId);

        await OperatorAsync(UserB, "TX-B200");
        ActAsUser(UserB);
        await Assert.ThrowsAsync<ValidationException>(() => Send(Ask() with { RunAgainOfId = first.Id }));
    }

    [Fact]
    public async Task A_demo_visitor_runs_the_days_number_and_no_more()
    {
        await SetUpAsync();
        ActAsDemoVisitor();
        // The limit is counted on the system's clock, as the demo's others are.
        await using (var db = CreateDb())
        {
            for (var i = 0; i < 30; i++)
                db.Lookups.Add(Lookup.Ask(
                    new LookupAsking(Guid.NewGuid(), JurisdictionId, AgencyA, UserA, LookupKind.Vehicle, 1, null, null, null, null, DateTime.UtcNow.AddHours(-2)),
                    new LookupSending(Guid.NewGuid(), ScriptedSwitch.ConnectorKey, Ori, "TX-A100", DeviceName), [1], [], [(ScriptedSwitch.National, "NCIC")]));
            await db.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<DemoLimitExceededException>(() => Send(Ask()));

        Assert.Contains("30 simulated lookups in 24 hours", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Switch.Asked);
    }

    [Fact]
    public async Task A_second_live_connection_to_the_states_system_is_refused()
    {
        await SetUpAsync();
        var second = InterfaceConnection.Create(JurisdictionId, AgencyA, ScriptedSwitch.ConnectorKey, "Another switch", UserB, Now, InterfaceSystemKind.StateSwitch);
        second.StartTesting([], UserB, Now);
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(second);
            await db.SaveChangesAsync();
        }
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceActivate });
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(second.Id, second.Version)));
        Assert.Equal("interface.connection.one-switch", refused.Code);
        // Past the handler's own look, the database holds it.
        await using var racing = CreateDb();
        var stored = await racing.InterfaceConnections.SingleAsync(c => c.Id == second.Id);
        stored.Activate(new InterfaceActivation(false, InterfaceDestinationKind.StateSwitch, false, false, false, UserB, DateOnly.FromDateTime(Now), Now));
        var race = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => racing.SaveChangesAsync());
        Assert.Contains("went live at the same moment", race.Message, StringComparison.Ordinal);
    }

    private void ActAsUser(Guid user)
    {
        ActAs(user, AgencyA);
        Session = SessionA[..^1] + (user == UserB ? '2' : user == UserC ? '3' : '1');
        Sessions.Open(Session, user, AgencyA);
    }

    private async Task ChangeOperatorAsync(Guid id, DateOnly certifiedThrough, DateOnly trained)
    {
        await using var db = CreateDb();
        var record = await db.LookupOperators.SingleAsync(o => o.Id == id);
        record.Change(record.Details with { CertificationEndsOn = certifiedThrough, TrainingCompletedOn = trained }, DateOnly.FromDateTime(Now), Guid.NewGuid(), Now);
        await db.SaveChangesAsync();
    }

    /// <summary>The next lookup is refused so: nothing is sent, and the log keeps who, what kind and why, and none of what was asked.</summary>
    private async Task RefusedAsync(LookupRefusal refusal, string code, string message)
    {
        var sent = Switch.Asked.Count;
        var incident = await CreateIncidentAsync();
        var command = Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = incident };
        var refused = await Assert.ThrowsAsync<LookupRefusedException>(() => Send(command));
        Assert.Equal((code, refusal), (refused.Code, refused.Refusal));
        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Equal(sent, Switch.Asked.Count);
        var row = await RowAsync(command.Id);
        Assert.Equal(refusal, row.Refusal);
        Assert.Equal(refusal == LookupRefusal.NotConnected ? LookupOutcome.NotConnected : LookupOutcome.RefusedByUs, row.Outcome);
        Assert.True(row is { Asked: null, RecordId: null, RecordType: null, HandedOverAtUtc: null, Tokens.Count: 0, Sources.Count: 0 });
        // The refusal is audited, and says nothing of what was asked or of the record.
        var audit = Assert.Single(await AuditRowsAsync(command.Id), a => a.EventType == nameof(RunLookupCommand));
        Assert.NotEqual(AuditOutcomes.Succeeded, audit.Outcome);
        AssertHoldsNoSecret(audit.Payload);
        Assert.DoesNotContain(incident.ToString("D"), audit.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(audit.Subjects, s => s.RecordId == incident);
    }
}
