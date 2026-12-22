using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A call for service (roadmap 1G.0 PR 5a, D10, D12): dispatch's record, replaced whole by a newer message and by no older one,
/// known by the source's identifier or by its number near its time, and never deleted by a person.
/// </summary>
public sealed class CallForServiceTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly DateTime Received = new(2026, 12, 20, 20, 5, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private static CallForServiceDetails Details(string number = "26-1001", string? sourceId = null, DateTime? received = null) => new()
    {
        CallNumber = number,
        SourceCallId = sourceId,
        CallReceivedUtc = received ?? Received,
        TypeReceived = "THEFT",
        TypeReceivedKey = "THEFT",
        Units = "B12",
    };

    private static CallUpdateStamp Stamp(int? sequence = null, DateTime? updated = null, int minutes = 0, int position = 0) =>
        new(sequence, updated, Now.AddMinutes(minutes), position);

    private static CallForService Call(CallForServiceDetails? details = null, CallUpdateStamp? stamp = null, int use = 1) =>
        CallForService.Receive(Jurisdiction, Agency, Connection, use, details ?? Details(), stamp ?? Stamp(), Now);

    [Fact]
    public void A_message_replaces_every_field_and_empties_what_it_leaves_out()
    {
        var call = Call();
        var later = Now.AddMinutes(5);

        Assert.True(call.Update(Details() with { Units = null, Address = " 5 Oak\u0000St ", Disposition = "RPT", ReportNeed = CallReportNeed.Needed }, Stamp(minutes: 5), later));

        Assert.Equal((null, "5 Oak St", "RPT", CallReportNeed.Needed), (call.Units, call.Address, call.Disposition, call.ReportNeed));
        Assert.Equal((Now, later), (call.FirstHeldUtc, call.LastChangedUtc));
        Assert.Empty(call.DomainEvents);
    }

    [Fact]
    public void An_older_message_changes_nothing()
    {
        var call = Call(stamp: Stamp(sequence: 4));

        Assert.False(call.Update(Details() with { Units = "B99" }, Stamp(sequence: 3, minutes: 10), Now.AddMinutes(10)));

        Assert.Equal(("B12", 4, Now), (call.Units, call.UpdateSequence, call.LastChangedUtc));
    }

    public static TheoryData<int?, int?, int, int, int?, int?, int, int, bool> Orders => new()
    {
        // The source's own number decides, whatever its time says and whenever we received it.
        { 1, 50, 9, 9, 2, 10, 0, 0, true },
        { 3, 10, 0, 0, 2, 50, 9, 9, false },
        // The same number, or none on one side: the source's time.
        { 2, 10, 9, 9, 2, 50, 0, 0, true },
        { null, 50, 0, 0, 2, 10, 9, 9, false },
        // Neither: when we received it, then its place in the file.
        { null, null, 0, 9, null, null, 1, 1, true },
        { null, null, 1, 1, null, null, 1, 2, true },
        { null, null, 1, 2, null, null, 1, 1, false },
        // The same message again is not older than itself.
        { 2, 10, 1, 1, 2, 10, 1, 1, false },
    };

    [Theory]
    [MemberData(nameof(Orders))]
    public void The_sources_number_then_its_time_then_our_receipt_order_two_messages(
        int? sequence, int? updated, int received, int position, int? heldSequence, int? heldUpdated, int heldReceived, int heldPosition, bool older)
    {
        static CallUpdateStamp Of(int? sequence, int? updated, int received, int position) =>
            Stamp(sequence, updated is { } at ? Now.AddMinutes(at) : null, received, position);

        Assert.Equal(older, Of(sequence, updated, received, position).IsOlderThan(Of(heldSequence, heldUpdated, heldReceived, heldPosition)));
    }

    [Fact]
    public void A_number_within_fourteen_days_is_the_same_call_and_beyond_it_another()
    {
        var january = Call(Details("0001", received: Received.AddDays(-30)));
        var held = new[] { january, Call(Details("0001"), use: 2) };

        Assert.Same(held[1], CallForService.Match(held, Details("0001", received: Received.AddDays(-14))));
        Assert.Same(january, CallForService.Match(held, Details("0001", received: Received.AddDays(-31))));
        Assert.Null(CallForService.Match(held, Details("0001", received: Received.AddDays(15))));
        // Within reach of both: the nearer.
        Assert.Same(january, CallForService.Match(
            [january, Call(Details("0001", received: Received.AddDays(-10)), use: 2)], Details("0001", received: Received.AddDays(-22))));
    }

    [Fact]
    public void A_source_that_sends_its_own_identifier_is_matched_by_it_whatever_the_time_says()
    {
        var call = Call(Details("0001", " cad-77 "));

        Assert.Equal("id:CAD-77", call.SourceKey);
        Assert.Same(call, CallForService.Match([call], Details("0002", "CAD-77", Received.AddYears(1))));
        // Its number may be corrected: the identifier names it.
        Assert.True(call.Update(Details("0002", "CAD-77"), Stamp(minutes: 1), Now));
        Assert.Equal("0002", call.CallNumber);
        Assert.Throws<ArgumentException>(() => call.Update(Details("0002", "CAD-78"), Stamp(minutes: 2), Now));
    }

    [Fact]
    public void A_call_held_by_its_number_is_the_one_a_message_with_the_sources_identifier_names_and_the_other_way_round()
    {
        var call = Call(Details("t-1"), use: 2);
        Assert.Same(call, CallForService.MatchAcrossKeys([call], Details("T-1", "CAD-9", Received.AddMinutes(5))));
        // A source that starts its numbers again each day: tomorrow's T-1 is another call.
        Assert.Null(CallForService.MatchAcrossKeys([call], Details("T-1", "CAD-9", Received.AddHours(20))));
        Assert.Null(CallForService.MatchAcrossKeys([call], Details("T-2", "CAD-9")));

        // It is known by the identifier from then on, and keeps it when a message leaves it out.
        Assert.True(call.Update(Details("T-1", "CAD-9"), Stamp(minutes: 1), Now));
        Assert.Equal(("id:CAD-9", 1, "CAD-9"), (call.SourceKey, call.SourceKeyUse, call.SourceCallId));
        Assert.Same(call, CallForService.MatchAcrossKeys([call], Details("T-1")));
        Assert.True(call.Update(Details("T-1"), Stamp(minutes: 2), Now));
        Assert.Equal(("id:CAD-9", 1, "CAD-9"), (call.SourceKey, call.SourceKeyUse, call.SourceCallId));

        // Two identifiers are two calls, whatever their numbers.
        Assert.Null(CallForService.MatchAcrossKeys([call], Details("T-1", "CAD-10")));
        // An older message teaches it nothing.
        var untaught = Call(Details("T-3"), Stamp(minutes: 5));
        Assert.False(untaught.Update(Details("T-3", "CAD-11"), Stamp(minutes: 1), Now));
        Assert.Equal("no:T-3", untaught.SourceKey);
    }

    [Fact]
    public void A_closed_type_without_its_code_is_refused_because_no_mark_would_cover_it()
    {
        Assert.Throws<ArgumentException>(() => Call(Details() with { TypeClosed = "RUNAWAY" }));
        Assert.Equal("RUNAWAY", Call(Details() with { TypeClosed = "Runaway", TypeClosedKey = "RUNAWAY" }).TypeClosedKey);
    }

    [Fact]
    public void A_value_over_its_length_is_refused_and_never_repeated_in_the_message()
    {
        var secret = new string('q', CallForService.AddressMaxLength + 1);
        var refusal = Assert.Throws<ArgumentException>(() => Call(Details() with { Address = secret }));
        Assert.DoesNotContain("qqq", refusal.Message);
    }

    [Theory]
    [InlineData(null, false, null)]
    [InlineData(" \t ", false, null)]
    [InlineData("\u0000", false, null)]
    [InlineData("one\r\ntwo\u0000", false, "one  two")]
    [InlineData("one\r\ntwo\rthree\u0007", true, "one\ntwo\nthree")]
    public void Text_is_stored_without_control_characters(string? text, bool keepLines, string? stored) =>
        Assert.Equal(stored, CallForService.Clean(text, keepLines));

    [Fact]
    public void A_person_never_deletes_a_call() =>
        Assert.Equal("call.never-deleted", Assert.Throws<DomainException>(() => Call().SoftDelete(Guid.NewGuid())).Code);

    [Fact]
    public void Remarks_belong_to_their_call_and_are_only_kept_protected()
    {
        var call = Call();
        var remarks = CallRemarks.For(call, [1, 2, 3], Now);

        Assert.Equal((call.Id, Agency, $"CallRemarks:{call.Id:D}"), (remarks.CallId, remarks.AgencyId, CallRemarks.ProtectionContext(call.Id)));
        Assert.Throws<ArgumentException>(() => remarks.Replace([], Now));
    }

    private static Incident Report(Guid agency) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = Jurisdiction,
        AgencyId = agency,
        Details = new IncidentDetails { IncidentNum = "I-1", LocalNum = "" },
    });

    [Fact]
    public void A_link_to_a_report_says_so_once_and_only_within_the_agency()
    {
        var (call, report, officer) = (Call(), Report(Agency), Guid.NewGuid());

        var link = new CallIncidentLink(call, report, officer, Now);

        Assert.Equal((call.Id, report.Id, Agency, officer, Now), (link.CallId, link.IncidentId, link.AgencyId, link.LinkedByUserId, link.LinkedAtUtc));
        Assert.IsType<CallLinkedToIncidentDomainEvent>(Assert.Single(link.DomainEvents));
        Assert.Throws<ArgumentException>(() => new CallIncidentLink(call, Report(Guid.NewGuid()), officer, Now));
    }

    [Fact]
    public void A_test_message_ends_only_as_tested_and_names_no_record_and_a_live_one_never_ends_as_tested()
    {
        InterfaceMessage Message(bool test)
        {
            var message = InterfaceMessage.Receive(Jurisdiction, Agency, Connection, "call-for-service", 1, test, Now, null, new string('a', 64), null,
                Guid.NewGuid(), new InterfaceBatchPlace(Guid.NewGuid(), 7));
            Assert.True(message.Claim(Now, 10));
            return message;
        }

        var tested = Message(test: true);
        Assert.Throws<InvalidOperationException>(() => tested.Complete(InterfaceMessageOutcome.Stored, null, 1, Now));
        tested.Complete(InterfaceMessageOutcome.Tested, "1 call read.", 1, Now);
        Assert.Equal((InterfaceMessageOutcome.Tested, 7), (tested.Outcome, tested.BatchPosition));
        Assert.Throws<InvalidOperationException>(() => InterfaceMessageRecord.For(tested, InterfaceMessageRecord.CallForServiceType, Guid.NewGuid()));

        var live = Message(test: false);
        Assert.Throws<InvalidOperationException>(() => live.Complete(InterfaceMessageOutcome.Tested, null, 1, Now));
        Assert.Equal(live.Id, InterfaceMessageRecord.For(live, InterfaceMessageRecord.CallForServiceType, Guid.NewGuid()).MessageId);
    }
}
