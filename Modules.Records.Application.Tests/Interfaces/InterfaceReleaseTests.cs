using System.Text;
using System.Text.Json;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>
/// Roadmap 1G.0 PR 12a, D18 to D20: the decision whether a record may go to a destination, fact by fact, and that it fails closed;
/// then the message a decision lets be built. The facts are given here; how they are read is
/// <c>InterfaceReleaseReadingTests</c>' (integration tests).
/// </summary>
public sealed class InterfaceReleaseTests
{
    private static readonly InterfaceReleaseTable Texas = InterfaceReleaseTable.Texas;
    private static readonly InterfaceMessageType Booking = InterfaceMessageTypes.ArrestForBooking;
    private static readonly InterfaceMaximum Everything = new([RestrictableRecordTypes.Arrest], Booking.Fields.Select(f => f.Key).ToList(), "Test.");
    private static readonly InterfaceDestination Jail = new(InterfaceDestinationKind.Jail, KeepsChildrensRecordsApart: false, CarriesOrderMark: false);

    /// <summary>A type of ours that no connector sends: one that carries victims, and one that waits for approval.</summary>
    private static readonly InterfaceMessageType WithVictims = Booking with { Key = "with-victims", CarriesVictims = true };
    private static readonly InterfaceMessageType AfterApproval = Booking with { Key = "after-approval", GoesBeforeApproval = false };

    private static readonly InterfaceReleaseFacts Plain = new()
    {
        RecordType = RestrictableRecordTypes.Arrest,
        RecordId = Guid.Parse("7f7a8a36-32c5-4bb5-9f8a-56b0a4dc6c11"),
        Deleted = false,
        AboutAChild = false,
        AgeKnown = true,
        BirthDateTellsAChild = false,
        NamesAnotherChild = false,
        RestrictedByAgency = false,
        Sealed = false,
        HeldForCourtOrder = false,
        OrderedAway = false,
        UnderNondisclosure = false,
        MarkedNondisclosed = false,
        NamesVictimWithPseudonym = false,
        NamesChildVictim = false,
        Approved = true,
    };

    private static InterfaceRelease Decide(
        InterfaceReleaseFacts facts, InterfaceDestination? to = null, InterfaceReleaseTable? table = null, InterfaceMessageType? type = null) =>
        InterfaceRelease.Decide(table ?? Texas, to ?? Jail, Everything, type ?? Booking, facts);

    [Fact]
    public void An_adults_approved_arrest_goes_to_the_jail_with_every_field()
    {
        var release = Decide(Plain);

        Assert.True(release.Sends);
        Assert.Empty(release.Withheld);
        Assert.Empty(release.Changes);
        Assert.Equal("TX-1", release.Table);
        Assert.Equal(Booking.Fields.Select(f => f.Key).Order(StringComparer.Ordinal), release.Fields.Order(StringComparer.Ordinal));
    }

    /// <summary>Each fact that holds an arrest back from a jail by itself, with the one reason it is told by.</summary>
    public static TheoryData<InterfaceReleaseFacts, InterfaceWithheldReason> HeldBackFromAJail => new()
    {
        { Plain with { Deleted = true }, InterfaceWithheldReason.Deleted },
        { Plain with { HeldForCourtOrder = true }, InterfaceWithheldReason.HeldForCourtOrder },
        { Plain with { OrderedAway = true }, InterfaceWithheldReason.HeldForCourtOrder },
        { Plain with { Sealed = true }, InterfaceWithheldReason.SealedByOrder },
        { Plain with { AboutAChild = true }, InterfaceWithheldReason.AboutAChild },
        { Plain with { AgeKnown = false }, InterfaceWithheldReason.AgeNotKnown },
        { Plain with { RestrictedByAgency = true }, InterfaceWithheldReason.RestrictedByAgency },
        // The jail carries no mark for an order of nondisclosure, so it is not told without one.
        { Plain with { UnderNondisclosure = true }, InterfaceWithheldReason.UnderNondisclosure },
    };

    [Theory]
    [MemberData(nameof(HeldBackFromAJail))]
    public void One_fact_holds_an_arrest_back_and_says_why(InterfaceReleaseFacts facts, InterfaceWithheldReason reason)
    {
        var release = Decide(facts);

        Assert.False(release.Sends);
        Assert.Equal([reason], release.Withheld);
        Assert.Empty(release.Fields);
        Assert.Empty(release.Changes);
        Assert.Throws<InvalidOperationException>(() => release.Require(Booking, RestrictableRecordTypes.Arrest, facts.RecordId));
    }

    [Fact]
    public void Every_reason_is_told_and_not_only_the_first()
    {
        var release = Decide(
            Plain with { Deleted = true, Sealed = true, AboutAChild = true, RestrictedByAgency = true, Approved = false, NamesVictimWithPseudonym = true, NamesChildVictim = true },
            type: WithVictims with { GoesBeforeApproval = false });

        Assert.Equal(
            [
                InterfaceWithheldReason.SealedByOrder, InterfaceWithheldReason.Deleted, InterfaceWithheldReason.AboutAChild,
                InterfaceWithheldReason.RestrictedByAgency, InterfaceWithheldReason.ProtectedVictim, InterfaceWithheldReason.ChildVictim,
                InterfaceWithheldReason.NotApproved,
            ],
            release.Withheld);
    }

    [Theory]
    [InlineData(InterfaceDestinationKind.OwnSystem)]
    [InlineData(InterfaceDestinationKind.Jail)]
    [InlineData(InterfaceDestinationKind.Prosecutor)]
    [InlineData(InterfaceDestinationKind.StateCrimeReporting)]
    [InlineData(InterfaceDestinationKind.StateRepository)]
    public void What_a_court_or_a_deletion_took_away_goes_nowhere(InterfaceDestinationKind kind)
    {
        var to = new InterfaceDestination(kind, KeepsChildrensRecordsApart: true, CarriesOrderMark: true);

        Assert.False(Decide(Plain with { Sealed = true }, to).Sends);
        Assert.False(Decide(Plain with { HeldForCourtOrder = true }, to).Sends);
        Assert.False(Decide(Plain with { OrderedAway = true }, to).Sends);
        Assert.False(Decide(Plain with { Deleted = true }, to).Sends);
        // The agency's own mark holds a record back from everyone but the state's crime report, which carries no names (D19).
        Assert.Equal(kind == InterfaceDestinationKind.StateCrimeReporting, Decide(Plain with { RestrictedByAgency = true }, to).Sends);
    }

    [Fact]
    public void In_a_state_with_no_table_everything_the_law_speaks_to_is_held_back_and_the_rest_goes()
    {
        InterfaceRelease InOtherState(InterfaceReleaseFacts facts, InterfaceMessageType? type = null) =>
            InterfaceRelease.Decide(null, Jail with { CarriesOrderMark = true, KeepsChildrensRecordsApart = true }, Everything, type ?? Booking, facts);

        Assert.True(InOtherState(Plain).Sends);
        Assert.Null(InOtherState(Plain).Table);
        Assert.False(InOtherState(Plain with { AboutAChild = true }).Sends);
        Assert.False(InOtherState(Plain with { AgeKnown = false }).Sends);
        Assert.False(InOtherState(Plain with { Sealed = true }).Sends);
        Assert.False(InOtherState(Plain with { NamesAnotherChild = true }).Sends);
        Assert.False(InOtherState(Plain with { UnderNondisclosure = true }).Sends);
        Assert.False(InOtherState(Plain with { NamesVictimWithPseudonym = true }, WithVictims).Sends);
        // Approval is our rule, not a state's.
        Assert.True(InOtherState(Plain with { Approved = false }).Sends);
        Assert.Equal([InterfaceWithheldReason.NotApproved], InOtherState(Plain with { Approved = false }, AfterApproval).Withheld);
    }

    [Theory]
    [InlineData(InterfaceDestinationKind.Unspecified)]
    [InlineData(InterfaceDestinationKind.ReceivesNothing)]
    [InlineData((InterfaceDestinationKind)99)]
    public void A_destination_whose_kind_is_not_known_is_sent_nothing(InterfaceDestinationKind kind)
    {
        Assert.Contains(InterfaceWithheldReason.NotCarried, Decide(Plain, new InterfaceDestination(kind, true, true)).Withheld);
        Assert.Contains(InterfaceWithheldReason.AboutAChild, Decide(Plain with { AboutAChild = true }, new InterfaceDestination(kind, true, true)).Withheld);
    }

    [Fact]
    public void A_draft_goes_only_as_a_type_that_goes_before_approval_and_only_where_the_table_lets_it()
    {
        var draft = Plain with { Approved = false };

        Assert.True(Decide(draft).Sends);
        Assert.Equal([InterfaceWithheldReason.NotApproved], Decide(draft, type: AfterApproval).Withheld);
        Assert.Equal([InterfaceWithheldReason.NotApproved],
            Decide(draft, new InterfaceDestination(InterfaceDestinationKind.Prosecutor, true, true)).Withheld);
    }

    [Fact]
    public void A_condition_the_connector_does_not_meet_holds_the_record_back()
    {
        var own = new InterfaceDestination(InterfaceDestinationKind.OwnSystem, KeepsChildrensRecordsApart: false, CarriesOrderMark: false);
        var child = Plain with { AboutAChild = true, BirthDateTellsAChild = true };

        Assert.Equal([InterfaceWithheldReason.AboutAChild], Decide(child, own).Withheld);
        Assert.True(Decide(child, own with { KeepsChildrensRecordsApart = true }).Sends);
        // It tells a child by the date of birth: with that left out, not known, or an adult's, it could not keep the record apart.
        foreach (var known in new[] { true, false })
            Assert.Equal([InterfaceWithheldReason.AboutAChild],
                Decide(child with { AgeKnown = known, BirthDateTellsAChild = false }, own with { KeepsChildrensRecordsApart = true }).Withheld);
        Assert.Equal([InterfaceWithheldReason.AboutAChild],
            InterfaceRelease.Decide(Texas, own with { KeepsChildrensRecordsApart = true }, Everything, Booking, child,
                new HashSet<string> { ArrestForBookingMessage.DateOfBirth }).Withheld);
        Assert.Equal([InterfaceWithheldReason.AgeNotKnown],
            Decide(Plain with { AgeKnown = false }, own with { KeepsChildrensRecordsApart = true }).Withheld);
        // Kept apart or not, a child's record goes to no jail.
        Assert.Equal([InterfaceWithheldReason.AboutAChild], Decide(child, Jail with { KeepsChildrensRecordsApart = true }).Withheld);

        // Nothing in the product says yet that a prosecutor takes juvenile referrals, or that a referral was made.
        Assert.False(Decide(child, new InterfaceDestination(InterfaceDestinationKind.Prosecutor, true, true)).Sends);
        Assert.False(Decide(child, new InterfaceDestination(InterfaceDestinationKind.StateRepository, true, true)).Sends);
    }

    /// <summary>
    /// The booking message has no field that tells of an order, so no connector's word sends it to another party: the mark has to be in
    /// what is sent.
    /// </summary>
    [Fact]
    public void A_record_under_an_order_of_nondisclosure_goes_to_another_party_only_with_the_orders_mark_in_the_message()
    {
        const string mark = "order-of-nondisclosure";
        var marked = Booking with
        {
            Key = "with-order-mark", OrderMarkField = mark,
            Fields = [.. Booking.Fields, new InterfaceMessageField(mark, "Under an order of nondisclosure", InterfaceFieldKind.Text)],
        };
        var maximum = Everything with { Fields = [.. Everything.Fields, mark] };
        var order = Plain with { UnderNondisclosure = true };
        InterfaceRelease To(InterfaceDestination to, InterfaceMessageType type, InterfaceMaximum most, params string[] heldBack) =>
            InterfaceRelease.Decide(Texas, to, most, type, order, heldBack.ToHashSet(StringComparer.Ordinal));

        foreach (var kind in new[] { InterfaceDestinationKind.Jail, InterfaceDestinationKind.Prosecutor, InterfaceDestinationKind.StateRepository })
        {
            var passesItOn = new InterfaceDestination(kind, KeepsChildrensRecordsApart: false, CarriesOrderMark: true);

            Assert.Null(Booking.OrderMarkField);
            Assert.Equal([InterfaceWithheldReason.UnderNondisclosure], To(passesItOn, Booking, maximum).Withheld);
            Assert.True(To(passesItOn, marked, maximum).Sends);
            Assert.Contains(mark, To(passesItOn, marked, maximum).Fields);
            // The connector does not pass it on, cannot carry it, or the agency holds it back.
            Assert.False(To(passesItOn with { CarriesOrderMark = false }, marked, maximum).Sends);
            Assert.False(To(passesItOn, marked, Everything).Sends);
            Assert.False(To(passesItOn, marked, maximum, mark).Sends);
        }

        // The agency's own system is no other party.
        Assert.True(To(new InterfaceDestination(InterfaceDestinationKind.OwnSystem, false, false), Booking, maximum).Sends);
        Assert.Contains((marked with { OrderMarkField = "no-such-field" }).FieldProblems(), p => p.Contains("order of nondisclosure", StringComparison.Ordinal));
        Assert.Empty(marked.FieldProblems());
        Assert.Contains((Booking with { BirthDateField = "no-such-field" }).FieldProblems(), p => p.Contains("date of birth", StringComparison.Ordinal));
    }

    /// <summary>
    /// Every status and disposition the register has, so a new one is decided here before it can let a record go: until then it holds.
    /// </summary>
    [Fact]
    public void Each_status_and_disposition_of_a_court_order_holds_an_arrest_back_or_is_named_here_as_one_that_does_not()
    {
        string[] ordersNothing = [CourtOrders.Noticed, CourtOrders.NoRecords, CourtOrders.CannotIdentify, CourtOrders.Withdrawn];
        foreach (var status in CourtOrders.Statuses.Append("a-later-status"))
            foreach (var disposition in CourtOrders.Dispositions.Append("a-later-disposition"))
                foreach (var retainClosed in new bool?[] { null, true, false })
                {
                    // An inspection order lets somebody see a sealed record (3.3, D19): the seal holds the record, and the order must not once it is lifted.
                    var leavesItInUse = disposition is CourtOrders.Restrict or CourtOrders.Exempt or CourtOrders.Inspect
                        || (disposition == CourtOrders.Retain && retainClosed == false);
                    Assert.Equal(!ordersNothing.Contains(status) && status != CourtOrders.Verified && !leavesItInUse,
                        ArrestForBookingReader.TakesAway(status, disposition, retainClosed, isLifted: false));
                    Assert.False(ArrestForBookingReader.TakesAway(status, disposition, retainClosed, isLifted: true));
                    Assert.Equal(!ordersNothing.Contains(status) && disposition == CourtOrders.Restrict,
                        ArrestForBookingReader.Restricts(status, disposition, isLifted: false));
                    Assert.False(ArrestForBookingReader.Restricts(status, disposition, isLifted: true));
                }
    }

    [Fact]
    public void A_victim_matters_only_to_a_message_that_carries_victims()
    {
        var facts = Plain with { NamesVictimWithPseudonym = true, NamesChildVictim = true };

        Assert.True(Decide(facts).Sends);
        Assert.Equal([InterfaceWithheldReason.ProtectedVictim, InterfaceWithheldReason.ChildVictim], Decide(facts, type: WithVictims).Withheld);
        // The prosecutor gets the real name (the owner's answer), whatever becomes of the child's cell.
        Assert.DoesNotContain(InterfaceWithheldReason.ProtectedVictim,
            Decide(facts, new InterfaceDestination(InterfaceDestinationKind.Prosecutor, false, false), type: WithVictims).Withheld);
    }

    [Fact]
    public void The_connectors_maximum_and_the_agencys_own_limit_take_fields_away_and_never_add_one()
    {
        var narrow = Everything with { Fields = Everything.Fields.Where(f => f != ArrestForBookingMessage.Race).ToList() };
        var release = InterfaceRelease.Decide(Texas, Jail, narrow, Booking, Plain,
            new HashSet<string> { ArrestForBookingMessage.LicenseNumber, "a-field-no-message-has" });

        Assert.True(release.Sends);
        Assert.Equal(Booking.Fields.Count - 2, release.Fields.Count);
        Assert.DoesNotContain(ArrestForBookingMessage.Race, release.Fields);
        Assert.DoesNotContain(ArrestForBookingMessage.LicenseNumber, release.Fields);
    }

    [Fact]
    public void A_connector_that_does_not_carry_the_record_or_a_field_it_must_have_is_sent_nothing()
    {
        Assert.Equal([InterfaceWithheldReason.NotCarried],
            InterfaceRelease.Decide(Texas, Jail, Everything with { RecordKinds = [] }, Booking, Plain).Withheld);
        Assert.Equal([InterfaceWithheldReason.NotCarried],
            InterfaceRelease.Decide(Texas, Jail, Everything, Booking, Plain, new HashSet<string> { ArrestForBookingMessage.LastName }).Withheld);
    }

    [Fact]
    public void A_type_about_no_record_and_a_record_of_another_kind_have_no_decision()
    {
        Assert.Throws<ArgumentException>(() => Decide(Plain, type: InterfaceMessageTypes.LoopbackTest));
        Assert.Throws<ArgumentException>(() => Decide(Plain with { RecordType = RestrictableRecordTypes.Incident }));
    }

    private static ArrestForBookingSource Source(Dictionary<string, object?>? more = null)
    {
        var values = new Dictionary<string, object?>
        {
            [ArrestForBookingMessage.Agency] = "Pecan Grove Police Department",
            [ArrestForBookingMessage.ArrestNumber] = "AR-26-0007",
            [ArrestForBookingMessage.ArrestedOn] = new DateOnly(2026, 12, 20),
            [ArrestForBookingMessage.ArrestedAt] = new DateTimeOffset(2026, 12, 20, 22, 15, 0, TimeSpan.FromHours(-6)),
            [ArrestForBookingMessage.LastName] = "  Quillfeather ",
            [ArrestForBookingMessage.MiddleName] = "   ",
            [ArrestForBookingMessage.Height] = 70,
            [ArrestForBookingMessage.LicenseNumber] = "TX-0001",
        };
        foreach (var (key, value) in more ?? [])
            values[key] = value;
        return new ArrestForBookingSource(Plain.RecordId, 7, values,
            [new Dictionary<string, object?> { [ArrestForBookingMessage.ChargeSequence] = 1, [ArrestForBookingMessage.Offense] = "Burglary of a habitation" }],
            [Guid.Parse("1f0a8a36-32c5-4bb5-9f8a-56b0a4dc6c12")]);
    }

    [Fact]
    public void The_message_says_what_was_let_go_in_our_words_and_the_same_record_makes_the_same_bytes()
    {
        var release = InterfaceRelease.Decide(Texas, Jail, Everything, Booking, Plain, new HashSet<string> { ArrestForBookingMessage.LicenseNumber });
        var message = ArrestForBookingMessage.Build(release, Source());

        Assert.Equal(
            """{"message-type":"arrest-for-booking","message-version":1,"agency":"Pecan Grove Police Department","arrest-number":"AR-26-0007","arrested-on":"2026-12-20","arrested-at":"2026-12-20T22:15:00-06:00","last-name":"Quillfeather","height-inches":70,"charges":[{"charge-sequence":1,"offense":"Burglary of a habitation"}]}""",
            Encoding.UTF8.GetString(message.Content.Span));
        Assert.Equal(["agency", "arrest-number", "arrested-on", "arrested-at", "last-name", "height-inches", "charge-sequence", "offense"], message.Fields);
        Assert.Equal((Plain.RecordId, 7L), (message.RecordId, message.RecordVersion));
        Assert.Single(message.PeopleNameIds);
        Assert.Equal(message.Content.ToArray(), ArrestForBookingMessage.Build(release, Source()).Content.ToArray());
        // What a log line may quote says nothing of the person.
        Assert.DoesNotContain("Quillfeather", message.ToString());
        Assert.DoesNotContain("Quillfeather", Source().ToString());
    }

    [Fact]
    public void Nothing_is_built_from_a_decision_that_withholds_or_from_another_records()
    {
        Assert.Throws<InvalidOperationException>(() => ArrestForBookingMessage.Build(Decide(Plain with { AboutAChild = true }), Source()));
        Assert.Throws<InvalidOperationException>(() => ArrestForBookingMessage.Build(Decide(Plain with { RecordId = Guid.NewGuid() }), Source()));
        Assert.Throws<InvalidOperationException>(() => ArrestForBookingMessage.Build(Decide(Plain, type: AfterApproval), Source()));
    }

    [Fact]
    public void A_message_without_a_field_it_must_have_is_not_built()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ArrestForBookingMessage.Build(Decide(Plain), Source(new() { [ArrestForBookingMessage.LastName] = " " })));
        Assert.Contains(ArrestForBookingMessage.LastName, error.Message);
    }

    /// <summary>
    /// The other party builds from <c>Documents/interface-contracts/signed-https.md</c> and nothing else (roadmap 1G.0 PR 13): each field with whether it is always there and what it
    /// holds, and a sample that is the message as it is built.
    /// </summary>
    [Fact]
    public void The_contract_lists_every_field_of_the_booking_message_and_its_sample_is_one_as_it_is_built()
    {
        string[] dates = [ArrestForBookingMessage.ArrestedOn, ArrestForBookingMessage.DateOfBirth, ArrestForBookingMessage.OffenseDate];
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot(), "Documents", "interface-contracts", "signed-https.md")).ReplaceLineEndings("\n");
        var section = contract[contract.IndexOf("## The booking message", StringComparison.Ordinal)..contract.IndexOf("## The cancel message", StringComparison.Ordinal)];
        Assert.Equal(
            Booking.Fields.Select(f => $"| `{(f.List is null ? "" : f.List + "[].")}{f.Key}` | {(f.Required ? "yes" : "no")} | {HoldsOf(f)} | {f.Name} |"),
            section.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal)));

        var sample = section[(section.IndexOf("```json\n", StringComparison.Ordinal) + 8)..section.LastIndexOf("\n```", StringComparison.Ordinal)];
        using var read = JsonDocument.Parse(sample);
        var charge = Assert.Single(read.RootElement.GetProperty(ArrestForBookingMessage.ChargeList).EnumerateArray());
        var source = Source(ValuesOf(read.RootElement, null)) with { Charges = [ValuesOf(charge, ArrestForBookingMessage.ChargeList)] };
        var built = ArrestForBookingMessage.Build(Decide(Plain), source);
        Assert.Equal(Booking.Fields.Select(f => f.Key), built.Fields); // every one has a value in it
        Assert.Equal(JsonSerializer.Serialize(read.RootElement), Encoding.UTF8.GetString(built.Content.Span));

        string HoldsOf(InterfaceMessageField field) => field.Kind switch
        {
            InterfaceFieldKind.WholeNumber => "whole number",
            InterfaceFieldKind.Instant => "date and time",
            _ => dates.Contains(field.Key) ? "date" : "text",
        };

        // As the reader gives them to the builder.
        Dictionary<string, object?> ValuesOf(JsonElement of, string? list) => Booking.Fields.Where(f => f.List == list).ToDictionary(f => f.Key, object? (f) => HoldsOf(f) switch
        {
            "whole number" => of.GetProperty(f.Key).GetInt32(),
            "date and time" => of.GetProperty(f.Key).GetDateTimeOffset(),
            "date" => DateOnly.ParseExact(of.GetProperty(f.Key).GetString()!, "yyyy-MM-dd"),
            _ => of.GetProperty(f.Key).GetString(),
        });
    }

    private static string RepositoryRoot()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Authority.Records.sln")))
            at = at.Parent ?? throw new InvalidOperationException("The repository's root was not found.");
        return at.FullName;
    }

    /// <summary>What D19 says a jail is never sent has no field, by name: a later version that adds one is a decision, not a slip.</summary>
    [Fact]
    public void The_booking_message_has_no_field_for_a_victim_a_narrative_or_what_leads_to_one()
    {
        string[] never = ["victim", "witness", "narrative", "incident", "family", "social", "ssn", "phone", "address", "location", "fbi", "sid", "citizen", "photo", "pseudonym"];

        Assert.All(Booking.Fields, f => Assert.DoesNotContain(never, w => f.Key.Contains(w, StringComparison.OrdinalIgnoreCase) || f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
        Assert.False(Booking.CarriesVictims);
    }

    [Fact]
    public void The_message_is_valid_json_whatever_was_typed()
    {
        var message = ArrestForBookingMessage.Build(Decide(Plain), Source(new() { [ArrestForBookingMessage.LastName] = "O\"Brien</script>\u2028" }));

        using var read = JsonDocument.Parse(message.Content);
        Assert.Equal("O\"Brien</script>", read.RootElement.GetProperty("last-name").GetString()!.Trim());
    }
}
