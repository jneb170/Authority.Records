using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The details of an order that the check after a restored backup wrote again, typed in once (roadmap 1.20 PR 10e).</summary>
public class CourtOrderDetailsAgainTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly CarriedOutOn = new(2026, 11, 30);
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly CourtOrderDetails Paper = new(
        "County Court", "ND-1", "Example", CarriedOutOn.AddDays(-40), CarriedOutOn.AddDays(-12), "Jane Q. Example", new DateOnly(1991, 2, 3), null, false);

    private static CourtOrder Written(string kind = CourtOrderKinds.TexasNondisclosure)
    {
        var found = CourtOrderKinds.FindAny(kind)!;
        var order = CourtOrder.WriteAgain(Guid.NewGuid(), Jurisdiction, Agency, 2026, 12, found,
            [.. new[] { CourtOrders.ArrestRecord, CourtOrders.IncidentRecord }.Select(
                type => new CourtOrderMarkedLine(Guid.NewGuid(), type, Guid.NewGuid(), null, new CourtOrderLineRemoval(Guid.NewGuid(), false), found.Effect))], Now);
        order.ClearDomainEvents();
        return order;
    }

    private static HashSet<Guid> Every(CourtOrder order) => [.. order.ScopeLines.Select(l => l.Id)];

    private static void Enter(CourtOrder order, IReadOnlySet<Guid>? personOn = null, CourtOrderDetails? paper = null, DateOnly? received = null) =>
        order.EnterDetails(paper ?? Paper, new CourtOrderReceipt(received ?? CarriedOutOn.AddDays(-3), CourtOrders.FromCourt, CourtOrders.SecureEmail),
            personOn ?? Every(order), 30, Today, CarriedOutOn);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Theory]
    [InlineData(CourtOrderKinds.TexasNondisclosure)]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing)]
    public void They_are_entered_once_and_the_event_repeats_nothing_of_them(string kind)
    {
        var order = Written(kind);
        var shown = order.ContentVersion;
        Assert.True(order.LacksDetails);

        Enter(order);

        Assert.False(order.LacksDetails);
        Assert.Equal((Paper.Court, Paper.CauseNumber, Paper.County, Paper.SignedOn, Paper.FinalOn, Paper.SubjectName, Paper.SubjectDateOfBirth),
            (order.Court, order.CauseNumber, order.County, order.SignedOn, order.FinalOn, order.SubjectName, order.SubjectDateOfBirth));
        Assert.Equal((CarriedOutOn.AddDays(-3), CourtOrders.FromCourt, CourtOrders.SecureEmail), (order.ReceivedOn, order.ReceivedFrom, order.ReceivedBy));
        Assert.NotNull(order.DueOn);
        Assert.Equal((CourtOrders.CarriedOut, Now), (order.Status, order.CarriedOutAtUtc));
        Assert.NotEqual(shown, order.ContentVersion);
        Assert.All(order.ScopeLines, l => Assert.Null(l.PersonGone));
        var said = Assert.IsType<CourtOrderChangedDomainEvent>(Assert.Single(order.DomainEvents)).ToString();
        foreach (var typed in new[] { Paper.Court!, Paper.CauseNumber!, "Jane", "1991" })
            Assert.DoesNotContain(typed, said, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(order)));
    }

    [Fact]
    public void A_record_on_which_the_person_was_not_found_is_in_doubt()
    {
        var order = Written();
        var (found, other) = (order.ScopeLines.First(), order.ScopeLines.Last());

        Enter(order, new HashSet<Guid> { found.Id });

        Assert.Equal((null, true), (found.PersonGone, other.IsPersonInDoubt));
        Assert.Equal((Paper.SubjectName, false), (order.SubjectName, order.IsPersonForgotten));
    }

    /// <summary>
    /// Who is on a record is not read out of two refusals: a date that does not fit is refused in the same words whether or not the name is somebody's.
    /// </summary>
    [Fact]
    public void What_is_wrong_with_a_date_is_said_before_anything_is_said_of_the_name()
    {
        CourtOrderDetails? none = null;
        foreach (var (paper, received) in new (CourtOrderDetails?, DateOnly?)[]
                 {
                     (none, CarriedOutOn.AddDays(1)), (Paper with { SignedOn = Today.AddDays(1) }, null), (Paper with { SubjectDateOfBirth = Today.AddDays(1) }, null),
                 })
        {
            var (right, wrong) = (Written(), Written());
            var taken = Assert.Throws<DomainException>(() => Enter(right, paper: paper, received: received));
            var refused = Assert.Throws<DomainException>(() => Enter(wrong, new HashSet<Guid>(), paper, received));
            Assert.Equal((taken.Code, taken.Message), (refused.Code, refused.Message));
            Assert.NotEqual(CourtOrders.DetailsCode, taken.Code);
        }
        Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(Written(), new HashSet<Guid>())));
    }

    /// <summary>A line of another order, or none at all, is no line on which the person is.</summary>
    [Fact]
    public void Only_its_own_lines_count() => Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(Written(), new HashSet<Guid> { Guid.NewGuid() })));

    /// <summary>Nobody's name can be entered on an order whose person is on none of its records any more. While one of them is left there is somebody to name.</summary>
    [Fact]
    public void An_order_whose_person_is_on_none_of_its_records_takes_none()
    {
        var order = Written();
        var lines = order.ScopeLines.Select(l => l.Id).ToList();

        order.PersonAsJournaled(new CourtOrderPersonSaid(Guid.NewGuid(), [lines[0]], [], null), false, Now);
        Assert.True(order.LacksDetails);

        order.PersonAsJournaled(new CourtOrderPersonSaid(Guid.NewGuid(), lines, [], null), false, Now);
        Assert.Equal((true, false, false), (order.HasNobodyLeft, order.IsPersonForgotten, order.LacksDetails));
        Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(order)));
    }

    [Fact]
    public void An_order_that_was_lifted_or_that_has_its_details_takes_none()
    {
        var lifted = Written();
        lifted.AskLift("Order of 14 November 2026", Clerk, Now);
        lifted.ConfirmLift(Guid.NewGuid(), true, Guid.NewGuid(), Now);
        Assert.False(lifted.LacksDetails);
        Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(lifted)));

        var logged = CourtOrder.Log(Jurisdiction, Agency, 2026, 13, CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!, Paper,
            new CourtOrderReceipt(CarriedOutOn, CourtOrders.FromCourt, CourtOrders.SecureEmail), null, [], 30, CarriedOutOn, Clerk, Now);
        Assert.False(logged.LacksDetails);
        Assert.Equal(CourtOrders.DetailsCode, Code(() => Enter(logged)));
    }
}
