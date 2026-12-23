using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Roadmap 1G.0 PR 12a, D33 and D38: one line of what left the agency and what was held back.</summary>
public sealed class InterfaceLedgerEntryTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 6, 0, 0, DateTimeKind.Utc);
    private static readonly InterfaceLedgerDestination County = new("Example County Jail", "TX1234567", InterfaceDestinationKind.Jail);

    private readonly InterfaceConnection _connection =
        InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "loopback", "County jail", Guid.NewGuid(), Now);
    private readonly Guid _record = Guid.NewGuid();

    private InterfaceLedgerEntry Withheld(params InterfaceWithheldReason[] reasons) =>
        InterfaceLedgerEntry.Withheld(_connection, County, "arrest-for-booking", 1, RestrictableRecordTypes.Arrest, _record, 4, "TX-1", reasons, Now);

    private InterfaceLedgerEntry HandedOver(IReadOnlyCollection<Guid> people) =>
        InterfaceLedgerEntry.HandedOver(_connection, County, "arrest-for-booking", 1, Guid.NewGuid(), RestrictableRecordTypes.Arrest, _record, 4, "TX-1",
            [InterfaceReleaseSubject.AdultBesideAChild], ["last-name", "offense"], people, Now);

    [Fact]
    public void A_withheld_record_keeps_each_reason_once_in_order_and_names_no_person_or_field()
    {
        var entry = Withheld(InterfaceWithheldReason.NotApproved, InterfaceWithheldReason.AboutAChild, InterfaceWithheldReason.NotApproved);

        Assert.Equal(InterfaceLedgerOutcome.Withheld, entry.Outcome);
        Assert.Equal([InterfaceWithheldReason.AboutAChild, InterfaceWithheldReason.NotApproved], entry.Reasons);
        Assert.Equal("AboutAChild,NotApproved", entry.ReasonNames);
        Assert.Empty(entry.People);
        Assert.Empty(entry.Fields);
        Assert.Empty(entry.Changes);
        Assert.Null(entry.MessageId);
        Assert.Equal((_connection.Id, _connection.AgencyId, _connection.JurisdictionId, _record, 4L, "TX-1"),
            (entry.ConnectionId, entry.AgencyId, entry.JurisdictionId, entry.RecordId, entry.RecordVersion, entry.ReleaseTable));
        Assert.Equal(("Example County Jail", "TX1234567", InterfaceDestinationKind.Jail), (entry.Party, entry.PartyOri, entry.DestinationKind));
    }

    [Fact]
    public void What_left_names_its_message_its_fields_what_was_changed_and_each_person_once()
    {
        var person = Guid.NewGuid();
        var entry = HandedOver([person, person, Guid.Empty]);

        Assert.Equal(InterfaceLedgerOutcome.NotConfirmed, entry.Outcome);
        Assert.NotNull(entry.MessageId);
        Assert.Equal(["last-name", "offense"], entry.Fields);
        Assert.Equal([InterfaceReleaseSubject.AdultBesideAChild], entry.Changes);
        Assert.Equal([person], entry.People.Select(p => p.NameId));
        Assert.All(entry.People, p => Assert.Equal(entry.Id, p.EntryId));
        Assert.Empty(entry.Reasons);
    }

    [Fact]
    public void A_line_is_repeated_only_when_something_it_says_has_changed()
    {
        var first = Withheld(InterfaceWithheldReason.AboutAChild);

        Assert.True(first.SaysTheSameAs(Withheld(InterfaceWithheldReason.AboutAChild)));
        Assert.False(first.SaysTheSameAs(Withheld(InterfaceWithheldReason.AboutAChild, InterfaceWithheldReason.NotApproved)));
        Assert.False(first.SaysTheSameAs(HandedOver([])));
        // What was sent before and is held back now is always a line of its own (D23).
        Assert.False(HandedOver([]).SaysTheSameAs(first));
        Assert.False(first.SaysTheSameAs(InterfaceLedgerEntry.Withheld(_connection, County, "arrest-for-booking", 1, RestrictableRecordTypes.Arrest,
            _record, 4, "TX-1", [InterfaceWithheldReason.AboutAChild], Now, sentBefore: true)));
        Assert.False(first.SaysTheSameAs(InterfaceLedgerEntry.Withheld(_connection, County, "arrest-for-booking", 1, RestrictableRecordTypes.Arrest,
            _record, 4, "TX-2", [InterfaceWithheldReason.AboutAChild], Now)));
        Assert.False(first.SaysTheSameAs(InterfaceLedgerEntry.Withheld(_connection, County with { Party = "Another jail" }, "arrest-for-booking", 1,
            RestrictableRecordTypes.Arrest, _record, 4, "TX-1", [InterfaceWithheldReason.AboutAChild], Now)));
    }

    [Fact]
    public void A_line_without_a_reason_a_message_or_a_known_kind_of_record_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Withheld());
        Assert.Throws<ArgumentException>(() => InterfaceLedgerEntry.Withheld(_connection, County, "arrest-for-booking", 1, "Name", _record, 1, null,
            [InterfaceWithheldReason.Deleted], Now));
        Assert.Throws<ArgumentException>(() => InterfaceLedgerEntry.HandedOver(_connection, County, "arrest-for-booking", 1, Guid.Empty,
            RestrictableRecordTypes.Arrest, _record, 1, null, [], ["last-name"], [], Now));
    }

    [Fact]
    public void The_other_systems_answer_is_written_on_the_line_and_that_it_has_it_is_the_last_word()
    {
        var entry = HandedOver([]);
        entry.Answered(InterfaceLedgerOutcome.Refused);
        Assert.Equal(InterfaceLedgerOutcome.Refused, entry.Outcome);

        // The same message handed over again, and taken; an answer to the first that comes late does not undo it.
        entry.Answered(InterfaceLedgerOutcome.Sent);
        entry.Answered(InterfaceLedgerOutcome.Refused);
        Assert.Equal(InterfaceLedgerOutcome.Sent, entry.Outcome);

        Assert.Throws<ArgumentException>(() => entry.Answered(InterfaceLedgerOutcome.NotConfirmed));
        Assert.Throws<InvalidOperationException>(() => Withheld(InterfaceWithheldReason.Deleted).Answered(InterfaceLedgerOutcome.Sent));
    }

    [Fact]
    public void Every_reason_and_every_change_fits_its_column()
    {
        var entry = Withheld(Enum.GetValues<InterfaceWithheldReason>());

        Assert.Equal(Enum.GetValues<InterfaceWithheldReason>(), entry.Reasons);
        Assert.True(entry.ReasonNames!.Length <= InterfaceLedgerEntry.ReasonsMaxLength);
        Assert.True(string.Join(',', Enum.GetNames<InterfaceReleaseSubject>()).Length <= InterfaceLedgerEntry.ReasonsMaxLength);
        Assert.All(Enum.GetValues<InterfaceWithheldReason>(), r => Assert.NotEqual("Held back", InterfaceKindLabels.Of(r)));
    }
}
