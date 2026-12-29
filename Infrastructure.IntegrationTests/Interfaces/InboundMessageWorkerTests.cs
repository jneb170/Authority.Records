using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The inbound worker (roadmap 1G.0 PR 2, D8 step 3, D9, D24): each stored message is taken oldest first, read by its
/// connector and given a fixed outcome; our own errors are tried again until the agency's tries run out; nothing of the
/// content reaches a log line, an outcome, a try's reason or the summary; and no engine worker saves a record.
/// </summary>
public sealed class InboundMessageWorkerTests : InterfaceMessageHarness
{
    [Fact]
    public async Task A_message_no_mapping_applies_to_is_held_with_a_summary_that_names_no_content()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;

        Assert.Equal(1, await RunWorkerAsync());

        var message = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Held, message.Outcome);
        // The loopback's message type is not mapped (PR 4): nothing in this release applies it, which is not a missing mapping.
        Assert.Equal(InterfaceHeldCause.NotApplied, message.HeldCause);
        Assert.Equal("1 item, 1 field read.", message.Summary);
        Assert.Equal(Now, message.ProcessedUtc);
        Assert.Null(message.ProcessingStartedUtc);
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((1, InterfaceAttemptResult.Held, (int?)null), (attempt.Number, attempt.Result, attempt.MappingVersion));
        AssertHoldsNothingOfTheContent(message);
        AssertNoLogLineHoldsTheContent();

        // Done once: the next pass takes nothing.
        Assert.Equal(0, await RunWorkerAsync());
    }

    [Fact]
    public async Task Content_the_connector_cannot_read_is_held_for_a_person()
    {
        var connection = await ConnectionAsync();
        Loopback.ScriptReading(connection.Id, LoopbackRead.Unreadable);
        var told = (await ReceiveAsync(connection)).MessageId;
        Time.Advance(TimeSpan.FromSeconds(1)); // So it is read second, after the scripted refusal.
        var notText = (await ReceiveBytesAsync(connection, [0xC3, 0x28, 0xFF, 0xFE])).MessageId;

        Assert.Equal(2, await RunWorkerAsync());

        var first = await MessageAsync(told);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.Unreadable), (first.Outcome, first.HeldCause));
        Assert.Equal("The loopback was told not to read it.", first.OutcomeReason);
        Assert.Equal("Not read.", first.Summary);
        var second = await MessageAsync(notText);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.Unreadable), (second.Outcome, second.HeldCause));
        Assert.Equal("The content is not UTF-8 text.", second.OutcomeReason);
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_connector_failure_is_tried_again_after_a_growing_wait_until_the_agencys_tries_run_out()
    {
        await SetAgencySettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        var connection = await ConnectionAsync();
        Loopback.ScriptReading(connection.Id, LoopbackRead.Fail, LoopbackRead.Fail, LoopbackRead.Fail);
        var id = (await ReceiveAsync(connection)).MessageId;

        Assert.Equal(0, await RunWorkerAsync());
        var waiting = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Waiting, waiting.Outcome);
        Assert.Equal(1, waiting.Attempts);
        Assert.Equal(Now + TimeSpan.FromSeconds(30), waiting.NextAttemptUtc);
        var error = Assert.Single(waiting.AttemptHistory);
        Assert.Equal((InterfaceAttemptResult.Error, InboundMessageWorker.ConnectorFailedReason), (error.Result, error.Reason));

        // Not before its wait is over.
        Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, await RunWorkerAsync());
        Assert.Equal(1, (await MessageAsync(id)).Attempts);

        Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, await RunWorkerAsync());
        Assert.Equal(Now + TimeSpan.FromSeconds(60), (await MessageAsync(id)).NextAttemptUtc);

        Time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(1, await RunWorkerAsync());
        var failed = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Failed, failed.Outcome);
        Assert.Equal(3, failed.Attempts);
        Assert.Equal([1, 2, 3], failed.AttemptHistory.OrderBy(a => a.Number).Select(a => a.Number));
        Assert.All(failed.AttemptHistory, a => Assert.Equal(InterfaceAttemptResult.Error, a.Result));
        Assert.Contains("tried 3 times", failed.OutcomeReason, StringComparison.Ordinal);

        // The connector's exception is logged by its type, never its message (which can quote what it failed to read).
        Assert.Contains(Logs.Lines, line => line.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(Logs.Lines, line => line.Contains("told to fail while reading", StringComparison.Ordinal));
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_repeat_of_earlier_content_from_a_source_with_no_identifier_is_a_duplicate()
    {
        var connection = await ConnectionAsync();
        var first = (await ReceiveAsync(connection)).MessageId;
        Time.Advance(TimeSpan.FromSeconds(1));
        var repeat = (await ReceiveAsync(connection)).MessageId;
        var other = (await ReceiveAsync(connection, "Something else")).MessageId;

        Assert.Equal(3, await RunWorkerAsync());

        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(first)).Outcome);
        var duplicate = await MessageAsync(repeat);
        Assert.Equal(InterfaceMessageOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(first, duplicate.DuplicateOfMessageId);
        Assert.Equal(InterfaceAttemptResult.Duplicate, Assert.Single(duplicate.AttemptHistory).Result);
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(other)).Outcome);
    }

    [Fact]
    public async Task The_same_content_with_an_identifier_or_on_another_connection_or_after_a_failure_is_not_a_duplicate()
    {
        await SetAgencySettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        var connection = await ConnectionAsync();
        var another = await ConnectionAsync();

        // A source that numbers its messages says itself what is a repeat (D8): two numbers are two messages.
        var numbered = (await ReceiveAsync(connection, sourceId: "CAD-1")).MessageId;
        var renumbered = (await ReceiveAsync(connection, sourceId: "CAD-2")).MessageId;
        var elsewhere = (await ReceiveAsync(another)).MessageId;
        Assert.Equal(3, await RunWorkerAsync());
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(numbered)).Outcome);
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(renumbered)).Outcome);
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(elsewhere)).Outcome);

        // A repeat of a message that failed gets its own chance.
        var third = await ConnectionAsync();
        Loopback.ScriptReading(third.Id, LoopbackRead.Fail, LoopbackRead.Fail, LoopbackRead.Fail);
        var failed = (await ReceiveAsync(third)).MessageId;
        foreach (var wait in new[] { 0, 30, 60 })
        {
            Time.Advance(TimeSpan.FromSeconds(wait));
            await RunWorkerAsync();
        }
        Assert.Equal(InterfaceMessageOutcome.Failed, (await MessageAsync(failed)).Outcome);
        Time.Advance(TimeSpan.FromSeconds(1));
        var resent = (await ReceiveAsync(third)).MessageId;
        Assert.Equal(1, await RunWorkerAsync());
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(resent)).Outcome);
    }

    [Fact]
    public async Task A_paused_connections_messages_wait_and_a_retired_ones_are_held()
    {
        var paused = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var waiting = (await ReceiveAsync(paused)).MessageId;
        paused = await ChangeAsync(paused, c => c.Pause(UserA, Now));
        var retired = await ConnectionAsync();
        var orphan = (await ReceiveAsync(retired)).MessageId;
        await ChangeAsync(retired, c => c.Retire(UserA, Now));

        Assert.Equal(1, await RunWorkerAsync());

        var stillWaiting = await MessageAsync(waiting);
        Assert.Equal(InterfaceMessageOutcome.Waiting, stillWaiting.Outcome);
        Assert.Equal(0, stillWaiting.Attempts);
        var held = await MessageAsync(orphan);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.ConnectionRetired), (held.Outcome, held.HeldCause));

        await ChangeAsync(paused, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false,
            UserA, DateOnly.FromDateTime(Now), Now)));
        Assert.Equal(1, await RunWorkerAsync());
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(waiting)).Outcome);
    }

    [Fact]
    public async Task A_paused_connections_waiting_messages_never_crowd_out_the_others()
    {
        var paused = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var older = new List<Guid>();
        for (var i = 0; i < 3; i++)
            older.Add((await ReceiveAsync(paused, $"Older {i}")).MessageId);
        await ChangeAsync(paused, c => c.Pause(UserA, Now));
        Time.Advance(TimeSpan.FromSeconds(1));
        var other = (await ReceiveAsync(await ConnectionAsync(agencyId: AgencyB), "Newer")).MessageId;

        // A batch of one, and the paused connection's three are older: the other agency's message is still taken.
        Assert.Equal(1, await RunWorkerAsync(new InboundMessageWorkerOptions { BatchSize = 1 }));

        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(other)).Outcome);
        foreach (var id in older)
        {
            var message = await MessageAsync(id);
            Assert.Equal((InterfaceMessageOutcome.Waiting, 0), (message.Outcome, message.Attempts));
        }
    }

    [Fact]
    public async Task A_repeat_of_a_message_still_being_tried_waits_for_it_and_gets_its_own_chance_if_that_one_fails()
    {
        await SetAgencySettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        var connection = await ConnectionAsync();
        Loopback.ScriptReading(connection.Id, LoopbackRead.Fail, LoopbackRead.Fail, LoopbackRead.Fail);
        var first = (await ReceiveAsync(connection)).MessageId;
        Time.Advance(TimeSpan.FromSeconds(1));
        var repeat = (await ReceiveAsync(connection)).MessageId;

        // The first fails its try and waits; the repeat waits for it, without a try of its own.
        Assert.Equal(0, await RunWorkerAsync());
        var waiting = await MessageAsync(repeat);
        Assert.Equal((InterfaceMessageOutcome.Waiting, 0), (waiting.Outcome, waiting.Attempts));
        Assert.Empty(waiting.AttemptHistory);
        Assert.Equal(Now + InterfaceMessage.FirstWait, waiting.NextAttemptUtc);

        foreach (var wait in new[] { 30, 60 })
        {
            Time.Advance(TimeSpan.FromSeconds(wait));
            await RunWorkerAsync();
        }
        Assert.Equal(InterfaceMessageOutcome.Failed, (await MessageAsync(first)).Outcome);

        // The first failed: the repeat is read on its own (the loopback's script is spent, so it reads).
        Time.Advance(TimeSpan.FromSeconds(30));
        await RunWorkerAsync();
        var own = await MessageAsync(repeat);
        Assert.Equal(InterfaceMessageOutcome.Held, own.Outcome);
        Assert.Null(own.DuplicateOfMessageId);
        Assert.Equal(1, own.Attempts);
    }

    [Fact]
    public async Task A_host_that_stops_mid_try_gives_the_claim_back_and_the_try_runs_in_the_engines_scope_in_system_mode()
    {
        var connection = await ConnectionAsync(connectorKey: StallingReader.Key);
        var id = (await ReceiveAsync(connection)).MessageId;
        using var stop = new CancellationTokenSource();

        var run = AsTheHost(() => Worker().RunOnceAsync(stop.Token));
        await Stalling.Reading.Task.WaitAsync(TimeSpan.FromMinutes(1));

        Assert.True(Stalling.ReadInEngineScope);
        Assert.True(Stalling.ReadInSystemMode);
        var claimed = await MessageAsync(id);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal(Now, claimed.ProcessingStartedUtc);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromMinutes(1)));

        var back = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Waiting, back.Outcome);
        Assert.Equal(0, back.Attempts);
        Assert.Null(back.ProcessingStartedUtc);
        Assert.Empty(back.AttemptHistory);
    }

    [Fact]
    public async Task A_message_whose_content_is_gone_is_held()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;
        await using (var db = CreateDb())
            await db.InterfaceMessageContents.Where(c => c.MessageId == id).ExecuteDeleteAsync();

        Assert.Equal(1, await RunWorkerAsync());

        var message = await MessageAsync(id);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.ContentGone), (message.Outcome, message.HeldCause));
    }

    [Fact]
    public async Task Content_whose_key_cannot_be_read_is_tried_again_and_the_log_names_only_the_key()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;
        var keyId = FieldKeys.StoredKeys().Single(k => k.Purpose == "field").Id;

        FieldKeys.LoseDataProtectionKeys();
        Assert.Equal(0, await RunWorkerAsync());

        var message = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((InterfaceAttemptResult.Error, InboundMessageWorker.ContentNotOpenedReason), (attempt.Result, attempt.Reason));
        // An error, not critical: the key may come back (the runbook's row for the ring's lost keys).
        Assert.Contains(Logs.Lines, line => line.StartsWith($"[{LogLevel.Error}] ", StringComparison.Ordinal)
                                            && line.Contains(nameof(FieldProtectionFailure.KeyUnreadable), StringComparison.Ordinal)
                                            && line.Contains(keyId.ToString(), StringComparison.Ordinal));
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task Content_changed_or_moved_in_the_database_fails_at_once_and_says_so()
    {
        var connection = await ConnectionAsync();
        var changed = (await ReceiveAsync(connection, "First")).MessageId;
        var moved = (await ReceiveAsync(connection, "Second")).MessageId;
        var stored = (await StoredContentAsync(changed))!;
        var flipped = stored.ToArray();
        flipped[^1] ^= 0x01;
        await using (var db = CreateDb())
        {
            await db.InterfaceMessageContents.Where(c => c.MessageId == changed).ExecuteUpdateAsync(set => set.SetProperty(c => c.Protected, flipped));
            // The first message's content, as it was, put in the second's row.
            await db.InterfaceMessageContents.Where(c => c.MessageId == moved).ExecuteUpdateAsync(set => set.SetProperty(c => c.Protected, stored));
        }

        Assert.Equal(2, await RunWorkerAsync());

        foreach (var id in new[] { changed, moved })
        {
            var message = await MessageAsync(id);
            Assert.Equal(InterfaceMessageOutcome.Failed, message.Outcome);
            Assert.Equal(1, message.Attempts);
            Assert.Equal(InboundMessageWorker.ContentNotAuthenticReason, message.OutcomeReason);
            Assert.Equal((InterfaceAttemptResult.Error, InboundMessageWorker.ContentNotAuthenticReason),
                (Assert.Single(message.AttemptHistory).Result, message.AttemptHistory.Single().Reason));
        }
        // Critical: the runbook treats it as a suspected security incident.
        Assert.Equal(2, Logs.Lines.Count(line => line.StartsWith($"[{LogLevel.Critical}] ", StringComparison.Ordinal)
                                                 && line.Contains(nameof(FieldProtectionFailure.NotAuthentic), StringComparison.Ordinal)));
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task Content_in_a_format_a_later_version_stored_is_tried_again_not_failed()
    {
        // After a rollback, this server meets a value a later version wrote: not a forgery, and it may open once that version is back.
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection, "First")).MessageId;
        var stored = (await StoredContentAsync(id))!.ToArray();
        stored[0] = Shared.Infrastructure.Security.FieldProtector.FormatV1 + 1;
        await using (var db = CreateDb())
            await db.InterfaceMessageContents.Where(c => c.MessageId == id).ExecuteUpdateAsync(set => set.SetProperty(c => c.Protected, stored));

        Assert.Equal(0, await RunWorkerAsync());

        var message = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        Assert.Equal((InterfaceAttemptResult.Error, InboundMessageWorker.ContentFormatUnknownReason),
            (Assert.Single(message.AttemptHistory).Result, message.AttemptHistory.Single().Reason));
        Assert.DoesNotContain(Logs.Lines, line => line.StartsWith($"[{LogLevel.Critical}] ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Content_naming_a_key_the_ring_does_not_have_is_tried_again()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;
        var renamed = (await StoredContentAsync(id))!.ToArray();
        Guid.NewGuid().TryWriteBytes(renamed.AsSpan(1, 16));
        await using (var db = CreateDb())
            await db.InterfaceMessageContents.Where(c => c.MessageId == id).ExecuteUpdateAsync(set => set.SetProperty(c => c.Protected, renamed));

        Assert.Equal(0, await RunWorkerAsync());

        var message = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        Assert.Equal(InboundMessageWorker.ContentKeyUnknownReason, Assert.Single(message.AttemptHistory).Reason);
    }

    [Fact]
    public async Task A_claim_left_by_a_try_that_never_ended_is_taken_once_it_runs_out_and_counts_as_a_try()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection)).MessageId;
        await using (var db = CreateDb())
        {
            var message = await db.InterfaceMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == id);
            Assert.True(message.Claim(Now, 10)); // A worker that claimed it and stopped.
            await db.SaveChangesAsync();
        }

        Time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(0, await RunWorkerAsync());
        Assert.Equal(1, (await MessageAsync(id)).Attempts);

        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await RunWorkerAsync());

        var done = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Held, done.Outcome);
        Assert.Equal(2, done.Attempts);
        Assert.Equal([InterfaceAttemptResult.Abandoned, InterfaceAttemptResult.Held],
            done.AttemptHistory.OrderBy(a => a.Number).Select(a => a.Result));
    }

    [Fact]
    public async Task The_oldest_message_received_is_taken_first_whatever_its_agency()
    {
        var ours = await ConnectionAsync();
        var theirs = await ConnectionAsync(agencyId: AgencyB);
        var oldest = (await ReceiveAsync(theirs, "First")).MessageId;
        Time.Advance(TimeSpan.FromSeconds(1));
        var newer = (await ReceiveAsync(ours, "Second")).MessageId;

        Assert.Equal(1, await RunWorkerAsync(new InboundMessageWorkerOptions { BatchSize = 1 }));

        var first = await MessageAsync(oldest);
        Assert.Equal(InterfaceMessageOutcome.Held, first.Outcome);
        Assert.Equal(AgencyB, first.AgencyId);
        Assert.Equal(InterfaceMessageOutcome.Waiting, (await MessageAsync(newer)).Outcome);
        Assert.Equal(1, await RunWorkerAsync(new InboundMessageWorkerOptions { BatchSize = 1 }));
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(newer)).Outcome);
    }

    [Fact]
    public async Task No_engine_work_saves_an_incident_or_a_part_of_one()
    {
        var incidentId = await CreateIncidentAsync();

        // Inside the engine's scope, a new incident, a change to one, and a row that names one are each refused.
        using (InterfaceEngineWork.Begin())
        {
            var made = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => CreateIncidentAsync());
            Assert.Contains("D24", made.Message, StringComparison.Ordinal);

            await using var db = CreateDb();
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).State = EntityState.Modified;
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains(nameof(Incident), refused.Message, StringComparison.Ordinal);
        }

        // Outside it, the same work saves.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Incidents.CountAsync());
        await CreateIncidentAsync();
    }

    [Fact]
    public async Task No_engine_work_saves_a_row_that_names_a_record_by_a_plain_id()
    {
        // A citation's charge names its citation by a column, with no foreign key; a restriction names any record.
        using (InterfaceEngineWork.Begin())
        {
            await using var db = CreateDb();
            db.Add(new CitationChargeLink(JurisdictionId, Guid.NewGuid(), Guid.NewGuid(), UserA));
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains(nameof(CitationChargeLink), refused.Message, StringComparison.Ordinal);
        }
        await using (var db = CreateDb())
            Assert.Equal(0, await db.Set<CitationChargeLink>().IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public void The_guard_covers_every_row_that_is_part_of_a_record_in_the_whole_model()
    {
        using var db = CreateDb();
        var types = db.Model.GetEntityTypes().ToList();

        // Worked out here apart from the guard: the five records and the tables the court-order catalog makes part of them,
        // every row naming a record by a column or an owner, then every row whose foreign key or owner leads to one. A column
        // names a record by its ending, not by the guard's list, so a new one (a "SourceIncidentId") fails here until the
        // guard's list holds it or the row is said not to be record content.
        string[] records = ["Incidents", "Arrests", "Citations", "FieldContacts", "Cases"];
        var partOf = CourtOrderStoreCatalog.All
            .Where(s => (s.Class is CourtOrderStoreClass.Subject or CourtOrderStoreClass.PartOf) && records.Contains(s.BelongsTo ?? s.Table))
            .Select(s => s.Table)
            .ToHashSet(StringComparer.Ordinal);
        var covered = types.Where(t =>
                partOf.Contains(t.GetTableName() ?? string.Empty)
                || t.GetProperties().Any(p => p.ClrType == typeof(Guid) || p.ClrType == typeof(Guid?)
                                              ? p.Name.EndsWith("IncidentId", StringComparison.Ordinal) || p.Name.EndsWith("ArrestId", StringComparison.Ordinal)
                                                || p.Name.EndsWith("CitationId", StringComparison.Ordinal) || p.Name.EndsWith("CaseId", StringComparison.Ordinal)
                                                || p.Name.EndsWith("FieldContactId", StringComparison.Ordinal)
                                                || p.Name == "RecordId"
                                              : false)
                || (t.FindProperty("OwnerType") is not null && t.FindProperty("OwnerId") is not null))
            .ToHashSet();
        bool grew;
        do
        {
            var next = types.Where(t => !covered.Contains(t)
                                        && (t.GetForeignKeys().Any(fk => covered.Contains(fk.PrincipalEntityType))
                                            || (t.FindOwnership() is { } owner && covered.Contains(owner.PrincipalEntityType))))
                .ToList();
            covered.UnionWith(next);
            grew = next.Count > 0;
        }
        while (grew);

        // Said not to be record content, each with its reason on the list: which record a message was about (D36, PR 5a), what a
        // message proposes for one (D14, PR 5b), and that one left or was held back, with the people it named (D33, PR 12a),
        // how sending one stands (D21, PR 12b-1), what was sent of it (D32, PR 12b-2) and what the other system says of it (D24, PR 13b).
        // And what the engine decided about a suggestion (A9, automatic acceptance PR 23): it names the suggestion and holds no value.
        Assert.Equal(
            new HashSet<Type> { typeof(InterfaceMessageRecord), typeof(InterfaceSuggestion), typeof(InterfaceLedgerEntry), typeof(InterfaceLedgerPerson), typeof(InterfaceSendState), typeof(InterfaceSentContent), typeof(InterfaceOutsideReference), typeof(InterfaceAcceptanceDecision) },
            InterfaceEngineSaveGuard.NotRecordContent);
        covered.RemoveWhere(t => InterfaceEngineSaveGuard.NotRecordContent.Contains(t.ClrType));
        Assert.All(covered, t => Assert.True(InterfaceEngineSaveGuard.IsRecordContent(t), $"{t.ClrType.Name} is part of a record and not refused."));
        // The ones an earlier version of the guard let through, by name.
        foreach (var type in new[]
                 {
                     typeof(CitationChargeLink), typeof(CaseFilingPacket), typeof(CaseFilingExport), typeof(RecordRestriction),
                     typeof(RestrictedRecord), typeof(RecordAccessGrant), typeof(VictimPseudonym), typeof(IncidentArrestLink),
                     typeof(IncidentCitationLink), typeof(CallIncidentLink), typeof(InterfaceRecordSource),
                 })
            Assert.True(InterfaceEngineSaveGuard.IsRecordContent(db.Model.FindEntityType(type)!), type.Name);
        foreach (var record in InterfaceEngineSaveGuard.Records)
            Assert.True(InterfaceEngineSaveGuard.IsRecordContent(db.Model.FindEntityType(record)!), record.Name);

        // The engine's own rows are not, every one of them but what a person's save writes: the link from a report to its call (D12,
        // D17) and where the report came from (D15).
        var engineRows = types.Where(t => t.ClrType.Namespace == typeof(InterfaceMessage).Namespace
                                          && t.ClrType != typeof(CallIncidentLink) && t.ClrType != typeof(InterfaceRecordSource)).ToList();
        Assert.Contains(engineRows, t => t.ClrType == typeof(CallForService));
        Assert.Contains(engineRows, t => t.ClrType == typeof(InterfaceMessageContent));
        Assert.Contains(engineRows, t => t.ClrType == typeof(InterfaceConnection));
        Assert.Contains(engineRows, t => t.ClrType == typeof(InterfaceSuggestion));
        Assert.All(engineRows, t => Assert.False(InterfaceEngineSaveGuard.IsRecordContent(t), t.ClrType.Name));
    }

    private async Task SetAgencySettingAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    private static void AssertHoldsNothingOfTheContent(InterfaceMessage message)
    {
        foreach (var text in new[] { message.OutcomeReason, message.Summary }.Concat(message.AttemptHistory.Select(a => a.Reason)))
            AssertHoldsNothingOfTheContent(text);
    }
}
