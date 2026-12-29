using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A suggestion (roadmap 1G.0 PR 5b, D13 to D16): refreshed or withdrawn while it waits, answered once by a person, its accept marked
/// first so only one goes on, and undone once; and the source kept of what an accept did to a report.
/// </summary>
public sealed class InterfaceSuggestionTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid(), Agency = Guid.NewGuid(), Connection = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid(), Other = Guid.NewGuid(), Report = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly string Digest = new('a', 64);

    private static InterfaceMessage Message(bool testMode = false, Guid? connection = null) =>
        InterfaceMessage.Receive(Jurisdiction, Agency, connection ?? Connection, "call-for-service", 1, testMode, Now, null, Digest, null, Other);

    private static CallForService Call() => CallForService.Receive(Jurisdiction, Agency, Connection, 1,
        new CallForServiceDetails { CallNumber = "26-1", CallReceivedUtc = Now.AddDays(-1), TypeReceived = "THEFT", TypeReceivedKey = "THEFT" },
        new CallUpdateStamp(null, null, Now, 0), Now);

    private static InterfaceProposedValue[] Number(string number) => [new("call-number", number)];

    private static InterfaceSuggestion NewReport() => InterfaceSuggestion.NewReport(Message(), Call(), Number("26-1"), Now);

    private static InterfaceSuggestion Change() => InterfaceSuggestion.ReportChange(Message(), Call(), Report, [new("address", "2 Elm St", "1 Oak St")], Now);

    private static InterfaceSuggestion Accepted(InterfaceSuggestion suggestion)
    {
        suggestion.Claim(Reviewer, Now);
        suggestion.Accept(Reviewer, Report, Now.AddSeconds(1));
        return suggestion;
    }

    private static string Refusal(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void It_begins_waiting_with_what_the_message_proposes()
    {
        var made = NewReport();
        Assert.Equal((InterfaceSuggestionKind.NewReport, InterfaceSuggestionStatus.Waiting, 1, Now, (Guid?)null, (string?)null),
            (made.Kind, made.Status, made.Revision, made.MadeUtc, made.RecordId, made.RecordType));
        Assert.Equal(Number("26-1"), made.Proposed);

        var change = Change();
        Assert.Equal((Report, "Incident"), (change.RecordId!.Value, change.RecordType));
        Assert.Equal([new InterfaceProposedValue("address", "2 Elm St", "1 Oak St")], change.Proposed);
        Assert.Empty(made.DomainEvents);
    }

    [Fact]
    public void A_test_message_another_connections_and_a_change_of_nothing_make_none()
    {
        Assert.Throws<InvalidOperationException>(() => InterfaceSuggestion.NewReport(Message(testMode: true), Call(), Number("26-1"), Now));
        Assert.Throws<ArgumentException>(() => InterfaceSuggestion.NewReport(Message(connection: Guid.NewGuid()), Call(), Number("26-1"), Now));
        Assert.Throws<ArgumentException>(() => InterfaceSuggestion.ReportChange(Message(), Call(), Report, [], Now));
        Assert.Throws<ArgumentException>(() => InterfaceSuggestion.ReportChange(Message(), Call(), Guid.Empty, Number("26-1"), Now));
    }

    [Fact]
    public void A_newer_message_that_says_otherwise_moves_its_revision_and_takes_a_running_accept_away()
    {
        var suggestion = NewReport();
        suggestion.Claim(Reviewer, Now);
        suggestion.Release(Reviewer, InterfaceSuggestionRefusal.Locked, Now);
        Assert.False(suggestion.Refresh(Message(), Number("26-1"), Now.AddMinutes(1)));
        Assert.Equal((1, InterfaceSuggestionRefusal.Locked), (suggestion.Revision, suggestion.LastRefusal!.Value));

        suggestion.Claim(Reviewer, Now);
        var newer = Message();
        Assert.True(suggestion.Refresh(newer, Number("26-1A"), Now.AddMinutes(1)));

        Assert.Equal((2, newer.Id, InterfaceSuggestionStatus.Waiting, Now.AddMinutes(1)), (suggestion.Revision, suggestion.MessageId, suggestion.Status, suggestion.RefreshedUtc!.Value));
        Assert.Null(suggestion.LastRefusal);
        Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Accept(Reviewer, Report, Now)));
        Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.EnsureMarkedBy(Reviewer)));
    }

    [Fact]
    public void Only_the_user_whose_accept_is_marked_can_accept_it_until_it_has_run_too_long()
    {
        var suggestion = NewReport();
        Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Accept(Reviewer, Report, Now)));
        suggestion.Claim(Reviewer, Now);

        var almost = Now + InterfaceSuggestion.AcceptTimeout - TimeSpan.FromSeconds(1);
        Assert.Equal(InterfaceSuggestion.BeingAcceptedCode, Refusal(() => suggestion.Claim(Other, almost)));
        // The same user's second press waits for the first, too.
        Assert.Equal(InterfaceSuggestion.BeingAcceptedCode, Refusal(() => suggestion.Claim(Reviewer, almost)));
        Assert.Equal(InterfaceSuggestion.BeingAcceptedCode, Refusal(() => suggestion.Reject(Other, InterfaceSuggestionRejection.NoReportNeeded, almost)));
        Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Accept(Other, Report, almost)));
        // Another's release is not theirs to make.
        suggestion.Release(Other, InterfaceSuggestionRefusal.Locked, almost);
        Assert.Equal(InterfaceSuggestionStatus.BeingAccepted, suggestion.Status);

        suggestion.Claim(Other, Now + InterfaceSuggestion.AcceptTimeout);
        Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Accept(Reviewer, Report, Now + InterfaceSuggestion.AcceptTimeout)));
        suggestion.Accept(Other, Report, Now + InterfaceSuggestion.AcceptTimeout);
        Assert.Equal((InterfaceSuggestionStatus.Accepted, Other, Report), (suggestion.Status, suggestion.AnsweredByUserId!.Value, suggestion.RecordId!.Value));
    }

    [Fact]
    public void An_accept_that_failed_leaves_it_waiting_with_why_when_a_rule_refused_it()
    {
        var suggestion = Change();
        suggestion.Claim(Reviewer, Now);
        suggestion.Release(Reviewer, null, Now);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, (InterfaceSuggestionRefusal?)null), (suggestion.Status, suggestion.LastRefusal));

        suggestion.Claim(Reviewer, Now);
        suggestion.Release(Reviewer, InterfaceSuggestionRefusal.NeedsAmendment, Now);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceSuggestionRefusal.NeedsAmendment, Reviewer, Now),
            (suggestion.Status, suggestion.LastRefusal!.Value, suggestion.LastRefusedByUserId!.Value, suggestion.LastRefusedUtc!.Value));

        Accepted(suggestion);
        Assert.Null(suggestion.LastRefusal);
        Assert.Throws<ArgumentException>(() =>
        {
            var other = Change();
            other.Claim(Reviewer, Now);
            other.Accept(Reviewer, Guid.NewGuid(), Now);
        });
    }

    [Theory]
    [InlineData(InterfaceSuggestionKind.NewReport, InterfaceSuggestionRejection.ReportStands)]
    [InlineData(InterfaceSuggestionKind.ReportChange, InterfaceSuggestionRejection.NoReportNeeded)]
    [InlineData(InterfaceSuggestionKind.ReportChange, InterfaceSuggestionRejection.AlreadyReported)]
    public void A_reason_that_does_not_fit_is_refused(InterfaceSuggestionKind kind, InterfaceSuggestionRejection reason)
    {
        var suggestion = kind == InterfaceSuggestionKind.NewReport ? NewReport() : Change();
        Assert.Equal("interface.suggestion.reason", Refusal(() => suggestion.Reject(Reviewer, reason, Now)));
        Assert.Equal(InterfaceSuggestionStatus.Waiting, suggestion.Status);

        suggestion.Reject(Reviewer, InterfaceSuggestionRejection.WrongInformation, Now);
        Assert.Equal((InterfaceSuggestionStatus.Rejected, InterfaceSuggestionRejection.WrongInformation, Reviewer, Now),
            (suggestion.Status, suggestion.Rejection!.Value, suggestion.AnsweredByUserId!.Value, suggestion.AnsweredUtc!.Value));
    }

    [Fact]
    public void Once_answered_or_withdrawn_it_takes_no_other_answer_and_no_message()
    {
        var rejected = NewReport();
        rejected.Reject(Reviewer, InterfaceSuggestionRejection.OtherAgency, Now);
        var withdrawn = NewReport();
        withdrawn.Withdraw(Now);
        var undone = Accepted(NewReport());
        undone.Undo(Other, Now);

        foreach (var suggestion in new[] { rejected, withdrawn, undone, Accepted(NewReport()) })
        {
            Assert.False(suggestion.IsOpen);
            Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Claim(Other, Now.AddDays(1))));
            Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Reject(Other, InterfaceSuggestionRejection.NoReportNeeded, Now)));
            Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Refresh(Message(), Number("26-2"), Now)));
            Assert.Equal(InterfaceSuggestion.AnsweredCode, Refusal(() => suggestion.Withdraw(Now)));
        }
        foreach (var suggestion in new[] { rejected, withdrawn, undone, NewReport() })
            Assert.Equal("interface.suggestion.not-accepted", Refusal(() => suggestion.Undo(Other, Now)));
        Assert.Throws<ArgumentException>(() => NewReport().Claim(Guid.Empty, Now));
        Assert.Equal("interface.suggestion.never-deleted", Refusal(() => NewReport().SoftDelete(Reviewer)));
    }

    [Fact]
    public void The_source_of_an_accepted_change_keeps_what_the_fields_held_and_is_undone_once()
    {
        var suggestion = Accepted(Change());
        var change = new InterfaceFieldChange(InterfaceReportField.CallNumber, null, "26-1A");
        var source = InterfaceRecordSource.Of(suggestion, [change]);

        Assert.Equal((Report, "Incident", false, suggestion.Id, suggestion.MessageId, Connection, Reviewer),
            (source.RecordId, source.RecordType, source.MadeRecord, source.SuggestionId, source.MessageId, source.ConnectionId, source.AcceptedByUserId));
        Assert.Equal([change], source.Changes);
        // Its event names the field and never what it holds.
        var applied = Assert.IsType<InterfaceSuggestionAppliedDomainEvent>(Assert.Single(source.DomainEvents));
        Assert.Equal((Report, false, Reviewer), (applied.IncidentId, applied.MadeReport, applied.AcceptedByUserId));
        Assert.Equal(["CallNumber"], applied.Fields);
        Assert.DoesNotContain("26-1A", System.Text.Json.JsonSerializer.Serialize(applied));

        source.MarkUndone(Other, Now);
        Assert.Equal((Other, Now), (source.UndoneByUserId!.Value, source.UndoneUtc!.Value));
        Assert.IsType<InterfaceSuggestionUndoneDomainEvent>(source.DomainEvents.Last());
        Assert.Equal("interface.suggestion.not-accepted", Refusal(() => source.MarkUndone(Other, Now)));
        Assert.Equal("interface.source.never-deleted", Refusal(() => source.SoftDelete(Reviewer)));
        Assert.Throws<ArgumentException>(() => InterfaceRecordSource.Of(NewReport(), []));
    }

    [Fact]
    public void A_change_the_engine_makes_is_the_answer_of_nobody()
    {
        var suggestion = Change();
        // Only in a try that began, and only for a change.
        Assert.Throws<InvalidOperationException>(() => suggestion.AcceptAsChange(Now));
        var report = NewReport();
        report.AskEngine(Now);
        report.BeginDraftTry(Now);
        Assert.Throws<InvalidOperationException>(() => report.AcceptAsChange(Now));
        InterfaceFieldChange[] written = [new(InterfaceReportField.CallNumber, "26-1", "26-2")];

        suggestion.AskEngine(Now);
        Assert.Throws<InvalidOperationException>(() => suggestion.AcceptAsChange(Now));
        Assert.True(suggestion.BeginDraftTry(Now));
        suggestion.AcceptAsChange(Now);

        Assert.Equal((InterfaceSuggestionStatus.Accepted, (Guid?)Report, (Guid?)null, (DateTime?)Now, (Guid?)null, (DateTime?)null),
            (suggestion.Status, suggestion.RecordId, suggestion.AnsweredByUserId, suggestion.AnsweredUtc, suggestion.DraftedForUserId, suggestion.DraftDueUtc));
        Assert.Throws<DomainException>(() => suggestion.Claim(Reviewer, Now));
        var source = InterfaceRecordSource.Of(suggestion, written);
        Assert.Equal((Guid.Empty, (Guid?)null, false), (source.AcceptedByUserId, source.DraftedForUserId, source.MadeRecord));
        // It is undone as an accept is.
        suggestion.Undo(Other, Now);
        Assert.Equal((InterfaceSuggestionStatus.Undone, (Guid?)Other), (suggestion.Status, suggestion.UndoneByUserId));
    }

    [Fact]
    public void A_draft_is_the_answer_of_nobody_and_belongs_to_its_officer()
    {
        var officer = Guid.NewGuid();
        var suggestion = NewReport();
        Assert.False(suggestion.DraftIsDue(Now));
        // Only in a try that began, and only for a new report.
        Assert.Throws<InvalidOperationException>(() => suggestion.AcceptAsDraft(Report, officer, Now));
        var change = Change();
        change.AskEngine(Now);
        change.BeginDraftTry(Now);
        Assert.Throws<InvalidOperationException>(() => change.AcceptAsDraft(Report, officer, Now));

        suggestion.AskEngine(Now);
        Assert.True(suggestion.DraftIsDue(Now));
        Assert.True(suggestion.BeginDraftTry(Now));
        Assert.Throws<ArgumentException>(() => suggestion.AcceptAsDraft(Report, Guid.Empty, Now));
        suggestion.AcceptAsDraft(Report, officer, Now);

        Assert.Equal((InterfaceSuggestionStatus.Accepted, (Guid?)Report, (Guid?)null, (DateTime?)Now, (Guid?)officer, (DateTime?)null),
            (suggestion.Status, suggestion.RecordId, suggestion.AnsweredByUserId, suggestion.AnsweredUtc, suggestion.DraftedForUserId, suggestion.DraftDueUtc));
        Assert.Throws<DomainException>(() => suggestion.Claim(Reviewer, Now));
        var source = InterfaceRecordSource.Of(suggestion, []);
        Assert.Equal((Guid.Empty, (Guid?)officer, true), (source.AcceptedByUserId, source.DraftedForUserId, source.MadeRecord));
        var applied = Assert.IsType<InterfaceSuggestionAppliedDomainEvent>(Assert.Single(source.DomainEvents));
        Assert.Equal((Guid.Empty, (Guid?)officer), (applied.AcceptedByUserId, applied.DraftedForUserId));
        // It is undone as an accept is.
        suggestion.Undo(Other, Now);
        Assert.Equal(InterfaceSuggestionStatus.Undone, suggestion.Status);
    }

    [Fact]
    public void A_draft_is_tried_three_times_a_minute_apart_and_then_left_to_a_person()
    {
        var suggestion = NewReport();
        suggestion.AskEngine(Now);
        var at = Now;
        for (var tries = 1; tries <= InterfaceSuggestion.MaxDraftTries; tries++)
        {
            Assert.True(suggestion.BeginDraftTry(at));
            Assert.False(suggestion.DraftIsDue(at));
            Assert.Throws<InvalidOperationException>(() => suggestion.BeginDraftTry(at));
            at += InterfaceSuggestion.DraftTryWait;
        }
        Assert.False(suggestion.BeginDraftTry(at));
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceNoDraftReason.NotMade, null),
            (suggestion.Status, suggestion.Reason, suggestion.DraftDueUtc));

        // Dispatch says something new: it is tried afresh.
        suggestion.AskEngine(at);
        Assert.Equal((0, null, true), (suggestion.DraftTries, suggestion.Reason, suggestion.DraftIsDue(at)));
    }

    [Fact]
    public void What_the_connected_system_says_again_is_its_word_and_not_the_files_before_it()
    {
        var suggestion = Change();
        var file = suggestion.MessageId;
        Assert.Null(suggestion.AskedLive);
        suggestion.AskEngine(Now, Message());
        Assert.Equal((file, false), (suggestion.MessageId, suggestion.AskedLive));

        var system = InterfaceMessage.Receive(Jurisdiction, Agency, Connection, "call-for-service", 1, false, Now, null, Digest, Guid.NewGuid(), null);
        // Not under a person's running accept, whose save would fail on it.
        suggestion.Claim(Reviewer, Now);
        suggestion.AskEngine(Now, system);
        Assert.Equal((file, false), (suggestion.MessageId, suggestion.AskedLive));
        suggestion.Release(Reviewer, InterfaceSuggestionRefusal.Locked, Now);
        suggestion.AskEngine(Now, system);
        Assert.Equal((system.Id, true, 1), (suggestion.MessageId, suggestion.AskedLive, suggestion.Revision));
        // A file that repeats it asks as a file, and the word stays the system's.
        suggestion.AskEngine(Now, Message());
        Assert.Equal((system.Id, false), (suggestion.MessageId, suggestion.AskedLive));

        // A new report is nobody's word on a record: who asked is kept, and the message that first proposed it.
        var report = NewReport();
        var first = report.MessageId;
        report.AskEngine(Now, system);
        Assert.Equal((first, true), (report.MessageId, report.AskedLive));
    }

    [Fact]
    public void No_draft_is_due_while_a_person_accepts_it_nor_once_it_is_answered()
    {
        var suggestion = NewReport();
        suggestion.AskEngine(Now);
        suggestion.Claim(Reviewer, Now);
        Assert.False(suggestion.DraftIsDue(Now));
        // An accept that never ended gives way, as it does to another person's.
        Assert.True(suggestion.DraftIsDue(Now + InterfaceSuggestion.AcceptTimeout));

        // Dispatch says something that changes nothing proposed: nothing is written that the running accept's save would fail on.
        suggestion.AskEngine(Now.AddSeconds(1));
        Assert.Equal((InterfaceSuggestionStatus.BeingAccepted, (DateTime?)Now), (suggestion.Status, suggestion.DraftDueUtc));
        suggestion.AskEngine(Now + InterfaceSuggestion.AcceptTimeout);
        Assert.Equal(Now + InterfaceSuggestion.AcceptTimeout, suggestion.DraftDueUtc);
        suggestion.Accept(Reviewer, Report, Now);
        Assert.Equal((null, null), (suggestion.DraftDueUtc, suggestion.DraftedForUserId));

        var rejected = NewReport();
        rejected.AskEngine(Now);
        rejected.Reject(Reviewer, InterfaceSuggestionRejection.NoReportNeeded, Now);
        var withdrawn = NewReport();
        withdrawn.AskEngine(Now);
        withdrawn.Withdraw(Now);
        Assert.All([rejected, withdrawn], s => Assert.False(s.DraftIsDue(Now.AddDays(1))));
        Assert.Throws<DomainException>(() => withdrawn.AskEngine(Now));
    }
}
