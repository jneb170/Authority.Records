using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The inspection order (roadmap 1.20 PR 7c; 3.3 D19, amendment B12): what it must say, and its three steps by a custodian of records.</summary>
public class CourtOrderInspectionTests
{
    private const string Inspector = "Example County District Attorney";
    private const string Purpose = "Review before the hearing of 14 January 2027";

    private static readonly Guid Custodian = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 28, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static readonly HashSet<Guid> NothingSealed = [];

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static CourtOrderInspectionDetails Details(string kind = CourtOrderKinds.TexasProsecutor, DateOnly? endsOn = null, string? releasedTo = null) =>
        new(kind, Inspector, Purpose, endsOn ?? Today.AddDays(30), releasedTo);

    private static CourtOrder Logged(
        CourtOrderInspectionDetails? details, string kind = CourtOrderKinds.TexasJuvenileInspection, bool received = true, string? authority = null) =>
        CourtOrder.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 7, CourtOrderKinds.FindAny(kind)!,
            new CourtOrderDetails("County Court", "JV-1", "Example", Today.AddDays(-10), null, "Jane Q. Example", null, authority, false),
            received ? new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail) : null, null, [], 30, Today, Custodian, Now, details);

    private static CourtOrder Opened(CourtOrderInspectionDetails? details = null)
    {
        var order = Logged(details ?? Details());
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        order.OpenInspection(order.ScopeVersion, Today, Custodian, Now);
        return order;
    }

    [Fact]
    public void It_says_whom_it_lets_see_the_records_why_and_until_when()
    {
        var order = Logged(Details(releasedTo: "  The petitioner  "));

        Assert.True(order is { IsInspection: true, Status: CourtOrders.Received, Effect: CourtOrders.Inspect });
        Assert.Equal((CourtOrderKinds.TexasProsecutor, Inspector, Purpose, (DateOnly?)Today.AddDays(30), "The petitioner"),
            (order.InspectorKind, order.InspectorName, order.InspectionPurpose, order.InspectionEndsOn, order.InspectionReleasedTo));
        // What was typed from the order is in no event (D25).
        Assert.All(order.DomainEvents, e => Assert.DoesNotContain("Example County", JsonSerializer.Serialize(e, e.GetType())));

        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(null)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details(CourtOrderKinds.CriminalJusticeInspector))));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details() with { InspectorName = " " })));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details() with { Purpose = null })));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details() with { EndsOn = null })));
        // No other kind of order names an inspector.
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details(), CourtOrderKinds.TexasJuvenileSealing)));
    }

    [Fact]
    public void Whom_the_paper_goes_to_decides_whether_the_copy_is_for_a_criminal_justice_agency()
    {
        Assert.True(Logged(Details(CourtOrderKinds.TexasNamedPerson)).InspectionCopyIsPrivate);
        Assert.False(Logged(Details()).InspectionCopyIsPrivate);
        Assert.False(Logged(Details(CourtOrderKinds.TexasCourtOrDepartment)).InspectionCopyIsPrivate);
        const string law = "Example Code sec. 1";
        Assert.True(Logged(Details(CourtOrderKinds.PrivateInspector), CourtOrderKinds.GenericInspect, authority: law).InspectionCopyIsPrivate);
        Assert.False(Logged(Details(CourtOrderKinds.CriminalJusticeInspector), CourtOrderKinds.GenericInspect, authority: law).InspectionCopyIsPrivate);
        Assert.False(Logged(null, CourtOrderKinds.TexasJuvenileSealing).InspectionCopyIsPrivate);
    }

    [Fact]
    public void A_copy_released_to_a_petitioner_is_for_a_criminal_justice_agency_only_where_the_inspector_is_the_petitioner()
    {
        // Nothing says what else a petitioner is, so a release to anybody but the prosecutor who inspected the records takes the narrower copy.
        Assert.True(Logged(Details(releasedTo: "The petitioner")).InspectionCopyIsPrivate);
        Assert.False(Logged(Details(releasedTo: $"  {Inspector.ToUpperInvariant()} ")).InspectionCopyIsPrivate);
        // Naming a private inspector as the petitioner makes nobody a criminal justice agency.
        Assert.True(Logged(Details(CourtOrderKinds.TexasNamedPerson, releasedTo: Inspector)).InspectionCopyIsPrivate);

        var order = Opened();
        order.SetInspection(Details(releasedTo: "The petitioner"));
        Assert.True(order.InspectionCopyIsPrivate);
    }

    [Fact]
    public void Each_print_keeps_whom_the_order_named_when_it_was_made()
    {
        var order = Opened(Details(CourtOrderKinds.TexasCourtOrDepartment, Today.AddDays(5)));
        var line = order.ScopeLines.Single().Id;
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var shown = order.ContentVersion;
        order.AddInspectionPrint(line, first, Today);
        // The order's own row changes with the print, so a correction or a close saved at the same moment refuses one of the two.
        Assert.NotEqual(shown, order.ContentVersion);

        order.SetInspection(new(CourtOrderKinds.TexasProsecutor, "Another prosecutor", "The appeal", Today.AddDays(9), "Another prosecutor"));
        order.AddInspectionPrint(line, second, Today.AddDays(6));

        Assert.Equal((line, CourtOrderKinds.TexasCourtOrDepartment, Inspector, Purpose, Today.AddDays(5), (string?)null), Said(first));
        Assert.Equal((line, CourtOrderKinds.TexasProsecutor, "Another prosecutor", "The appeal", Today.AddDays(9), "Another prosecutor"), Said(second));
        Assert.Equal(CourtOrders.InspectionEndedCode, Code(() => order.AddInspectionPrint(line, Guid.NewGuid(), Today.AddDays(10))));
        order.CloseInspection(null, Custodian, Now);
        Assert.Equal("court-order.status", Code(() => order.AddInspectionPrint(line, Guid.NewGuid(), Today)));
        Assert.Equal(2, order.InspectionPrints.Count);

        (Guid, string, string, string, DateOnly, string?) Said(Guid outputId) =>
            order.InspectionPrints.Single(p => p.Id == outputId) is var p
                ? (p.LineId, p.InspectorKind, p.InspectorName, p.Purpose, p.EndsOn, p.ReleasedTo) : default;
    }

    [Fact]
    public void Opened_it_is_worked_to_its_last_day()
    {
        var order = Logged(Details(endsOn: Today.AddDays(3)));
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        order.SetDueOn(Today.AddDays(2), "The hearing is that week.");
        var logged = order.DueOn;
        // Until it is opened, the date to act by is the one every order gets.
        order.SetInspection(Details(endsOn: Today.AddDays(4)));
        Assert.Equal(logged, order.DueOn);

        order.OpenInspection(order.ScopeVersion, Today, Custodian, Now);
        // The day somebody set by hand was the day to open it by, and so was what they said of it.
        Assert.Equal((Today.AddDays(4), CourtOrders.InspectionEndBasis, false, (string?)null), (order.DueOn, order.DueBasis, order.DueSetByHand, order.DueNote));
        order.SetInspection(Details(endsOn: Today.AddDays(12)));
        Assert.Equal(Today.AddDays(12), order.DueOn);
    }

    [Fact]
    public void It_lists_records_to_inspect_and_takes_none_of_the_steps_of_an_order_that_changes_records()
    {
        var order = Logged(Details());
        Assert.Equal("court-order.disposition",
            Code(() => order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Seal, null, null, null, Custodian, Now)));
        Assert.Equal("court-order.disposition",
            Code(() => order.AddScopeLine(CourtOrders.FieldContactRecord, Guid.NewGuid(), 4, CourtOrders.Inspect, null, null, null, Custodian, Now)));
        Assert.Equal("court-order.scope", Code(() => order.OpenInspection(order.ScopeVersion, Today, Custodian, Now)));
        order.AddScopeLine(CourtOrders.CaseRecord, Guid.NewGuid(), 12, CourtOrders.Inspect, null, null, null, Custodian, Now);

        Assert.Equal(CourtOrders.InspectionCode, Code(() => order.DeclareScopeComplete(Custodian, Now, 0)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => order.ProposeClose(CourtOrders.Withdrawn, "The court took it back.", Custodian, Now, 0)));
        // And an order that changes records takes none of this one's.
        var sealing = Logged(null, CourtOrderKinds.TexasJuvenileSealing);
        Assert.Equal(CourtOrders.InspectionCode, Code(() => sealing.OpenInspection(sealing.ScopeVersion, Today, Custodian, Now)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => sealing.SetInspection(Details())));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => sealing.CloseInspection(null, Custodian, Now)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => sealing.EnsureInspectionPrints(Guid.NewGuid(), Today)));
    }

    [Fact]
    public void A_custodian_opens_it_once_it_arrived_and_while_its_last_day_has_not_passed()
    {
        var noticed = Logged(Details(), received: false);
        noticed.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        Assert.Equal("court-order.status", Code(() => noticed.OpenInspection(noticed.ScopeVersion, Today, Custodian, Now)));

        var order = Logged(Details(endsOn: Today));
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        Assert.Equal("court-order.scope.stale", Code(() => order.OpenInspection(Guid.NewGuid(), Today, Custodian, Now)));
        Assert.Equal(CourtOrders.InspectionEndedCode, Code(() => order.OpenInspection(order.ScopeVersion, Today.AddDays(1), Custodian, Now)));
        order.Hold(CourtOrders.AppealPending, null, Custodian, Now);
        Assert.Equal("court-order.hold", Code(() => order.OpenInspection(order.ScopeVersion, Today, Custodian, Now)));
        order.ReleaseHold();

        order.OpenInspection(order.ScopeVersion, Today, Custodian, Now);

        Assert.Equal((CourtOrders.CarriedOut, (DateTime?)Now, (Guid?)Custodian), (order.Status, order.CarriedOutAtUtc, order.CarriedOutByUserId));
        Assert.All(order.ScopeLines, l => Assert.Equal(Now, l.DoneAtUtc));
        Assert.Equal("court-order.status", Code(() => order.OpenInspection(order.ScopeVersion, Today, Custodian, Now)));
        Assert.Equal("court-order.status",
            Code(() => order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 5, CourtOrders.Inspect, null, null, null, Custodian, Now)));
    }

    [Fact]
    public void A_record_is_printed_under_it_from_its_opening_through_its_last_day()
    {
        var order = Logged(Details(endsOn: Today.AddDays(3)));
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        var line = order.ScopeLines.Single();
        Assert.Equal("court-order.status", Code(() => order.EnsureInspectionPrints(line.Id, Today)));
        order.OpenInspection(order.ScopeVersion, Today, Custodian, Now);

        Assert.Same(line, order.EnsureInspectionPrints(line.Id, Today.AddDays(3)));
        Assert.Equal(CourtOrders.InspectionEndedCode, Code(() => order.EnsureInspectionPrints(line.Id, Today.AddDays(4))));
        Assert.Throws<DomainException>(() => order.EnsureInspectionPrints(Guid.NewGuid(), Today));

        // The court allows more time: the last day is corrected while the order is open.
        var shown = order.ContentVersion;
        order.SetInspection(Details(endsOn: Today.AddDays(10), releasedTo: "The petitioner"));
        Assert.NotEqual(shown, order.ContentVersion);
        Assert.Same(line, order.EnsureInspectionPrints(line.Id, Today.AddDays(4)));
        Assert.Equal("The petitioner", order.InspectionReleasedTo);
    }

    [Fact]
    public void One_custodian_closes_it_with_no_letter()
    {
        var order = Opened();
        order.CloseInspection(null, Custodian, Now.AddHours(1));
        Assert.Equal((CourtOrders.Verified, (Guid?)Custodian, false), (order.Status, order.ClosedByUserId, order.IsOpen));
        Assert.Equal("court-order.status", Code(() => order.CloseInspection(null, Custodian, Now)));
        Assert.Equal("court-order.status", Code(() => order.SetInspection(Details())));
        Assert.Equal("court-order.status", Code(() => order.EnsureInspectionPrints(order.ScopeLines.Single().Id, Today)));

        var never = Logged(Details());
        Assert.Equal("court-order.note", Code(() => never.CloseInspection(" ", Custodian, Now)));
        never.CloseInspection("Logged twice.", Custodian, Now);
        Assert.Equal((CourtOrders.Withdrawn, "Logged twice."), (never.Status, never.ClosedNote));
    }

    [Fact]
    public void It_closes_once_the_seal_is_off_every_record_it_lists_and_not_before()
    {
        var order = Opened();
        var another = Guid.NewGuid();
        var listed = order.ScopeLines.Single().RecordId;

        var shown = order.ContentVersion;
        Assert.False(order.SealLifted(new HashSet<Guid> { listed, another }, Custodian, Now));
        Assert.True(order.IsOpen);
        // It stays open, and changes all the same: a print begun before the lift is refused with it.
        Assert.NotEqual(shown, order.ContentVersion);
        Assert.True(order.SealLifted(new HashSet<Guid> { another }, Custodian, Now));
        Assert.Equal((CourtOrders.Verified, CourtOrders.InspectionSealLiftedNote), (order.Status, order.ClosedNote));
        Assert.False(order.SealLifted(NothingSealed, Custodian, Now));

        // One that was never opened closes as withdrawn; one with no record on it is left for the custodian.
        var waiting = Logged(Details());
        Assert.False(waiting.SealLifted(NothingSealed, Custodian, Now));
        waiting.AddScopeLine(CourtOrders.ArrestRecord, listed, 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        waiting.AddScopeLine(CourtOrders.ArrestRecord, another, 42, CourtOrders.Inspect, null, null, null, Custodian, Now);
        Assert.False(waiting.SealLifted(new HashSet<Guid> { another }, Custodian, Now));
        Assert.True(waiting.SealLifted(NothingSealed, Custodian, Now));
        Assert.Equal(CourtOrders.Withdrawn, waiting.Status);
        // An order that changes records is no business of this.
        Assert.False(Logged(null, CourtOrderKinds.TexasJuvenileSealing).SealLifted(NothingSealed, Custodian, Now));
    }

    [Fact]
    public void Whose_record_a_line_is_can_be_said_while_the_order_is_open_and_stays_said()
    {
        var order = Logged(Details(CourtOrderKinds.TexasNamedPerson));
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Inspect, null, null, null, Custodian, Now);
        var line = order.ScopeLines.Single();
        var (person, another, scope) = (Guid.NewGuid(), Guid.NewGuid(), order.ScopeVersion);
        var before = order.ContentVersion;

        Assert.True(order.NamePersonOfInspectionLine(line.Id, person));
        Assert.Equal(((Guid?)person, scope), (line.PersonNameId, order.ScopeVersion));
        Assert.NotEqual(before, order.ContentVersion);
        // The event says that it was said, and of nobody.
        Assert.All(order.DomainEvents, e => Assert.DoesNotContain(person.ToString(), JsonSerializer.Serialize(e, e.GetType()), StringComparison.OrdinalIgnoreCase));

        before = order.ContentVersion;
        Assert.False(order.NamePersonOfInspectionLine(line.Id, person));
        Assert.Equal(before, order.ContentVersion);

        // Another step on the line does not forget it, and it can be corrected after the order is opened.
        order.ChangeScopeLine(line.Id, CourtOrders.Inspect, null, null, null, null);
        Assert.Equal(person, line.PersonNameId);
        order.OpenInspection(order.ScopeVersion, Today, Custodian, Now);
        Assert.True(order.NamePersonOfInspectionLine(line.Id, another));
        Assert.Equal(another, line.PersonNameId);

        Assert.Equal(CourtOrders.PersonCode, Code(() => order.NamePersonOfInspectionLine(line.Id, Guid.Empty)));
        Assert.Throws<DomainException>(() => order.NamePersonOfInspectionLine(Guid.NewGuid(), person));
        order.CloseInspection(null, Custodian, Now.AddHours(1));
        Assert.Equal("court-order.status", Code(() => order.NamePersonOfInspectionLine(line.Id, person)));
        // An order that changes records says its person another way.
        Assert.Throws<DomainException>(() => Logged(null, CourtOrderKinds.TexasJuvenileSealing).NamePersonOfInspectionLine(line.Id, person));
    }

    [Fact]
    public void Texts_are_read_through_only_for_an_open_order_whose_copy_goes_to_somebody_else()
    {
        var order = Logged(Details(CourtOrderKinds.TexasNamedPerson));
        order.EnsureInspectionTextsCanBeReviewed();
        order.EnsureInspectionTextsCanBeReviewed(order.ScopeVersion);
        // The list of records changed since it was shown.
        Assert.Equal(Code(() => order.OpenInspection(Guid.NewGuid(), Today, Custodian, Now)), Code(() => order.EnsureInspectionTextsCanBeReviewed(Guid.NewGuid())));

        Assert.Equal(CourtOrders.InspectionCode, Code(() => Logged(Details()).EnsureInspectionTextsCanBeReviewed()));
        Assert.Throws<DomainException>(() => Logged(null, CourtOrderKinds.TexasJuvenileSealing).EnsureInspectionTextsCanBeReviewed());
        order.CloseInspection("Logged twice.", Custodian, Now);
        Assert.Equal("court-order.status", Code(() => order.EnsureInspectionTextsCanBeReviewed()));
    }
}
