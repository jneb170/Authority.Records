using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Xunit;

namespace Modules.Records.Domain.Tests.ProtectionOrders;

/// <summary>An order's history (roadmap 1.18, PR 3, D6 and D16 to D21): what each entry accepts and what it changes.</summary>
public sealed class ProtectionOrderHistoryTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly DateOnly Issued = Today.AddDays(-10);
    private static readonly IModificationContext Context = new TestContext(User);

    private static ProtectionOrder Create(ProtectionOrderExpiry? expiry = null) =>
        new ProtectionOrderFactory().Create(Guid.NewGuid(), Guid.NewGuid(), new ProtectionOrderDetails
        {
            TypeId = Guid.NewGuid(),
            IssuingCourtName = "County Court at Law No. 2",
            IssuedOn = Issued,
            ReceivedOn = Issued,
            Parties =
            [
                new(null, ProtectionOrderPartyRole.Restrained, Guid.NewGuid()),
                new(null, ProtectionOrderPartyRole.Protected, Guid.NewGuid()),
            ],
        }, expiry ?? new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, Today.AddDays(60)), Today, User);

    private static ProtectionOrderServiceInput Served(DateOnly on, Guid? modificationId = null) =>
        new(modificationId, ProtectionOrderServiceOutcome.Served, on, ServedByUserId: User, Place: "Front desk, county jail");

    [Fact]
    public void Service_state_follows_the_latest_version()
    {
        var order = Create();
        Assert.Equal(ProtectionOrderServiceState.NoServiceRecorded, order.ServiceState());

        order.RecordService(new(null, ProtectionOrderServiceOutcome.NotServed, Today.AddDays(-5), ServedByText: "Constable, Precinct 1"), Context, Today);
        Assert.Equal(ProtectionOrderServiceState.NotServed, order.ServiceState());

        order.RecordService(Served(Today.AddDays(-4)), Context, Today);
        Assert.Equal(ProtectionOrderServiceState.Served, order.ServiceState());

        var modification = order.RecordModification(new(Today.AddDays(-2), Today.AddDays(-1), ProtectionOrderSource.CourtOrClerk), Context, Today);
        Assert.Equal(ProtectionOrderServiceState.ModificationNotServed, order.ServiceState());

        order.RecordService(Served(Today, modification), Context, Today);
        Assert.Equal(ProtectionOrderServiceState.Served, order.ServiceState());
    }

    [Fact]
    public void A_withdrawn_entry_stays_visible_and_stops_counting()
    {
        var order = Create();
        var entry = order.RecordService(Served(Today), Context, Today);

        order.WithdrawService(entry, "Entered on the wrong order", Context);

        var withdrawn = Assert.Single(order.ServiceEntries);
        Assert.True(withdrawn.IsWithdrawn);
        Assert.Equal("Entered on the wrong order", withdrawn.WithdrawReason);
        Assert.Equal(ProtectionOrderServiceState.NoServiceRecorded, order.ServiceState());
        Assert.Throws<DomainException>(() => order.WithdrawService(entry, "Again", Context));
        Assert.Throws<DomainException>(() => order.WithdrawService(Guid.NewGuid(), "No such entry", Context));
    }

    [Theory]
    [InlineData(-11, "before the version served was issued")]
    [InlineData(1, "future")]
    public void Service_is_dated_between_the_version_and_today(int days, string message)
    {
        var order = Create();
        var refused = Assert.Throws<DomainException>(() => order.RecordService(Served(Today.AddDays(days)), Context, Today));
        Assert.Contains(message, refused.Message);
    }

    [Fact]
    public void Service_names_one_server_and_not_after_the_order_ended()
    {
        var order = Create();
        Assert.Throws<DomainException>(() => order.RecordService(
            new(null, ProtectionOrderServiceOutcome.Served, Today), Context, Today));
        Assert.Throws<DomainException>(() => order.RecordService(
            new(null, ProtectionOrderServiceOutcome.Served, Today, ServedByUserId: User, ServedByText: "Also a constable"), Context, Today));

        order.Terminate(new(ProtectionOrderTerminationKind.Vacated, Today.AddDays(-3), Today.AddDays(-2), ProtectionOrderSource.CourtOrClerk), Context, Today);
        var refused = Assert.Throws<DomainException>(() => order.RecordService(Served(Today), Context, Today));
        Assert.Contains("terminated", refused.Message);
    }

    [Fact]
    public void A_termination_ends_the_order_from_its_date_and_one_stands_at_a_time()
    {
        var order = Create();
        var termination = order.Terminate(new(ProtectionOrderTerminationKind.Dismissed, Today.AddDays(1), Today, ProtectionOrderSource.CourtOrClerk), Context, Today);

        Assert.Equal(ProtectionOrderStatus.InEffect, ProtectionOrderStatusRules.Evaluate(order.StatusFacts(false), Today));
        Assert.Equal(ProtectionOrderStatus.Terminated, ProtectionOrderStatusRules.Evaluate(order.StatusFacts(false), Today.AddDays(1)));
        Assert.Throws<DomainException>(() => order.Terminate(
            new(ProtectionOrderTerminationKind.Vacated, Today, Today, ProtectionOrderSource.CourtOrClerk), Context, Today));

        order.WithdrawTermination(termination, "Notice was for another case", Context);
        Assert.Null(order.StandingTermination());
        Assert.Equal(ProtectionOrderStatus.InEffect, ProtectionOrderStatusRules.Evaluate(order.StatusFacts(false), Today.AddDays(1)));
        Assert.True(Assert.Single(order.Terminations).IsWithdrawn); // the withdrawn one is kept
    }

    [Fact]
    public void A_termination_takes_effect_on_or_after_issue_and_names_another_order_only_when_superseded()
    {
        var order = Create();
        Assert.Throws<DomainException>(() => order.Terminate(
            new(ProtectionOrderTerminationKind.Vacated, Issued.AddDays(-1), Today, ProtectionOrderSource.CourtOrClerk), Context, Today));
        Assert.Throws<DomainException>(() => order.Terminate(
            new(ProtectionOrderTerminationKind.Vacated, Today, Today, ProtectionOrderSource.CourtOrClerk, SupersedingOrderId: Guid.NewGuid()), Context, Today));
        Assert.Throws<DomainException>(() => order.Terminate(
            new(ProtectionOrderTerminationKind.Superseded, Today, Today, ProtectionOrderSource.CourtOrClerk, SupersedingOrderId: order.Id), Context, Today));
    }

    [Fact]
    public void The_expiry_changes_only_with_a_reason_and_keeps_every_earlier_one()
    {
        var order = Create();
        var firstExpiry = order.ExpiresOn;

        order.ChangeExpiry(new(new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, Today.AddDays(365)),
            ProtectionOrderExpiryChangeReason.ReleasedFromConfinement, Today, ProtectionOrderSource.State), Context, Today);

        Assert.Equal(Today.AddDays(365), order.ExpiresOn);
        var change = Assert.Single(order.ExpiryChanges);
        Assert.Equal(firstExpiry, change.PreviousExpiresOn);
        Assert.Equal(ProtectionOrderExpiryChangeReason.ReleasedFromConfinement, change.Reason);
        Assert.False(order.IsSavedSeparately(nameof(ProtectionOrder.IssuingCourtName)));
        Assert.True(order.IsSavedSeparately(nameof(ProtectionOrder.ExpiresOn)));
    }

    [Fact]
    public void A_bad_expiry_change_leaves_the_expiry_as_it_was()
    {
        var order = Create();
        var before = (order.ExpiryKind, order.ExpiresOn);

        Assert.Throws<DomainException>(() => order.ChangeExpiry(new(new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, Issued),
            ProtectionOrderExpiryChangeReason.Correction, Today, ProtectionOrderSource.CourtOrClerk), Context, Today));
        Assert.Throws<DomainException>(() => order.ChangeExpiry(new(new ProtectionOrderExpiry(ProtectionOrderExpiryKind.NonExpiring),
            ProtectionOrderExpiryChangeReason.Other, Today, ProtectionOrderSource.CourtOrClerk), Context, Today));
        Assert.Throws<DomainException>(() => order.ChangeExpiry(new(new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, order.ExpiresOn),
            ProtectionOrderExpiryChangeReason.Correction, Today, ProtectionOrderSource.CourtOrClerk), Context, Today));

        Assert.Equal(before, (order.ExpiryKind, order.ExpiresOn));
        Assert.Empty(order.ExpiryChanges);
    }

    [Fact]
    public void Custody_notices_are_dated_and_the_latest_standing_one_is_shown()
    {
        var order = Create();
        order.RecordCustodyNotice(new(ProtectionOrderCustodyKind.Confined, Today.AddDays(-5), Today.AddDays(-4), ProtectionOrderSource.OtherAgency), Context, Today);
        var released = order.RecordCustodyNotice(new(ProtectionOrderCustodyKind.Released, Today.AddDays(-1), Today, ProtectionOrderSource.OtherAgency), Context, Today);
        Assert.Equal(ProtectionOrderCustodyKind.Released, order.LatestCustodyNotice()!.Kind);

        order.WithdrawCustodyNotice(released, "Release was a transfer", Context);
        Assert.Equal(ProtectionOrderCustodyKind.Confined, order.LatestCustodyNotice()!.Kind);
        Assert.Throws<DomainException>(() => order.RecordCustodyNotice(
            new(ProtectionOrderCustodyKind.Confined, Today.AddDays(1), Today, ProtectionOrderSource.OtherAgency), Context, Today));
        Assert.Throws<DomainException>(() => order.RecordCustodyNotice(
            new(ProtectionOrderCustodyKind.Confined, Today, Today.AddDays(-1), ProtectionOrderSource.OtherAgency), Context, Today));
    }

    [Fact]
    public void A_modification_with_standing_service_cannot_be_withdrawn()
    {
        var order = Create();
        var modification = order.RecordModification(new(Today.AddDays(-2), Today, ProtectionOrderSource.CourtOrClerk), Context, Today);
        var service = order.RecordService(Served(Today, modification), Context, Today);

        Assert.Throws<DomainException>(() => order.WithdrawModification(modification, "Wrong order", Context));
        order.WithdrawService(service, "Wrong order", Context);
        order.WithdrawModification(modification, "Wrong order", Context);
        Assert.Null(order.LatestModification());
        Assert.Throws<DomainException>(() => order.RecordModification(new(Issued.AddDays(-1), Today, ProtectionOrderSource.CourtOrClerk), Context, Today));
    }

    [Fact]
    public void Related_orders_link_once_per_kind_and_never_to_themselves()
    {
        var order = Create();
        var other = Guid.NewGuid();
        var link = order.LinkRelatedOrder(new(other, ProtectionOrderRelationKind.OtherSideOf), Context);
        order.LinkRelatedOrder(new(other, ProtectionOrderRelationKind.Related, "Same family"), Context);

        Assert.Throws<DomainException>(() => order.LinkRelatedOrder(new(other, ProtectionOrderRelationKind.OtherSideOf), Context));
        Assert.Throws<DomainException>(() => order.LinkRelatedOrder(new(order.Id, ProtectionOrderRelationKind.Related), Context));
        order.UnlinkRelatedOrder(link, Context);
        Assert.Single(order.RelatedOrders);
    }

    [Fact]
    public void Another_users_edit_and_a_deleted_order_refuse_every_history_change()
    {
        var order = Create();
        order.AcquireLock(new TestContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.Throws<DomainException>(() => order.RecordService(Served(Today), Context, Today));
        Assert.Throws<DomainException>(() => order.LinkRecords(Guid.NewGuid(), null, Context));

        var deleted = Create();
        deleted.SoftDelete(User, "Entered in error");
        Assert.Throws<DomainException>(() => deleted.RecordCustodyNotice(
            new(ProtectionOrderCustodyKind.Confined, Today, Today, ProtectionOrderSource.OtherAgency), Context, Today));
    }

    [Fact]
    public void History_events_carry_ids_and_kinds_never_text()
    {
        var order = Create();
        order.ClearDomainEvents();
        order.RecordService(new(null, ProtectionOrderServiceOutcome.Served, Today, ServedByText: "Deputy Ortiz", Place: "Kitchen of 9 Hidden Way", Notes: "Victim present"), Context, Today);
        order.RecordCustodyNotice(new(ProtectionOrderCustodyKind.Confined, Today, Today, ProtectionOrderSource.OtherAgency, "Booked at county jail"), Context, Today);
        order.Terminate(new(ProtectionOrderTerminationKind.Other, Today, Today, ProtectionOrderSource.CourtOrClerk, "Judge Hart", Note: "Parties reconciled"), Context, Today);

        var events = order.DomainEvents.OfType<ProtectionOrderHistoryRecordedDomainEvent>().ToList();
        Assert.Equal(3, events.Count);
        var payloads = string.Join("\n", events.Select(e => JsonSerializer.Serialize(e)));
        foreach (var text in new[] { "Ortiz", "Hidden", "Victim", "county jail", "Hart", "reconciled" })
            Assert.DoesNotContain(text, payloads);
    }

    [Fact]
    public void Record_links_change_only_when_they_differ_and_do_not_move_the_version()
    {
        var order = Create();
        var incident = Guid.NewGuid();

        Assert.True(order.LinkRecords(incident, null, Context));
        Assert.False(order.LinkRecords(incident, null, Context));
        Assert.True(order.IsSavedSeparately(nameof(ProtectionOrder.IncidentId)));
        Assert.Equal(incident, order.IncidentId);

        // The trail can say what was linked, and when the links were cleared.
        var linked = order.DomainEvents.OfType<ProtectionOrderHistoryRecordedDomainEvent>().Last();
        Assert.Equal(incident, linked.IncidentId);
        order.LinkRecords(null, null, Context);
        Assert.Equal(ProtectionOrderHistoryAction.Removed, order.DomainEvents.OfType<ProtectionOrderHistoryRecordedDomainEvent>().Last().Action);

        var other = Guid.NewGuid();
        var link = order.LinkRelatedOrder(new(other, ProtectionOrderRelationKind.Related), Context);
        order.UnlinkRelatedOrder(link, Context);
        Assert.All(order.DomainEvents.OfType<ProtectionOrderHistoryRecordedDomainEvent>().Where(e => e.Kind == ProtectionOrderHistoryKind.RelatedOrder),
            e => Assert.Equal(other, e.OtherOrderId));
    }

    [Theory]
    [InlineData("Front porch, 9 HIDDEN WAY.", true)]
    [InlineData("9 hidden way apt 2", true)]
    [InlineData("19 Hidden Way", false)]
    [InlineData("County jail lobby", false)]
    public void Free_text_that_names_a_protected_street_is_noticed(string text, bool mentions) =>
        Assert.Equal(mentions, PostalAddress.Mentions(text, new PostalAddress("9 Hidden Way", "Springfield", null, null, null, null)));

    private sealed class TestContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
