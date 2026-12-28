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
