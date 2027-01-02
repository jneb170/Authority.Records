using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>A carried-out order of nondisclosure and its lift (roadmap 1.20 PR 6b, D15, D20, D29).</summary>
public class CourtOrderLiftTests
{
    private const string Vacated = "Order of 14 November 2026 vacating the order of nondisclosure";

    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static CourtOrder Confirmed(string kind = CourtOrderKinds.TexasNondisclosure)
    {
        var order = CourtOrder.Log(Jurisdiction, Agency, 2026, 12, CourtOrderKinds.FindAny(kind)!,
            new CourtOrderDetails("County Court", "ND-1", "Example", Today.AddDays(-40), Today.AddDays(-5), "Jane Q. Example", null, null, false),
            new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
            [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, Today, Clerk, Now);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, order.Effect, null, null, null, Clerk, Now, instruction: "Adviser: go on.");
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        return order;
    }

    private static Dictionary<Guid, CourtOrderLineRemoval> Done(CourtOrder order) =>
        order.ScopeLines.ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false));

    private static CourtOrder CarriedOut(string kind = CourtOrderKinds.TexasNondisclosure)
    {
        var order = Confirmed(kind);
        order.CarryOut(order.ScopeVersion, Today, Done(order), filesToDelete: false, Supervisor, Now);
        order.ClearDomainEvents();
        return order;
    }

    [Fact]
    public void A_line_that_restricts_needs_its_journal_entry()
    {
        var order = Confirmed();
        Assert.Throws<InvalidOperationException>(() =>
            order.CarryOut(order.ScopeVersion, Today, new Dictionary<Guid, CourtOrderLineRemoval>(), filesToDelete: false, Supervisor, Now));
    }

    [Fact]
    public void One_person_asks_and_another_confirms()
    {
        var order = CarriedOut();
        var shown = order.ContentVersion;

        order.AskLift($" {Vacated} ", Clerk, Now);

        Assert.False(order.IsLifted);
        Assert.Equal((Vacated, Clerk, Now), (order.Lift!.Authority, order.Lift.AskedByUserId, order.Lift.AskedAtUtc));
        Assert.NotEqual(shown, order.ContentVersion);
        Assert.Equal("court-order.second-person", Code(() => order.ConfirmLift(Clerk, true, Guid.NewGuid(), Now)));
        var entry = Guid.NewGuid();
        order.ConfirmLift(Supervisor, true, entry, Now.AddHours(1));
        Assert.True(order.IsLifted);
        Assert.Equal((Supervisor, Now.AddHours(1), entry), (order.Lift.ConfirmedByUserId, order.Lift.ConfirmedAtUtc, order.Lift.JournalEntryId));
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        // What the events say names no record, and does not repeat what was typed.
        Assert.Equal(2, order.DomainEvents.Count);
        Assert.All(order.DomainEvents, e => Assert.DoesNotContain("vacating", e.ToString()!, StringComparison.OrdinalIgnoreCase));

        Assert.Equal("court-order.status", Code(() => order.AskLift(Vacated, Clerk, Now)));
        Assert.Equal("court-order.status", Code(order.CancelLift));
        Assert.Equal("court-order.status", Code(() => order.ConfirmLift(Supervisor, true, entry, Now)));
    }

    [Fact]
    public void The_same_person_may_confirm_where_the_agency_says_so()
    {
        var order = CarriedOut();
        order.AskLift(Vacated, Clerk, Now);
        order.ConfirmLift(Clerk, anotherUserRequired: false, Guid.NewGuid(), Now);
        Assert.True(order.IsLifted);
    }

    [Fact]
    public void Asked_again_it_takes_the_place_of_the_one_that_waits_and_it_can_be_taken_back()
    {
        var order = CarriedOut();
        Assert.Equal("court-order.status", Code(order.CancelLift));
        order.AskLift("Another order", Clerk, Now);
        order.AskLift(Vacated, Supervisor, Now.AddHours(1));
        Assert.Equal((Vacated, Supervisor), (order.Lift!.Authority, order.Lift.AskedByUserId));
        Assert.Equal("court-order.second-person", Code(() => order.EnsureLiftCanBeConfirmed(Supervisor, true)));
        order.CancelLift();
        Assert.Null(order.Lift);
        Assert.Equal("court-order.status", Code(() => order.EnsureLiftCanBeConfirmed(Supervisor, true)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void It_cites_the_later_order(string authority) =>
        Assert.Equal(CourtOrders.LiftAuthorityCode, Code(() => CarriedOut().AskLift(authority, Clerk, Now)));

    [Fact]
    public void A_long_citation_is_refused() =>
        Assert.Equal(CourtOrders.LiftAuthorityCode, Code(() => CarriedOut().AskLift(new string('a', CourtOrders.LiftAuthorityMaxLength + 1), Clerk, Now)));

    [Fact]
    public void Only_a_carried_out_order_that_marks_its_records_is_lifted()
    {
        Assert.Equal("court-order.status", Code(() => Confirmed().AskLift(Vacated, Clerk, Now)));
        Assert.Equal("court-order.status", Code(() => CarriedOut(CourtOrderKinds.TexasExpunction).AskLift(Vacated, Clerk, Now)));
    }

    /// <summary>An order that sealed, with what its line kept of a name (roadmap 1.20 PR 7b-2; B7, B11).</summary>
    private static (CourtOrder Order, Guid Name) Sealed(string? kept = "730114KB6")
    {
        var order = CourtOrder.Log(Jurisdiction, Agency, 2026, 13, CourtOrderKinds.FindAny(CourtOrderKinds.TexasJuvenileSealing)!,
            new CourtOrderDetails("County Court", "JS-1", "Example", Today.AddDays(-40), Today.AddDays(-5), "Jane Q. Example", null, null, false),
            new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
            [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, Today, Clerk, Now);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Seal, null, null, null, Clerk, Now, instruction: "Adviser: go on.");
        var name = Guid.NewGuid();
        if (kept is not null)
            order.DecideNameFields(order.ScopeLines[0].Id, [new CourtOrderNameFieldChoice(name, CourtOrders.NameFbiNumber, new string('a', CourtOrders.DigestLength), Clear: true)]);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        var cleared = kept is null ? null : new[] { new CourtOrderClearedNameField(name, CourtOrders.NameFbiNumber, kept) };
        order.CarryOut(order.ScopeVersion, Today, order.ScopeLines.ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false, WasSealed: true, cleared)),
            filesToDelete: false, Supervisor, Now);
        order.ClearDomainEvents();
        return (order, name);
    }

    [Fact]
    public void An_order_that_sealed_is_lifted_like_one_of_nondisclosure_and_its_lines_keep_nothing_of_a_name_afterwards()
    {
        var (order, _) = Sealed();
        Assert.Single(order.ScopeLines[0].NameFields);
        order.AskLift(Vacated, Clerk, Now);
        Assert.Equal("court-order.second-person", Code(() => order.ConfirmLift(Clerk, anotherUserRequired: true, Guid.NewGuid(), Now)));
        Assert.Single(order.ScopeLines[0].NameFields); // nothing is given up before the lift takes effect

        order.ConfirmLift(Supervisor, anotherUserRequired: true, Guid.NewGuid(), Now);

        Assert.True(order.IsLifted);
        Assert.Empty(order.ScopeLines[0].NameFields);
        Assert.True(order.ScopeLines[0].WasSealed); // that the line sealed stays said
        Assert.Equal("court-order.status", Code(() => order.AskLift(Vacated, Clerk, Now)));
    }

    [Fact]
    public void An_order_in_force_takes_over_what_a_lifted_one_kept_in_the_place_of_an_older_value_of_that_field()
    {
        var (order, name) = Sealed(kept: null);
        var line = order.ScopeLines[0].Id;

        order.KeepNameField(line, name, CourtOrders.NameFbiNumber, "730114KB6");
        var kept = Assert.Single(order.ScopeLines[0].NameFields);
        Assert.Equal((name, CourtOrders.NameFbiNumber, "730114KB6", true, string.Empty), (kept.NameId, kept.Field, kept.Kept, kept.Clear, kept.Digest));
        Assert.Single(order.DomainEvents);

        // One given later is the later one: whoever gives it asks that first (CourtOrderNameFieldReading.KeptAsync).
        order.KeepNameField(line, name, CourtOrders.NameFbiNumber, "881200PA4");
        Assert.Equal("881200PA4", Assert.Single(order.ScopeLines[0].NameFields).Kept);
        order.KeepNameField(line, name, CourtOrders.NameLocalNumber, "L-4471");
        Assert.Equal(new[] { "881200PA4", "L-4471" }, order.ScopeLines[0].NameFields.Select(f => f.Kept));

        Assert.Throws<InvalidOperationException>(() => order.KeepNameField(Guid.NewGuid(), name, CourtOrders.NameFbiNumber, "1"));
        Assert.Throws<InvalidOperationException>(() => order.KeepNameField(line, name, "DateOfBirth", "1"));
        Assert.Throws<InvalidOperationException>(() => order.KeepNameField(line, name, CourtOrders.NameFbiNumber, ""));
        Assert.Throws<InvalidOperationException>(() => CarriedOut().KeepNameField(line, name, CourtOrders.NameFbiNumber, "1"));
        var (lifted, _) = Sealed();
        lifted.AskLift(Vacated, Clerk, Now);
        lifted.ConfirmLift(Supervisor, true, Guid.NewGuid(), Now);
        Assert.Throws<InvalidOperationException>(() => lifted.KeepNameField(lifted.ScopeLines[0].Id, name, CourtOrders.NameFbiNumber, "1"));
    }

    /// <summary>Of a field whose past values alone are closed, the line says that there are some, and nothing of them (roadmap 1.29, D16).</summary>
    [Fact]
    public void An_order_in_force_takes_over_past_values_by_naming_the_field_once_and_loses_nothing_that_it_keeps()
    {
        var (order, name) = Sealed(kept: null);
        var line = order.ScopeLines[0].Id;

        order.TakeOverPastValues(line, name, CourtOrders.NameFbiNumber);
        Assert.Equal((name, CourtOrders.NameFbiNumber, null, true), Assert.Single(order.ScopeLines[0].NameFields.Select(f => (f.NameId, f.Field, f.Kept, f.Clear))));
        Assert.Single(order.DomainEvents);
        order.TakeOverPastValues(line, name, CourtOrders.NameFbiNumber);
        Assert.Single(order.DomainEvents); // it said so already

        // The value that the field held goes to the row that is there, and stays when more past values come.
        order.KeepNameField(line, name, CourtOrders.NameFbiNumber, "730114KB6");
        order.TakeOverPastValues(line, name, CourtOrders.NameFbiNumber);
        Assert.Equal("730114KB6", Assert.Single(order.ScopeLines[0].NameFields).Kept);

        Assert.Throws<InvalidOperationException>(() => order.TakeOverPastValues(Guid.NewGuid(), name, CourtOrders.NameFbiNumber));
        Assert.Throws<InvalidOperationException>(() => order.TakeOverPastValues(line, name, "DateOfBirth"));
        Assert.Throws<InvalidOperationException>(() => CarriedOut().TakeOverPastValues(line, name, CourtOrders.NameFbiNumber));
    }

    /// <summary>The check after a restore never lifts a seal by the journal's word (B6): a custodian of records does, again.</summary>
    [Fact]
    public void An_order_that_sealed_is_never_lifted_or_carried_out_again_as_an_order_of_nondisclosure_is()
    {
        var (order, _) = Sealed();
        Assert.Throws<InvalidOperationException>(() => order.LiftAgain(Now, Guid.NewGuid()));
        Assert.False(order.IsLifted);
        Assert.Throws<InvalidOperationException>(() => Confirmed(CourtOrderKinds.TexasJuvenileSealing).MarkAgain([], Now));
    }

    [Fact]
    public void After_a_restore_an_order_that_seals_is_carried_out_again_by_the_journal_and_a_line_that_exempts_stays()
    {
        var order = Confirmed(CourtOrderKinds.TexasJuvenileSealing);
        var kept = Assert.Single(order.ScopeLines);
        order.ReopenScope();
        order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 43, CourtOrders.Exempt, null, "A record of the kind the law exempts.", null, Clerk, Now);
        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 42, CourtOrders.Seal, null, null, null, Clerk, Now); // the journal does not say that it was sealed
        var (name, contact) = (Guid.NewGuid(), Guid.NewGuid());
        CourtOrderMarkedLine[] lines =
        [
            new(kept.Id, CourtOrders.ArrestRecord, kept.RecordId, null,
                new CourtOrderLineRemoval(Guid.NewGuid(), WasRestricted: true, WasSealed: true, [new CourtOrderClearedNameField(name, CourtOrders.NameFbiNumber, "730114KB6")]),
                CourtOrders.Seal),
            new(Guid.NewGuid(), CourtOrders.FieldContactRecord, contact, null, new CourtOrderLineRemoval(Guid.NewGuid(), false, WasSealed: true), CourtOrders.Seal),
        ];
        Assert.Throws<InvalidOperationException>(() => order.SealAgain([], Now));
        Assert.Throws<InvalidOperationException>(() => order.SealAgain([lines[0] with { Disposition = CourtOrders.Restrict }], Now));

        order.SealAgain(lines, Now);

        Assert.Equal((CourtOrders.CarriedOut, Now, false), (order.Status, order.CarriedOutAtUtc, order.IsLifted));
        Assert.Equal(new[] { CourtOrders.ArrestRecord, CourtOrders.FieldContactRecord, CourtOrders.IncidentRecord }, order.ScopeLines.Select(l => l.RecordType).Order());
        var again = order.ScopeLines.Single(l => l.Id == kept.Id);
        Assert.Equal((CourtOrders.Seal, true, true, lines[0].Marked.JournalEntryId), (again.Disposition, again.WasSealed, again.WasRestricted, again.JournalEntryId));
        Assert.Equal((name, CourtOrders.NameFbiNumber, "730114KB6"), Assert.Single(again.NameFields.Select(f => (f.NameId, f.Field, f.Kept))));
        Assert.True(order.ScopeLines.Single(l => l.RecordId == contact) is { Disposition: CourtOrders.Seal, WasSealed: true, DoneAtUtc: not null });
        Assert.True(order.ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord) is { Disposition: CourtOrders.Exempt, JournalEntryId: null, DoneAtUtc: not null });
        Assert.Throws<InvalidOperationException>(() => order.SealAgain(lines, Now)); // once
        Assert.Throws<InvalidOperationException>(() => Confirmed().SealAgain(lines, Now)); // an order of nondisclosure seals nothing

        // An order the backup does not have is written again with the lines that sealed.
        var written = CourtOrder.WriteAgain(Guid.NewGuid(), Jurisdiction, Agency, 2026, 14, CourtOrderKinds.FindAny(CourtOrderKinds.TexasJuvenileSealing)!, lines, Now);
        Assert.Equal((CourtOrders.Seal, CourtOrders.CarriedOut, 2), (written.Effect, written.Status, written.ScopeLines.Count));
        Assert.All(written.ScopeLines, l => Assert.True(l is { Disposition: CourtOrders.Seal, WasSealed: true }));
        Assert.Equal("730114KB6", Assert.Single(written.ScopeLines.Single(l => l.Id == kept.Id).NameFields).Kept);
        Assert.Throws<ArgumentException>(() =>
            CourtOrder.WriteAgain(Guid.NewGuid(), Jurisdiction, Agency, 2026, 14, CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!, lines, Now));
    }

    [Fact]
    public void A_lift_that_a_restored_backup_lost_is_noted_on_an_order_that_sealed_and_waits_until_somebody_asks_and_another_confirms()
    {
        var (order, _) = Sealed();
        var said = Guid.NewGuid();
        Assert.True(order.NoteLiftToRepeat(said));
        Assert.False(order.NoteLiftToRepeat(said)); // said once
        Assert.True(order is { IsLiftToRepeat: true, IsLifted: false });
        Assert.Single(order.ScopeLines[0].NameFields); // nothing is given back on the journal's word

        // Nothing waits to be confirmed: nobody has asked, by the paper.
        Assert.Equal("court-order.status", Code(() => order.ConfirmLift(Supervisor, anotherUserRequired: true, Guid.NewGuid(), Now)));
        Assert.Equal("court-order.status", Code(order.CancelLift));
        order.AskLift(Vacated, Clerk, Now);
        order.CancelLift();
        Assert.True(order is { IsLiftToRepeat: true, Lift: { Authority: null, AskedAtUtc: null, AskedByUserId: null } });
        Assert.Equal(said, order.Lift!.JournalEntryId);

        order.AskLift(Vacated, Clerk, Now);
        var entry = Guid.NewGuid();
        order.ConfirmLift(Supervisor, anotherUserRequired: true, entry, Now);
        Assert.True(order is { IsLifted: true, IsLiftToRepeat: false });
        Assert.Equal(entry, order.Lift.JournalEntryId);
        Assert.Throws<InvalidOperationException>(() => order.NoteLiftToRepeat(Guid.NewGuid()));

        // Only of an order that sealed: one of nondisclosure is lifted again by the check itself.
        var restricted = Confirmed();
        restricted.CarryOut(restricted.ScopeVersion, Today, Done(restricted), filesToDelete: false, Supervisor, Now);
        Assert.Throws<InvalidOperationException>(() => restricted.NoteLiftToRepeat(Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => Confirmed(CourtOrderKinds.TexasJuvenileSealing).NoteLiftToRepeat(Guid.NewGuid())); // not carried out
    }

    [Fact]
    public void After_a_restore_it_is_carried_out_and_lifted_again_as_the_journal_says()
    {
        var order = Confirmed();
        var kept = Assert.Single(order.ScopeLines);
        order.ReopenScope();
        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 42, CourtOrders.Restrict, null, null, null, Clerk, Now); // decided after the backup not to be on it
        order.Hold(CourtOrders.AdviserReview, null, Clerk, Now);
        Assert.Throws<InvalidOperationException>(() => order.LiftAgain(Now, Guid.NewGuid())); // not carried out
        CourtOrderMarkedLine[] lines =
        [
            new(kept.Id, CourtOrders.ArrestRecord, kept.RecordId, null, new CourtOrderLineRemoval(Guid.NewGuid(), WasRestricted: true)),
            new(Guid.NewGuid(), CourtOrders.IncidentRecord, Guid.NewGuid(), Guid.NewGuid(), new CourtOrderLineRemoval(Guid.NewGuid(), false)),
        ];
        Assert.Throws<InvalidOperationException>(() => order.MarkAgain([], Now));
        order.MarkAgain(lines, Now);
        Assert.Equal((CourtOrders.CarriedOut, Now, false), (order.Status, order.CarriedOutAtUtc, order.IsOnHold));
        Assert.Equal(lines.Select(l => (l.LineId, l.RecordId, l.PersonNameId, (Guid?)l.Marked.JournalEntryId, l.Marked.WasRestricted, (DateTime?)Now)),
            order.ScopeLines.Select(l => (l.Id, l.RecordId, l.PersonNameId, l.JournalEntryId, l.WasRestricted, l.DoneAtUtc)));
        Assert.Equal(41, order.ScopeLines[0].RecordNumber); // what the backup knew of the line stays
        Assert.Throws<InvalidOperationException>(() => order.MarkAgain(lines, Now)); // once
        Assert.Throws<InvalidOperationException>(() => Confirmed(CourtOrderKinds.TexasExpunction).MarkAgain(lines, Now));

        var entry = Guid.NewGuid();
        order.LiftAgain(Now.AddDays(2), entry);

        Assert.True(order.IsLifted);
        Assert.Equal((null, null, Now.AddDays(2), entry), (order.Lift!.Authority, order.Lift.ConfirmedByUserId, order.Lift.ConfirmedAtUtc, order.Lift.JournalEntryId));
        Assert.Throws<InvalidOperationException>(() => order.LiftAgain(Now, entry));
        Assert.Throws<InvalidOperationException>(() => CarriedOut(CourtOrderKinds.TexasExpunction).LiftAgain(Now, entry));
    }

    [Fact]
    public void An_order_written_again_has_its_number_and_its_lines_and_can_be_lifted()
    {
        var (id, record, person, entry) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var kind = CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!;
        CourtOrderMarkedLine[] lines = [new(Guid.NewGuid(), CourtOrders.IncidentRecord, record, person, new CourtOrderLineRemoval(entry, WasRestricted: true))];

        var order = CourtOrder.WriteAgain(id, Jurisdiction, Agency, 2026, 12, kind, lines, Now);

        Assert.Equal((id, 2026, 12L, kind.Code, CourtOrders.Restrict, CourtOrders.CarriedOut, Now),
            (order.Id, order.Year, order.Number, order.KindCode, order.Effect, order.Status, order.CarriedOutAtUtc));
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((lines[0].LineId, record, CourtOrders.Restrict, person, entry, true, Now),
            (line.Id, line.RecordId, line.Disposition, line.PersonNameId, line.JournalEntryId, line.WasRestricted, line.DoneAtUtc));
        order.AskLift(Vacated, Clerk, Now);
        order.ConfirmLift(Supervisor, true, Guid.NewGuid(), Now);

        Assert.Throws<ArgumentException>(() => CourtOrder.WriteAgain(id, Jurisdiction, Agency, 2026, 12, kind, [], Now));
        Assert.Throws<ArgumentException>(() =>
            CourtOrder.WriteAgain(id, Jurisdiction, Agency, 2026, 12, CourtOrderKinds.FindAny(CourtOrderKinds.TexasExpunction)!, lines, Now));
    }
}
