using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Where one record stands with one connection (roadmap 1G.0 PR 12b, D21, D22, D27).</summary>
public class InterfaceSendStateTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30), Longest = TimeSpan.FromMinutes(5), ClaimTimeout = TimeSpan.FromMinutes(5);
    private const int Tries = 3;

    private readonly InterfaceSendState _state = InterfaceSendState.Due(
        InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "loopback", "County jail", Guid.NewGuid(), Start),
        "arrest-for-booking", RestrictableRecordTypes.Arrest, Guid.NewGuid(), Start);

    private bool Ready(DateTime now) => _state.IsReady(now, Quiet, Longest, ClaimTimeout);

    private InterfaceHandOver Try(string digest, DateTime at)
    {
        Assert.True(_state.Claim(Tries, at));
        Assert.False(_state.EndIfNothingNew(digest, at));
        return _state.HandOver(digest);
    }

    [Fact]
    public void A_record_is_ready_once_quiet_or_once_due_for_long_however_busy()
    {
        Assert.False(Ready(Start.AddSeconds(29)));
        Assert.True(Ready(Start.AddSeconds(30)));

        _state.Raise(Start.AddSeconds(25));
        Assert.False(Ready(Start.AddSeconds(30)));
        Assert.True(Ready(Start.AddSeconds(55)));

        for (var second = 50; second <= 300; second += 25)
            _state.Raise(Start.AddSeconds(second));
        Assert.True(Ready(Start.AddMinutes(5)));
        Assert.Equal(Start, _state.DueSinceUtc);
    }

    [Fact]
    public void Sending_ends_the_try_and_the_same_content_is_not_sent_again()
    {
        var first = Try("a", Start.AddMinutes(1));
        _state.Delivered(7, "JAIL-1", Start.AddMinutes(1));

        Assert.Equal((true, 1L), (first.IsNew, first.Sequence));
        Assert.Equal((InterfaceSendOutcome.Sent, first.MessageId, 7L, "JAIL-1"), (_state.Outcome, _state.SentMessageId, _state.SentVersion, _state.SentReference));
        Assert.Null(_state.DueSinceUtc);
        Assert.False(Ready(Start.AddHours(1)));

        _state.Raise(Start.AddMinutes(2));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(3)));
        Assert.True(_state.EndIfNothingNew("a", Start.AddMinutes(3)));
        Assert.Equal(InterfaceSendOutcome.NoChange, _state.Outcome);

        _state.Raise(Start.AddMinutes(4));
        var correction = Try("b", Start.AddMinutes(5));
        Assert.Equal((true, 2L), (correction.IsNew, correction.Sequence));
        Assert.NotEqual(first.MessageId, correction.MessageId);
    }

    [Fact]
    public void A_change_that_comes_during_the_try_leaves_the_record_due()
    {
        Try("a", Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(1).AddSeconds(5));
        _state.Delivered(7, null, Start.AddMinutes(1).AddSeconds(6));

        Assert.Equal(InterfaceSendOutcome.Sent, _state.Outcome);
        Assert.Equal(Start.AddMinutes(1).AddSeconds(5), _state.DueSinceUtc);
        Assert.False(Ready(Start.AddMinutes(1).AddSeconds(10)));
        Assert.True(Ready(Start.AddMinutes(1).AddSeconds(35)));
    }

    [Fact]
    public void An_unanswered_message_goes_again_under_its_own_id_and_other_content_under_a_new_one()
    {
        var first = Try("a", Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.FromSeconds(30), Start.AddMinutes(1));

        Assert.False(Ready(Start.AddMinutes(1).AddSeconds(29)));
        Assert.True(Ready(Start.AddMinutes(1).AddSeconds(30)));
        var again = Try("a", Start.AddMinutes(2));
        Assert.Equal((first.MessageId, 1L, false), (again.MessageId, again.Sequence, again.IsNew));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.FromSeconds(30), Start.AddMinutes(2));

        _state.Raise(Start.AddMinutes(3));
        var changed = Try("b", Start.AddMinutes(4));
        Assert.Equal((true, 2L), (changed.IsNew, changed.Sequence));
    }

    /// <summary>The answer to the first was lost, so they may have it, and a refusal of the next says nothing of that (1G.0 PR 13b).</summary>
    [Fact]
    public void A_message_that_was_never_answered_is_remembered_when_they_refuse_the_one_after_it()
    {
        var first = Try("a", Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.FromSeconds(30), Start.AddMinutes(1));
        Assert.Null(_state.UnansweredMessageId);

        _state.Raise(Start.AddMinutes(3));
        Try("b", Start.AddMinutes(4));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(4));
        Assert.Equal((first.MessageId, null, null), (_state.UnansweredMessageId, _state.PendingMessageId, _state.SentMessageId));
        // Another that they refuse changes nothing of it.
        _state.Raise(Start.AddMinutes(5));
        Try("c", Start.AddMinutes(6));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(6));
        Assert.Equal(first.MessageId, _state.UnansweredMessageId);

        _state.Raise(Start.AddMinutes(7));
        var taken = Try("d", Start.AddMinutes(8));
        _state.Delivered(2, null, Start.AddMinutes(8));
        Assert.Equal((null, taken.MessageId), (_state.UnansweredMessageId, _state.SentMessageId));
    }

    /// <summary>A restored backup knows of fewer messages than the other system holds (1G.0 PR 15b).</summary>
    [Fact]
    public void A_message_left_for_a_later_one_waits_for_a_person_and_the_next_goes_as_the_latest()
    {
        Try("a", Start.AddMinutes(1));
        _state.Delivered(1, null, Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(2));
        var behind = Try("b", Start.AddMinutes(3));
        _state.KeptALaterOne("They have a later one.", Start.AddMinutes(3));

        Assert.Equal((InterfaceSendOutcome.Failed, InterfaceFailureCause.RecordRefused, "They have a later one.", null),
            (_state.Outcome, _state.LastCause, _state.LastReason, _state.DueSinceUtc));
        // What they have is neither this one nor, as far as is known, the one they took last.
        Assert.Equal((behind.MessageId, null), (_state.UnansweredMessageId, _state.PendingMessageId));
        // What they say of the record is of the one they keep, whoever that is about.
        Assert.True(_state.UnheardUntilDelivered);

        // The same is not sent again by itself.
        _state.Raise(Start.AddMinutes(4));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(5)));
        Assert.True(_state.EndIfNothingNew("b", Start.AddMinutes(5)));
        Assert.Equal("They have a later one.", _state.LastReason);

        // What they took last as far as we know goes again, since they have something else, and as the latest.
        _state.Raise(Start.AddMinutes(6));
        var next = Try("a", Start.AddMinutes(7));
        Assert.Equal((true, behind.Sequence + InterfaceSendState.NumbersPastUnknown + 1), (next.IsNew, next.Sequence));
        _state.Delivered(1, null, Start.AddMinutes(7));
        Assert.False(_state.UnheardUntilDelivered);
    }

    [Fact]
    public void A_message_refused_when_it_is_tried_again_leaves_nothing_that_they_may_have()
    {
        Try("a", Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.FromSeconds(30), Start.AddMinutes(1));
        Try("a", Start.AddMinutes(2));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(2));

        Assert.Equal((null, null, null), (_state.UnansweredMessageId, _state.PendingMessageId, _state.SentMessageId));
    }

    [Fact]
    public void What_was_sent_before_an_unanswered_message_is_sent_again_since_the_other_system_may_have_either()
    {
        Try("a", Start.AddMinutes(1));
        _state.Delivered(1, null, Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(2));
        Try("b", Start.AddMinutes(3));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.Zero, Start.AddMinutes(3));

        _state.Raise(Start.AddMinutes(4));
        var back = Try("a", Start.AddMinutes(5));

        Assert.Equal((true, 3L), (back.IsNew, back.Sequence));
    }

    /// <summary>They took the first, never answered the second and refused the third: they may have the second still, so the first goes again (1G.0 PR 13b).</summary>
    [Fact]
    public void What_was_sent_before_an_unanswered_message_is_sent_again_also_when_one_after_it_was_refused()
    {
        Try("a", Start.AddMinutes(1));
        _state.Delivered(1, null, Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(2));
        Try("b", Start.AddMinutes(3));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", Tries, TimeSpan.Zero, Start.AddMinutes(3));
        _state.Raise(Start.AddMinutes(4));
        Try("c", Start.AddMinutes(5));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(5));

        _state.Raise(Start.AddMinutes(6));
        var back = Try("a", Start.AddMinutes(7));
        Assert.Equal((true, 4L), (back.IsNew, back.Sequence));
        _state.Delivered(1, null, Start.AddMinutes(7));

        // Answered, so that is what they have, and it goes no more.
        _state.Raise(Start.AddMinutes(8));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(9)));
        Assert.True(_state.EndIfNothingNew("a", Start.AddMinutes(9)));
    }

    [Fact]
    public void The_tries_run_out_and_a_change_of_the_record_starts_them_again()
    {
        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            Try("a", Start.AddMinutes(attempt));
            _state.TryFailed(InterfaceFailureCause.ServerError, "It answered 503.", Tries, TimeSpan.FromSeconds(30), Start.AddMinutes(attempt));
        }

        Assert.Equal((InterfaceSendOutcome.Failed, InterfaceFailureCause.ServerError, "It answered 503."), (_state.Outcome, _state.LastCause, _state.LastReason));
        Assert.False(Ready(Start.AddDays(1)));

        _state.Raise(Start.AddMinutes(10));
        Assert.Equal(0, _state.Tries);
        Assert.True(Ready(Start.AddMinutes(11)));
    }

    [Fact]
    public void A_failed_try_that_a_change_overtook_is_not_counted()
    {
        Try("a", Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.NoAnswer, "No answer.", 1, TimeSpan.FromHours(1), Start.AddMinutes(1));

        Assert.Equal(0, _state.Tries);
        Assert.Null(_state.NextTryUtc);
        Assert.True(Ready(Start.AddMinutes(2)));
    }

    [Fact]
    public void A_refused_record_is_not_sent_again_until_it_says_something_else()
    {
        Try("a", Start.AddMinutes(1));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(1));
        Assert.Equal((InterfaceSendOutcome.Failed, InterfaceFailureCause.RecordRefused), (_state.Outcome, _state.LastCause));

        // Something about it changed that the message does not say.
        _state.Raise(Start.AddMinutes(2));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(3)));
        Assert.True(_state.EndIfNothingNew("a", Start.AddMinutes(3)));
        Assert.Equal((InterfaceSendOutcome.Failed, "It wants a date of birth."), (_state.Outcome, _state.LastReason));

        _state.Raise(Start.AddMinutes(4));
        Try("b", Start.AddMinutes(5));
        _state.Delivered(2, null, Start.AddMinutes(5));
        Assert.Equal((InterfaceSendOutcome.Sent, InterfaceFailureCause.None, (string?)null), (_state.Outcome, _state.LastCause, _state.LastReason));
        Assert.Null(_state.RefusedDigest);
    }

    /// <summary>The monitor counts failures by cause and reason, and "send again" finds them by both: a refusal that lost its words is still one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_they_refused_is_refused_still_when_it_says_the_same_again_whatever_was_said_of_it_since(bool heldBackSince)
    {
        Try("a", Start.AddMinutes(1));
        _state.Refused("It wants a date of birth.", Start.AddMinutes(1));
        _state.Raise(Start.AddMinutes(2));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(3)));
        if (heldBackSince)
        {
            _state.NothingSent(InterfaceSendOutcome.Withheld, Start.AddMinutes(3));
            _state.Raise(Start.AddMinutes(4));
        }
        else
        {
            _state.TryFailed(InterfaceFailureCause.OurError, "It broke.", Tries, TimeSpan.FromMinutes(1), Start.AddMinutes(3));
        }

        Assert.True(_state.Claim(Tries, Start.AddMinutes(5)));
        Assert.True(_state.EndIfNothingNew("a", Start.AddMinutes(5)));
        Assert.Equal((InterfaceSendOutcome.Failed, InterfaceFailureCause.RecordRefused, InterfaceSendState.RefusedBeforeReason),
            (_state.Outcome, _state.LastCause, _state.LastReason));
        Assert.Null(_state.DueSinceUtc);
    }

    [Fact]
    public void An_abandoned_try_counts_and_the_last_one_ends_it()
    {
        Assert.True(_state.Claim(2, Start.AddMinutes(1)));
        var abandoned = _state.TryId;
        Assert.False(Ready(Start.AddMinutes(5)));
        Assert.True(Ready(Start.AddMinutes(6)));

        Assert.True(_state.Claim(2, Start.AddMinutes(6)));
        Assert.NotEqual(abandoned, _state.TryId);
        Assert.Equal(1, _state.Tries);

        Assert.False(_state.Claim(2, Start.AddMinutes(12)));
        Assert.Equal((InterfaceSendOutcome.Failed, InterfaceFailureCause.OurError), (_state.Outcome, _state.LastCause));
        Assert.Null(_state.DueSinceUtc);
    }

    [Fact]
    public void A_claim_given_back_counts_no_try_and_keeps_what_may_have_left()
    {
        var handed = Try("a", Start.AddMinutes(1));
        _state.GiveBack();

        Assert.Equal(0, _state.Tries);
        Assert.True(Ready(Start.AddMinutes(1)));
        Assert.Equal(handed.MessageId, Try("a", Start.AddMinutes(2)).MessageId);
    }

    [Fact]
    public void Nothing_ends_a_try_that_nobody_began_and_no_row_is_deleted_by_hand()
    {
        Assert.Throws<InvalidOperationException>(() => _state.HandOver("a"));
        Assert.Throws<InvalidOperationException>(() => _state.GiveBack());
        Assert.Throws<InvalidOperationException>(() => _state.NothingSent(InterfaceSendOutcome.Withheld, Start));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => _state.Delivered(1, null, Start));
        Assert.Throws<ArgumentException>(() => _state.NothingSent(InterfaceSendOutcome.Sent, Start));
        Assert.Throws<DomainException>(() => _state.SoftDelete(Guid.NewGuid()));
    }

    [Fact]
    public void What_the_other_system_says_is_cut_to_its_column()
    {
        Try("a", Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.ServerError, new string('x', 900), Tries, TimeSpan.Zero, Start.AddMinutes(1));
        Assert.Equal(InterfaceSendState.ReasonMaxLength, _state.LastReason!.Length);

        Try("a", Start.AddMinutes(2));
        _state.Delivered(1, new string('y', 900), Start.AddMinutes(2));
        Assert.Equal(InterfaceSendState.ReferenceMaxLength, _state.SentReference!.Length);
        Assert.All(Enum.GetNames<InterfaceSendOutcome>(), n => Assert.True(n.Length <= InterfaceSendState.OutcomeMaxLength));
        Assert.All(Enum.GetNames<InterfaceFailureCause>(), n => Assert.True(n.Length <= InterfaceSendState.CauseMaxLength));
    }

    /// <summary>D9: a person has it sent again though the other system refused just this, or has it already and lost it.</summary>
    [Fact]
    public void Sent_again_by_a_person_it_goes_though_it_was_refused_and_what_they_have_only_when_that_is_asked()
    {
        Try("a", Start.AddMinutes(1));
        _state.Refused("Not one of our codes.", Start.AddMinutes(1));
        _state.SendAgain(alsoWhatTheyHave: false, behindOthers: false, Start.AddMinutes(2));
        Assert.True(Ready(Start.AddMinutes(3)));
        Try("a", Start.AddMinutes(3));
        _state.Delivered(1, null, Start.AddMinutes(3));

        _state.SendAgain(alsoWhatTheyHave: false, behindOthers: false, Start.AddMinutes(4));
        Assert.True(_state.Claim(Tries, Start.AddMinutes(5)));
        Assert.True(_state.EndIfNothingNew("a", Start.AddMinutes(5)));

        _state.SendAgain(alsoWhatTheyHave: true, behindOthers: false, Start.AddMinutes(6));
        var again = Try("a", Start.AddMinutes(7));
        Assert.Equal((true, 3L), (again.IsNew, again.Sequence));
    }

    [Fact]
    public void A_message_that_was_never_answered_keeps_its_id_when_a_person_sends_it_again()
    {
        var first = Try("a", Start.AddMinutes(1));
        _state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", tries: 1, TimeSpan.FromMinutes(1), Start.AddMinutes(1));
        Assert.Equal(InterfaceSendOutcome.Failed, _state.Outcome);

        _state.SendAgain(alsoWhatTheyHave: true, behindOthers: true, Start.AddMinutes(2));
        Assert.Equal((0, true), (_state.Tries, _state.BehindOthers));
        Assert.Equal(first with { IsNew = false }, Try("a", Start.AddMinutes(3)));
    }

    [Fact]
    public void One_of_many_sent_again_goes_behind_what_changes_and_one_that_changed_keeps_its_place()
    {
        // Due since it was made: it changed.
        _state.SendAgain(alsoWhatTheyHave: false, behindOthers: true, Start.AddMinutes(1));
        Assert.Equal((false, Start), (_state.BehindOthers, _state.DueSinceUtc));

        Try("a", Start.AddMinutes(2));
        _state.Delivered(1, null, Start.AddMinutes(2));
        _state.SendAgain(alsoWhatTheyHave: false, behindOthers: true, Start.AddMinutes(3));
        _state.SendAgain(alsoWhatTheyHave: false, behindOthers: true, Start.AddMinutes(4));
        Assert.True(_state.BehindOthers);

        _state.Raise(Start.AddMinutes(5));
        Assert.False(_state.BehindOthers);
    }
}
