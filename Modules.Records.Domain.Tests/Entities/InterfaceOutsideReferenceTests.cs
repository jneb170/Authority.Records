using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What another system says of a record it was sent (roadmap 1G.0 PR 13b, D24).</summary>
public class InterfaceOutsideReferenceTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid First = Guid.Parse("0b7d2f3c-5a64-4e0f-8c1b-6d1f1f0e9a21"), Second = Guid.Parse("7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90");

    private static InterfaceSendState State(bool handedOver = true)
    {
        var state = InterfaceSendState.Due(InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "county-jail", "County jail", Guid.NewGuid(), Start),
            "arrest-for-booking", RestrictableRecordTypes.Arrest, Guid.NewGuid(), Start);
        if (handedOver)
        {
            Assert.True(state.Claim(3, Start));
            state.HandOver("a");
        }
        return state;
    }

    private static InterfaceOutsideReference Number(InterfaceSendState? state = null) =>
        InterfaceOutsideReference.Of(state ?? State(), InterfaceReferenceKind.BookingNumber, "26-008812", Start, First, Start.AddMinutes(1));

    [Fact]
    public void It_is_of_the_record_and_the_connection_that_was_sent_it_and_its_event_never_says_what_it_is()
    {
        var state = State();
        var reference = Number(state);

        Assert.Equal((state.JurisdictionId, state.AgencyId, state.ConnectionId, state.RecordType, state.RecordId),
            (reference.JurisdictionId, reference.AgencyId, reference.ConnectionId, reference.RecordType, reference.RecordId));
        Assert.Equal(("26-008812", Start, First, Start.AddMinutes(1)), (reference.Value, reference.AsOfUtc, reference.MessageId, reference.ReceivedUtc));
        var said = Assert.IsType<ArrestOutsideReferenceReceivedDomainEvent>(Assert.Single(reference.DomainEvents));
        Assert.Equal((state.RecordId, "BookingNumber", state.ConnectionId, First), (said.ArrestId, said.Kind, said.ConnectionId, said.MessageId));
        Assert.DoesNotContain("26-008812", said.ToString());
    }

    [Fact]
    public void Nothing_is_said_of_a_record_the_connection_was_never_sent() => Assert.Throws<ArgumentException>(() => Number(State(handedOver: false)));

    [Fact]
    public void The_newest_by_the_other_systems_own_time_holds_whichever_comes_last()
    {
        var status = InterfaceOutsideReference.Of(State(), InterfaceReferenceKind.CustodyStatus, JailCustodyStatuses.InCustody, Start, First, Start);
        status.ClearDomainEvents();

        Assert.False(status.Say(JailCustodyStatuses.NotAccepted, Start.AddSeconds(-1), Second, Start.AddHours(1)));
        Assert.False(status.Say(JailCustodyStatuses.InCustody, Start, Second, Start.AddHours(1)));
        Assert.Equal((JailCustodyStatuses.InCustody, First), (status.Value, status.MessageId));
        Assert.Empty(status.DomainEvents);

        Assert.True(status.Say(JailCustodyStatuses.Released, Start.AddHours(1), Second, Start.AddHours(2)));
        Assert.Equal((JailCustodyStatuses.Released, Second, Start.AddHours(2)), (status.Value, status.MessageId, status.ReceivedUtc));
        Assert.Single(status.DomainEvents);
        // Of two with one time, the later one to come.
        Assert.True(status.Say(JailCustodyStatuses.Transferred, Start.AddHours(1), First, Start.AddHours(3)));
    }

    [Theory]
    [InlineData("26-008812", true)]
    [InlineData("BK_1/2:3#4.5", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("QUILLFEATHER", false)]
    [InlineData("26 008812", false)]
    [InlineData("Quillfeather, M 1990", false)]
    [InlineData("26-00881\u0662", false)]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345", false)]
    public void A_booking_number_is_a_number_and_never_words(string? text, bool isNumber)
    {
        Assert.Equal(isNumber, InterfaceOutsideReference.IsNumber(text));
        if (!isNumber && text is not null)
            Assert.Throws<ArgumentException>(() => InterfaceOutsideReference.Of(State(), InterfaceReferenceKind.BookingNumber, text, Start, First, Start));
    }

    [Fact]
    public void A_custody_status_is_one_of_ours_and_only_one_says_the_person_was_never_booked()
    {
        Assert.Throws<ArgumentException>(() => InterfaceOutsideReference.Of(State(), InterfaceReferenceKind.CustodyStatus, "26-008812", Start, First, Start));
        Assert.Equal([JailCustodyStatuses.NotAccepted], JailCustodyStatuses.All.Where(s => !JailCustodyStatuses.SaysBooked(s.Code)).Select(s => s.Code));
    }

    [Fact]
    public void Nobody_deletes_it_by_itself() =>
        Assert.Equal("interface.reference.never-deleted", Assert.Throws<DomainException>(() => Number().SoftDelete(Guid.NewGuid())).Code);
}
