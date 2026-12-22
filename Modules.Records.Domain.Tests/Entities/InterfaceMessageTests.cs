using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A message of the interface engine (roadmap 1G.0, D8, D9; <c>Documents/specs/1G.0-interface-engine.md</c>): received with
/// nothing decided, claimed for one try at a time, ending in one outcome of a fixed list; a try that fails waits and is tried
/// again until the agency's tries run out; it is a log, never soft deleted, and raises no event.
/// </summary>
public sealed class InterfaceMessageTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly Guid Uploader = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly string Digest = new('a', 64);
    private static readonly TimeSpan ClaimTimeout = TimeSpan.FromMinutes(5);

    private static InterfaceMessage Received(string? sourceId = "CAD-1", bool testMode = false) =>
        InterfaceMessage.Receive(Jurisdiction, Agency, Connection, "loopback-test-in", 1, testMode, Now, sourceId, Digest, null, Uploader);

    private static InterfaceMessage Claimed(int tries = 10)
    {
        var message = Received();
        Assert.True(message.Claim(Now, tries));
        return message;
    }

    [Fact]
    public void A_received_message_waits_with_nothing_decided_and_raises_no_event()
    {
        var message = Received(sourceId: "  CAD-1  ", testMode: true);

        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        Assert.Equal(InterfaceHeldCause.None, message.HeldCause);
        Assert.Equal(InterfaceDirection.Inbound, message.Direction);
        Assert.Equal("CAD-1", message.SourceMessageId);
        Assert.True(message.TestMode);
        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (message.Attempts, message.ProcessingStartedUtc, message.ProcessedUtc));
        Assert.Empty(message.DomainEvents);
        Assert.True(message.IsDue(Now, ClaimTimeout));
    }

    [Fact]
    public void A_source_that_gives_no_identifier_stores_none()
    {
        Assert.Null(Received(sourceId: "   ").SourceMessageId);
        Assert.Null(Received(sourceId: null).SourceMessageId);
    }

    [Theory]
    [InlineData("CAD\u00071")]
    [InlineData("line\nbreak")]
    public void A_source_identifier_with_a_control_character_is_refused(string sourceId) =>
        Assert.Equal("interface.message.source-id", Assert.Throws<DomainException>(() => Received(sourceId)).Code);

    [Fact]
    public void A_source_identifier_over_its_length_is_refused() =>
        Assert.Throws<DomainException>(() => Received(new string('7', InterfaceMessage.SourceMessageIdMaxLength + 1)));

    [Fact]
    public void A_message_is_handed_in_by_a_key_or_a_person_exactly_one()
    {
        Assert.Throws<ArgumentException>(() => InterfaceMessage.Receive(
            Jurisdiction, Agency, Connection, "loopback-test-in", 1, false, Now, null, Digest, Guid.NewGuid(), Uploader));
        Assert.Throws<ArgumentException>(() => InterfaceMessage.Receive(
            Jurisdiction, Agency, Connection, "loopback-test-in", 1, false, Now, null, Digest, null, null));
        Assert.NotNull(InterfaceMessage.Receive(
            Jurisdiction, Agency, Connection, "loopback-test-in", 1, false, Now, null, Digest, Guid.NewGuid(), null).ReceivedByKeyId);
    }

    [Fact]
    public void A_message_of_a_simulator_inside_this_server_names_neither_a_key_nor_a_person()
    {
        InterfaceMessage Simulated(Guid? key, Guid? person) => InterfaceMessage.Receive(
            Jurisdiction, Agency, Connection, "loopback-test-in", 1, false, Now, null, Digest, key, person, bySimulator: true);

        var message = Simulated(null, null);

        Assert.Null(message.ReceivedByKeyId);
        Assert.Null(message.ReceivedByUserId);
        Assert.Throws<ArgumentException>(() => Simulated(Guid.NewGuid(), null));
        Assert.Throws<ArgumentException>(() => Simulated(null, Uploader));
    }

    [Fact]
    public void A_received_message_carries_its_contents_digest() =>
        Assert.Throws<ArgumentException>(() => InterfaceMessage.Receive(
            Jurisdiction, Agency, Connection, "loopback-test-in", 1, false, Now, null, "not a digest", null, Uploader));

    [Fact]
    public void A_claim_counts_a_try_and_holds_the_message_until_it_runs_out()
    {
        var message = Claimed();

        Assert.Equal((1, Now), (message.Attempts, message.ProcessingStartedUtc));
        Assert.False(message.IsDue(Now.AddMinutes(4), ClaimTimeout));
        Assert.True(message.IsDue(Now.AddMinutes(5), ClaimTimeout));
    }

    [Fact]
    public void A_claim_left_by_a_try_that_never_ended_is_recorded_as_abandoned_and_counts()
    {
        var message = Claimed();

        Assert.True(message.Claim(Now.AddMinutes(6), tries: 10));

        Assert.Equal(2, message.Attempts);
        var abandoned = Assert.Single(message.AttemptHistory);
        Assert.Equal((1, InterfaceAttemptResult.Abandoned, Now, (DateTime?)null), (abandoned.Number, abandoned.Result, abandoned.StartedUtc, abandoned.EndedUtc));
        Assert.Equal(InterfaceMessage.AbandonedReason, abandoned.Reason);
    }

    [Fact]
    public void A_claim_given_back_at_shutdown_does_not_count()
    {
        var message = Claimed();

        message.GiveBackClaim();

        Assert.Equal((0, (DateTime?)null), (message.Attempts, message.ProcessingStartedUtc));
        Assert.True(message.IsDue(Now, ClaimTimeout));
        Assert.Empty(message.AttemptHistory);
    }

    [Fact]
    public void Held_records_the_cause_reason_summary_and_the_try()
    {
        var message = Claimed();

        message.Hold(InterfaceHeldCause.NoMapping, "Nothing applies it yet.", "1 item, 1 field read.", mappingVersion: null, Now.AddSeconds(2));

        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.NoMapping), (message.Outcome, message.HeldCause));
        Assert.Equal(("Nothing applies it yet.", "1 item, 1 field read."), (message.OutcomeReason, message.Summary));
        Assert.Equal((Now.AddSeconds(2), (DateTime?)null), (message.ProcessedUtc, message.ProcessingStartedUtc));
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((1, InterfaceAttemptResult.Held, Now, Now.AddSeconds(2)), (attempt.Number, attempt.Result, attempt.StartedUtc, attempt.EndedUtc!.Value));
        Assert.False(message.IsDue(Now.AddDays(1), ClaimTimeout));
    }

    [Fact]
    public void A_held_message_says_why()
    {
        Assert.Throws<ArgumentException>(() => Claimed().Hold(InterfaceHeldCause.None, "Why.", null, null, Now));
        Assert.Throws<ArgumentException>(() => Claimed().Hold(InterfaceHeldCause.Unreadable, " ", null, null, Now));
    }

    [Fact]
    public void A_duplicate_names_the_message_it_repeats()
    {
        var message = Claimed();
        var first = Guid.NewGuid();

        message.MarkDuplicateOf(first, Now);

        Assert.Equal((InterfaceMessageOutcome.Duplicate, first), (message.Outcome, message.DuplicateOfMessageId));
        Assert.Equal(InterfaceAttemptResult.Duplicate, Assert.Single(message.AttemptHistory).Result);
        Assert.Throws<ArgumentException>(() => Claimed().MarkDuplicateOf(Guid.Empty, Now));
    }

    [Theory]
    [InlineData(InterfaceMessageOutcome.Stored, InterfaceAttemptResult.Stored)]
    [InlineData(InterfaceMessageOutcome.Suggested, InterfaceAttemptResult.Suggested)]
    [InlineData(InterfaceMessageOutcome.Superseded, InterfaceAttemptResult.Superseded)]
    public void A_completed_message_records_the_mapping_version_its_try_used(InterfaceMessageOutcome outcome, InterfaceAttemptResult result)
    {
        var message = Claimed();

        message.Complete(outcome, "1 item.", mappingVersion: 3, Now);

        Assert.Equal(outcome, message.Outcome);
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((result, (int?)3), (attempt.Result, attempt.MappingVersion));
    }

    [Theory]
    [InlineData(InterfaceMessageOutcome.Waiting)]
    [InlineData(InterfaceMessageOutcome.Held)]
    [InlineData(InterfaceMessageOutcome.Failed)]
    [InlineData(InterfaceMessageOutcome.Duplicate)]
    public void Complete_takes_only_stored_suggested_or_superseded(InterfaceMessageOutcome outcome) =>
        Assert.Throws<ArgumentException>(() => Claimed().Complete(outcome, null, null, Now));

    [Fact]
    public void A_failed_try_waits_longer_each_time_and_the_last_allowed_try_fails_the_message()
    {
        var message = Received();
        var at = Now;
        for (var tryNumber = 1; tryNumber < 3; tryNumber++)
        {
            Assert.True(message.Claim(at, tries: 3));
            message.TryFailed("The content could not be opened.", tries: 3, at);
            Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
            Assert.Equal(at + InterfaceMessage.WaitAfter(tryNumber), message.NextAttemptUtc);
            Assert.False(message.IsDue(at, ClaimTimeout));
            at = message.NextAttemptUtc!.Value;
        }

        Assert.True(message.Claim(at, tries: 3));
        message.TryFailed("The content could not be opened.", tries: 3, at);

        Assert.Equal(InterfaceMessageOutcome.Failed, message.Outcome);
        Assert.Contains("tried 3 times", message.OutcomeReason);
        Assert.Contains("The content could not be opened.", message.OutcomeReason);
        Assert.Equal(3, message.AttemptHistory.Count(a => a.Result == InterfaceAttemptResult.Error));
        Assert.Null(message.NextAttemptUtc);
    }

    [Fact]
    public void A_message_whose_tries_ran_out_while_abandoned_fails_at_the_next_claim()
    {
        var message = Received();
        Assert.True(message.Claim(Now, tries: 1));

        Assert.False(message.Claim(Now.AddMinutes(10), tries: 1));

        Assert.Equal(InterfaceMessageOutcome.Failed, message.Outcome);
        Assert.Equal(InterfaceAttemptResult.Abandoned, Assert.Single(message.AttemptHistory).Result);
    }

    [Fact]
    public void The_wait_doubles_from_thirty_seconds_up_to_an_hour()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), InterfaceMessage.WaitAfter(1));
        Assert.Equal(TimeSpan.FromSeconds(60), InterfaceMessage.WaitAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(32), InterfaceMessage.WaitAfter(7));
        Assert.Equal(TimeSpan.FromHours(1), InterfaceMessage.WaitAfter(8));
        Assert.Equal(TimeSpan.FromHours(1), InterfaceMessage.WaitAfter(20));
    }

    [Fact]
    public void Nothing_is_decided_about_a_message_not_claimed_or_already_decided()
    {
        Assert.Throws<InvalidOperationException>(() => Received().Hold(InterfaceHeldCause.Unreadable, "Why.", null, null, Now));
        var held = Claimed();
        held.Hold(InterfaceHeldCause.Unreadable, "Why.", null, null, Now);
        Assert.Throws<InvalidOperationException>(() => held.Claim(Now, 10));
        Assert.Throws<InvalidOperationException>(() => held.TryFailed("Why.", 10, Now));
    }

    [Fact]
    public void A_long_reason_or_summary_is_shortened_to_its_column()
    {
        var message = Claimed();

        message.Hold(InterfaceHeldCause.Unreadable, new string('r', 900), new string('s', 900), null, Now);

        Assert.Equal(InterfaceMessage.ReasonMaxLength, message.OutcomeReason!.Length);
        Assert.Equal(InterfaceMessage.SummaryMaxLength, message.Summary!.Length);
    }

    [Fact]
    public void An_error_no_try_can_mend_fails_it_at_once_with_its_reason()
    {
        var message = Received();
        Assert.True(message.Claim(Now, 10));

        message.FailedForGood("Changed in the database.", Now.AddSeconds(1));

        Assert.Equal(InterfaceMessageOutcome.Failed, message.Outcome);
        Assert.Equal("Changed in the database.", message.OutcomeReason);
        Assert.Equal(Now.AddSeconds(1), message.ProcessedUtc);
        Assert.Null(message.ProcessingStartedUtc);
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((InterfaceAttemptResult.Error, "Changed in the database."), (attempt.Result, attempt.Reason));
    }

    [Fact]
    public void A_try_that_cannot_decide_yet_gives_its_claim_back_without_counting_and_waits()
    {
        var message = Received();
        Assert.True(message.Claim(Now, 3));

        message.Defer(Now.AddSeconds(30));

        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
        Assert.Equal(0, message.Attempts);
        Assert.Null(message.ProcessingStartedUtc);
        Assert.Empty(message.AttemptHistory);
        Assert.False(message.IsDue(Now.AddSeconds(29), TimeSpan.FromMinutes(5)));
        Assert.True(message.IsDue(Now.AddSeconds(30), TimeSpan.FromMinutes(5)));
        Assert.Throws<InvalidOperationException>(() => message.Defer(Now)); // Only a try under way.
    }

    [Fact]
    public void Processed_again_a_held_message_waits_with_its_full_tries_and_keeps_its_history()
    {
        var message = Claimed(tries: 2);
        message.TryFailed("The database did not answer.", 2, Now);
        Assert.True(message.Claim(Now.AddMinutes(1), tries: 2));
        message.Hold(InterfaceHeldCause.UnmatchedCode, "A code has no answer.", "1 of 2 fields filled", 3, Now.AddMinutes(1));
        Assert.True(message.CanProcessAgain);

        var person = Guid.NewGuid();
        message.ProcessAgain(person, Now.AddHours(1));

        Assert.Equal((InterfaceMessageOutcome.Waiting, InterfaceHeldCause.None, (string?)null, (DateTime?)null),
            (message.Outcome, message.HeldCause, message.OutcomeReason, message.ProcessedUtc));
        Assert.Equal((person, Now.AddHours(1)), (message.ProcessAgainByUserId, message.ProcessAgainUtc));
        Assert.Equal((2, 2, 0), (message.Attempts, message.AttemptHistory.Count, message.CountedAttempts));
        Assert.True(message.IsDue(Now.AddHours(1), ClaimTimeout));
        Assert.False(message.CanProcessAgain);

        // Its two tries are its own again: the first error waits the first wait, the second fails it.
        Assert.True(message.Claim(Now.AddHours(1), tries: 2));
        message.TryFailed("The database did not answer.", 2, Now.AddHours(1));
        Assert.Equal((InterfaceMessageOutcome.Waiting, Now.AddHours(1) + InterfaceMessage.WaitAfter(1)), (message.Outcome, message.NextAttemptUtc));
        Assert.True(message.Claim(Now.AddHours(2), tries: 2));
        message.TryFailed("The database did not answer.", 2, Now.AddHours(2));
        Assert.Equal(InterfaceMessageOutcome.Failed, message.Outcome);
        Assert.StartsWith("It was tried 2 times", message.OutcomeReason);
        Assert.Equal([1, 2, 3, 4], message.AttemptHistory.Select(a => a.Number));

        message.ProcessAgain(person, Now.AddHours(3));
        Assert.Equal(InterfaceMessageOutcome.Waiting, message.Outcome);
    }

    [Fact]
    public void Only_a_held_or_failed_message_is_processed_again()
    {
        var waiting = Received();
        var stored = Claimed();
        stored.Complete(InterfaceMessageOutcome.Stored, "Stored.", 1, Now);
        foreach (var message in new[] { waiting, stored })
        {
            Assert.False(message.CanProcessAgain);
            Assert.Equal("interface.message.not-held", Assert.Throws<DomainException>(() => message.ProcessAgain(Uploader, Now)).Code);
        }
    }

    [Fact]
    public void A_message_whose_content_is_gone_is_not_processed_again()
    {
        var message = Claimed();
        message.Hold(InterfaceHeldCause.UnmatchedCode, "A code has no answer.", null, null, Now);
        // The cleaner writes it in the database (InterfaceContentCleaner).
        typeof(InterfaceMessage).GetProperty(nameof(InterfaceMessage.ContentClearedUtc))!.SetValue(message, Now.AddDays(90));

        Assert.False(message.CanProcessAgain);
        Assert.Equal("interface.message.content-gone", Assert.Throws<DomainException>(() => message.ProcessAgain(Uploader, Now.AddDays(91))).Code);
        Assert.Equal(InterfaceMessageOutcome.Held, message.Outcome);
    }

    [Fact]
    public void A_message_is_never_soft_deleted() =>
        Assert.Equal("interface.message.never-deleted", Assert.Throws<DomainException>(() => Received().SoftDelete(Uploader)).Code);

    [Fact]
    public void Its_content_is_bound_to_it_alone()
    {
        var message = Received();

        var content = InterfaceMessageContent.For(message, [1, 2, 3], Now);

        Assert.Equal((message.Id, Agency, Jurisdiction), (content.MessageId, content.AgencyId, content.JurisdictionId));
        Assert.Equal($"InterfaceMessageContents:{message.Id:D}", InterfaceMessageContent.ProtectionContext(message.Id));
        Assert.Throws<ArgumentException>(() => InterfaceMessageContent.For(message, [], Now));
    }
}
