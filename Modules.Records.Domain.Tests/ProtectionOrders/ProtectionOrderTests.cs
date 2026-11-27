using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Xunit;

namespace Modules.Records.Domain.Tests.ProtectionOrders;

/// <summary>The protection order aggregate (roadmap 1.18): its facts, parties, confidentiality, expiry and name moves.</summary>
public sealed class ProtectionOrderTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly Guid Restrained = Guid.NewGuid();
    private static readonly Guid Victim = Guid.NewGuid();
    private static readonly IModificationContext Context = new TestContext(User);

    private static ProtectionOrderDetails Details(
        IReadOnlyList<ProtectionOrderPartyInput>? parties = null,
        IReadOnlyList<ProtectionOrderPlaceInput>? places = null,
        DateOnly? issuedOn = null) => new()
    {
        TypeId = Guid.NewGuid(),
        IssuingCourtName = "County Court at Law No. 2",
        IssuingState = "tx",
        CourtCaseNumber = "PO-2026-0417",
        IssuedOn = issuedOn ?? Today.AddDays(-3),
        ReceivedOn = Today.AddDays(-2),
        ReceivedFrom = ProtectionOrderSource.CourtOrClerk,
        RestrainedAddress = new PostalAddress("100 Elm St", "Springfield", "TX", "75001", "Collin", null),
        Parties = parties ??
        [
            new(null, ProtectionOrderPartyRole.Restrained, Restrained),
            new(null, ProtectionOrderPartyRole.Protected, Victim, "Jane Q. Doe", Guid.NewGuid()),
        ],
        Conditions = [new(Guid.NewGuid(), ConditionAppliesTo.RestrainedPerson, "500 feet")],
        Places = places ?? [new(null, ProtectionOrderPlaceKind.Residence, 500, DistanceUnit.Feet)],
    };

    private static ProtectionOrder Create(ProtectionOrderDetails? details = null, ProtectionOrderExpiry? expiry = null) =>
        new ProtectionOrderFactory().Create(Jurisdiction, Agency, details ?? Details(),
            expiry ?? new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, Today.AddDays(60)), Today, User);

    [Fact]
    public void Create_records_the_facts_as_written_and_raises_an_event_with_ids_only()
    {
        var order = Create();

        Assert.Equal("TX", order.IssuingState);
        Assert.Equal(order.IssuedOn, order.EffectiveOn);
        Assert.Equal(Restrained, order.GetRestrainedParty().NameId);
        Assert.Single(order.GetProtectedParties());
        var created = Assert.IsType<ProtectionOrderCreatedDomainEvent>(Assert.Single(order.DomainEvents));
        Assert.Equal(order.Id, created.ProtectionOrderId);
    }

    [Fact]
    public void An_order_restrains_exactly_one_person_and_protects_at_least_one()
    {
        Assert.Throws<DomainException>(() => Create(Details(parties: [new(null, ProtectionOrderPartyRole.Protected, Victim)])));
        Assert.Throws<DomainException>(() => Create(Details(parties: [new(null, ProtectionOrderPartyRole.Restrained, Restrained)])));
        Assert.Throws<DomainException>(() => Create(Details(parties:
        [
            new(null, ProtectionOrderPartyRole.Restrained, Restrained),
            new(null, ProtectionOrderPartyRole.Restrained, Guid.NewGuid()),
            new(null, ProtectionOrderPartyRole.Protected, Victim),
        ])));
    }

    [Fact]
    public void A_person_is_named_once_and_the_restrained_person_carries_no_victim_flags()
    {
        Assert.Throws<DomainException>(() => Create(Details(parties:
        [
            new(null, ProtectionOrderPartyRole.Restrained, Restrained),
            new(null, ProtectionOrderPartyRole.Protected, Restrained),
        ])));
        Assert.Throws<DomainException>(() => Create(Details(parties:
        [
            new(null, ProtectionOrderPartyRole.Restrained, Restrained, PseudonymOnFile: true),
            new(null, ProtectionOrderPartyRole.Protected, Victim),
        ])));
    }

    [Fact]
    public void Dates_must_follow_each_other_and_the_issue_date_may_be_a_day_ahead()
    {
        // An eastern court after its midnight (D4).
        Create(Details(issuedOn: Today.AddDays(1)) with { ReceivedOn = Today });
        Assert.Throws<DomainException>(() => Create(Details(issuedOn: Today.AddDays(2)) with { ReceivedOn = Today }));
        Assert.Throws<DomainException>(() => Create(Details() with { EffectiveOn = Today.AddDays(-10) }));
        Assert.Throws<DomainException>(() => Create(Details() with { ReceivedOn = Today.AddDays(1) }));
        // NCIC: EXP greater than ISD.
        Assert.Throws<DomainException>(() => Create(expiry: new(ProtectionOrderExpiryKind.Date, Today.AddDays(-3))));
        Assert.Throws<DomainException>(() => Create(expiry: new(ProtectionOrderExpiryKind.Date, null)));
        Assert.Throws<DomainException>(() => Create(expiry: new(ProtectionOrderExpiryKind.NonExpiring, Today.AddDays(10))));
        Assert.Throws<DomainException>(() => Create(expiry: new(ProtectionOrderExpiryKind.NotStated, null, new TimeOnly(17, 0))));
    }

    [Fact]
    public void Update_keeps_the_expiry_and_every_confidential_detail_of_a_party_or_place_that_remains()
    {
        var order = Create();
        var victimParty = order.GetProtectedParties().Single();
        var place = order.Places.Single();
        order.UpdateConfidentialDetails(
            [new(victimParty.Id, new PostalAddress("9 Hidden Way", "Springfield", "TX", "75002", "Collin", "043"), "555-0100", null, null, null)],
            [new(place.Id, "9 Hidden Way, the house with the blue door")],
            Context);
        order.ClearDomainEvents();

        var changed = order.Update(Details(
            parties:
            [
                new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Restrained, Restrained),
                new(victimParty.Id, ProtectionOrderPartyRole.Protected, Victim, "Jane Doe"),
            ],
            places: [new(place.Id, ProtectionOrderPlaceKind.Residence, 1000, DistanceUnit.Feet)]), Context, Today);

        Assert.Contains(nameof(ProtectionOrder.Parties), changed);
        Assert.Contains(nameof(ProtectionOrder.Places), changed);
        Assert.Equal(Today.AddDays(60), order.ExpiresOn);
        Assert.Equal("9 Hidden Way", order.ProtectedContacts.Single().GetAddress()!.Street);
        Assert.Equal("9 Hidden Way, the house with the blue door", order.Places.Single().Description);
        Assert.True(order.HasConfidentialDetails());
    }

    [Fact]
    public void Removing_a_protected_person_or_a_place_removes_its_confidential_details()
    {
        var order = Create(Details(parties:
        [
            new(null, ProtectionOrderPartyRole.Restrained, Restrained),
            new(null, ProtectionOrderPartyRole.Protected, Victim),
            new(null, ProtectionOrderPartyRole.Protected, Guid.NewGuid()),
        ]));
        var first = order.GetProtectedParties().First();
        var second = order.GetProtectedParties().Last();
        order.UpdateConfidentialDetails(
            [new(first.Id, null, "555-0100", null, null, null), new(second.Id, null, "555-0199", null, null, null)],
            [new(order.Places.Single().Id, "Hidden")],
            Context);

        order.Update(Details(
            parties:
            [
                new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Restrained, Restrained),
                new(second.Id, ProtectionOrderPartyRole.Protected, second.NameId),
            ],
            places: []), Context, Today);

        Assert.Equal(second.Id, order.ProtectedContacts.Single().PartyId);
        Assert.Empty(order.Places);
        // The edit took confidential details away, so it is a confidential change too, naming fields only.
        var confidential = order.DomainEvents.OfType<ProtectionOrderConfidentialDetailsUpdatedDomainEvent>().Last();
        Assert.Equal(["Places.Description", "ProtectedContacts"], confidential.ChangedFields);
    }

    [Fact]
    public void Removing_a_party_whose_details_were_cleared_is_not_a_confidential_change()
    {
        var order = Create();
        var victimParty = order.GetProtectedParties().Single();
        order.UpdateConfidentialDetails([new(victimParty.Id, null, "555-0100", null, null, null)], [], Context);
        order.UpdateConfidentialDetails([], [], Context); // cleared
        order.ClearDomainEvents();

        order.Update(Details(parties:
        [
            new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Restrained, Restrained),
            new(null, ProtectionOrderPartyRole.Protected, Guid.NewGuid()),
        ], places: [new(order.Places.Single().Id, ProtectionOrderPlaceKind.Residence, 500, DistanceUnit.Feet)]), Context, Today);

        Assert.DoesNotContain(order.DomainEvents, e => e is ProtectionOrderConfidentialDetailsUpdatedDomainEvent);
    }

    [Theory]
    [InlineData("100 Elm St", "Springfield", "100 ELM STREET.", "springfield ", true)]
    [InlineData("12 North Main Avenue", "Austin", "12 n main ave", "AUSTIN", true)]
    [InlineData("100 Elm St", "Springfield", "102 Elm St", "Springfield", false)]
    [InlineData("100 Elm St", "Springfield", "100 Elm St", "Shelbyville", false)]
    public void Two_ways_of_writing_one_address_are_the_same_place(string street, string city, string otherStreet, string otherCity, bool same) =>
        Assert.Equal(same, PostalAddress.SamePlace(
            new PostalAddress(street, city, null, null, null, null), new PostalAddress(otherStreet, otherCity, null, null, null, null)));

    [Fact]
    public void A_party_cannot_become_another_person()
    {
        var order = Create();
        var victimParty = order.GetProtectedParties().Single();

        var refused = Assert.Throws<DomainException>(() => order.Update(Details(parties:
        [
            new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Restrained, Restrained),
            new(victimParty.Id, ProtectionOrderPartyRole.Protected, Guid.NewGuid()),
        ]), Context, Today));
        Assert.Contains("another person", refused.Message);
    }

    [Fact]
    public void A_restrained_address_that_is_a_protected_persons_is_known_as_such()
    {
        var order = Create();
        Assert.False(order.RestrainedAddressIsProtected());

        order.UpdateConfidentialDetails(
            [new(order.GetProtectedParties().Single().Id, new PostalAddress("100 ELM ST", "springfield", "TX", null, null, null), null, null, null, null)],
            [], Context);

        Assert.True(order.RestrainedAddressIsProtected());
    }

    [Fact]
    public void A_party_cannot_change_sides()
    {
        var order = Create();
        var victimParty = order.GetProtectedParties().Single();

        Assert.Throws<DomainException>(() => order.Update(Details(parties:
        [
            new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Protected, Restrained),
            new(victimParty.Id, ProtectionOrderPartyRole.Restrained, Victim),
        ]), Context, Today));
    }

    [Fact]
    public void Confidential_details_go_only_to_protected_people_and_places_of_the_order()
    {
        var order = Create();

        Assert.Throws<DomainException>(() => order.UpdateConfidentialDetails(
            [new(order.GetRestrainedParty().Id, null, "555-0100", null, null, null)], [], Context));
        Assert.Throws<DomainException>(() => order.UpdateConfidentialDetails([], [new(Guid.NewGuid(), "x")], Context));
    }

    [Fact]
    public void No_event_carries_an_address_a_phone_number_a_name_as_written_or_a_condition_detail()
    {
        var order = Create();
        var victimParty = order.GetProtectedParties().Single();
        order.UpdateConfidentialDetails(
            [new(victimParty.Id, new PostalAddress("9 Hidden Way", "Springfield", "TX", "75002", null, null), "555-0100", "Acme Clinic", null, "Lincoln Elementary")],
            [new(order.Places.Single().Id, "Blue door")],
            Context);
        order.Update(Details() with
        {
            OtherTerms = "Do not attend the Sunday market",
            Parties =
            [
                new(order.GetRestrainedParty().Id, ProtectionOrderPartyRole.Restrained, Restrained),
                new(victimParty.Id, ProtectionOrderPartyRole.Protected, Victim, "Jane Q. Doe"),
            ],
            Places = [new(order.Places.Single().Id, ProtectionOrderPlaceKind.Residence, 500, DistanceUnit.Feet)],
        }, Context, Today);

        var payloads = string.Join("\n", order.DomainEvents.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        foreach (var secret in new[] { "Hidden", "555-0100", "Acme", "Lincoln", "Blue door", "Jane", "Sunday", "500 feet", "Elm" })
            Assert.DoesNotContain(secret, payloads);
    }

    [Fact]
    public void A_name_move_follows_a_merge_and_refuses_when_both_names_are_on_the_order()
    {
        var order = Create();
        var survivor = Guid.NewGuid();

        var partyId = order.MoveNameLink(Victim, survivor, null, "Linked to the wrong record", User, TimeSpan.FromMinutes(10));

        Assert.Equal(survivor, order.Parties.Single(p => p.Id == partyId).NameId);
        Assert.True(order.Names(survivor));
        var moved = order.DomainEvents.OfType<ProtectionOrderPartyNameMovedDomainEvent>().Single();
        Assert.Equal("Linked to the wrong record", moved.Reason);
        var refused = Assert.Throws<DomainException>(() => order.MoveNameLink(survivor, Restrained, null, null, User, TimeSpan.FromMinutes(10)));
        Assert.Equal(ProtectionOrder.LinkedConflictCode, refused.Code);
        Assert.DoesNotContain("order", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_name_move_waits_for_another_users_edit()
    {
        var order = Create();
        order.AcquireLock(new TestContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        var refused = Assert.Throws<DomainException>(() => order.MoveNameLink(Victim, Guid.NewGuid(), Guid.NewGuid(), null, User, TimeSpan.FromMinutes(10)));
        Assert.Equal("record.locked", refused.Code);
    }

    [Fact]
    public void Delete_needs_a_reason_and_restore_undoes_it()
    {
        var order = Create();

        Assert.Throws<DomainException>(() => order.SoftDelete(User, " "));
        order.SoftDelete(User, "Entered on the wrong person");
        Assert.True(order.IsDeleted);
        Assert.Throws<DomainException>(() => order.Update(Details(), Context, Today));

        order.Restore(User);
        Assert.False(order.IsDeleted);
        Assert.Null(order.DeleteReason);
    }

    [Fact]
    public void A_stated_expiry_time_is_kept_but_the_status_moves_only_by_date()
    {
        var order = Create(expiry: new(ProtectionOrderExpiryKind.Date, Today, new TimeOnly(17, 0)));

        Assert.Equal(new TimeOnly(17, 0), order.ExpiresAtTime);
        Assert.Equal(ProtectionOrderStatus.ExpiresToday, ProtectionOrderStatusRules.Evaluate(order.StatusFacts(false), Today));
        Assert.Equal(ProtectionOrderStatus.Expired, ProtectionOrderStatusRules.Evaluate(order.StatusFacts(false), Today.AddDays(1)));
    }

    [Fact]
    public void Ncic_conditions_map_to_their_code_and_any_other_value_to_08()
    {
        Assert.Equal("07", NcicProtectionOrderConditions.NcicCodeFor("07"));
        Assert.Equal("08", NcicProtectionOrderConditions.NcicCodeFor("TX:GPS"));
        Assert.Equal(9, NcicProtectionOrderConditions.All.Count);
    }

    [Theory]
    [InlineData("TX:FC-85", "TX", true)]
    [InlineData("TX:FC-85", "OK", false)]
    [InlineData("FINAL", "OK", true)]
    [InlineData("IN-PERSON", "OK", true)]   // a local value that only looks like a state code
    [InlineData("ZZ:LOCAL", "OK", true)]    // not a state
    public void State_marked_values_are_available_only_in_their_state(string value, string state, bool available) =>
        Assert.Equal(available, StateMarkedValues.IsAvailableFor(value, state));

    [Fact]
    public void Texas_rules_are_on_file_only_for_Texas_and_only_for_their_types()
    {
        Assert.Equal(61, StateProfile.Texas.ProtectionOrderTypeRule(TexasProtectionOrderTypes.EmergencyProtection)!.MinDaysAtIssue);
        Assert.Equal(121, StateProfile.Texas.ProtectionOrderTypeRule(TexasProtectionOrderTypes.EmergencyProtectionDeadlyWeapon)!.MaxDaysAtIssue);
        Assert.NotNull(StateProfile.Texas.ProtectionOrderTypeRule(TexasProtectionOrderTypes.ProtectiveOrder)!.ExpiryMayMoveByLaw);
        Assert.Null(StateProfile.Texas.ProtectionOrderTypeRule(TexasProtectionOrderTypes.EmergencyProtection)!.ExpiryMayMoveByLaw);
        Assert.NotNull(StateProfile.Texas.ProtectionOrderTypeRule(TexasProtectionOrderTypes.TemporaryExParte)!.ServiceRequiredBeforeEnforcement);
        Assert.Null(StateProfile.Texas.ProtectionOrderTypeRule("FINAL"));
        Assert.Null(new StateProfile("OK").ProtectionOrderTypeRule(TexasProtectionOrderTypes.ProtectiveOrder));
    }

    [Fact]
    public void Picklist_defaults_follow_the_state_and_lock_the_ncic_conditions()
    {
        var texasTypes = PicklistDefaults.For(PicklistTypes.ProtectionOrderType, StateProfile.Texas).Select(d => d.Value).ToList();
        var oklahomaTypes = PicklistDefaults.For(PicklistTypes.ProtectionOrderType, new StateProfile("OK")).Select(d => d.Value).ToList();
        var oklahomaConditions = PicklistDefaults.For(PicklistTypes.ProtectionOrderCondition, new StateProfile("OK"));

        Assert.Contains(TexasProtectionOrderTypes.EmergencyProtection, texasTypes);
        Assert.All(oklahomaTypes, v => Assert.Null(StateMarkedValues.StateOf(v)));
        Assert.Equal(NcicProtectionOrderConditions.All.Order(), oklahomaConditions.Select(c => c.Value).Order());
        Assert.All(PicklistDefaults.For(PicklistTypes.ProtectionOrderType, new StateProfile("OK")), d => Assert.DoesNotContain("Code", d.Label));

        var locked = new PicklistItem(Jurisdiction, Agency, PicklistTypes.ProtectionOrderCondition, "07", "No firearms", 0, isSystemDefault: true);
        Assert.True(locked.CannotBeSwitchedOff);
        Assert.Throws<DomainException>(() => locked.Deactivate());
        var texasOnly = new PicklistItem(Jurisdiction, Agency, PicklistTypes.ProtectionOrderCondition, "TX:GPS", "GPS", 0, isSystemDefault: true);
        Assert.False(texasOnly.CannotBeSwitchedOff);
    }

    private sealed class TestContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
