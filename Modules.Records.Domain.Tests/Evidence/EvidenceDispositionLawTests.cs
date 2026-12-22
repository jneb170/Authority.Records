using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// What the law of the agency's state asks before evidence goes (roadmap 1.11, D18), each Texas rule at its day: the court's order, the owner's
/// notice, the ground for biological evidence. And that a state whose law is not on file asks none of it.
/// </summary>
public sealed class EvidenceDispositionLawTests
{
    private const EvidenceDispositionKind Destroy = EvidenceDispositionKind.Destroy;
    private const EvidenceDispositionKind Sale = EvidenceDispositionKind.Sale;
    private const EvidenceDispositionKind Deliver = EvidenceDispositionKind.DeliverForDisposition;
    private const EvidenceDispositionKind Convert = EvidenceDispositionKind.ConvertToAgencyUse;
    private const EvidenceDispositionKind Transfer = EvidenceDispositionKind.TransferPermanently;

    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly DateOnly TakenIn = new(2026, 1, 5);
    private static readonly Guid Order = Guid.NewGuid();
    private static readonly IReadOnlyList<EvidenceAppliedLaw> Texas = [new(EvidenceDispositionLaw.Texas, IsCited: true)];

    private static readonly EvidenceDispositionFacts Item = new(
        EvidenceStatus.InStorage, null, HasPendingAct: false, EvidenceRetentionClasses.General, EverHeldAsEvidence: false, [],
        new EvidenceRetentionStanding(TakenIn, StillCounting: false, OnSignOff: false, CloseTimeUnknown: false), TakenIn, StateProfile.Texas.EvidenceRetentionFloors, [], Today,
        EvidenceCustodyReason.FoundProperty, null, Texas);

    private static readonly EvidenceDispositionTerms Plain = new("Nobody came for it.");
    private static readonly EvidenceDispositionTerms Ordered = Plain with { OrderCourt = "County Court at Law 2", OrderNumber = "26-114" };

    /// <summary>What a state's law is asked of.</summary>
    private static readonly EvidenceDispositionKind[] GovernedKinds = [Destroy, Sale, Deliver, Convert, Transfer];

    public static TheoryData<EvidenceDispositionKind> Governed => new(GovernedKinds);

    private static EvidenceDispositionFacts Of(string retentionClass, EvidenceSeizureBasis? basis = null, EvidenceCustodyReason reason = EvidenceCustodyReason.Evidence) =>
        Item with { RetentionClass = retentionClass, SeizureBasis = basis, CustodyReason = reason };

    private static EvidenceDispositionTerms With(EvidenceStateTerms state) => Plain with { State = state };

    private static EvidenceDispositionVerdict Check(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, EvidenceDispositionFacts item) =>
        EvidenceDispositionRules.Check(kind, kind is Deliver or Transfer ? terms with { PartyCode = terms.PartyCode ?? "DispositionOfficer" } : terms, item);

    /// <summary>The state's law refuses it, once, citing <paramref name="article"/>.</summary>
    private static void Refused(string? article, EvidenceDispositionVerdict verdict)
    {
        var problem = Assert.Single(verdict.Problems);
        Assert.Equal(EvidenceDispositionCodes.State, problem.Code);
        if (article is not null)
            Assert.Contains(article, problem.Message, StringComparison.Ordinal);
    }

    /// <summary>Nothing is refused, and the item may go from <paramref name="day"/> on.</summary>
    private static void GoesFrom(DateOnly? day, EvidenceDispositionVerdict verdict)
    {
        Assert.Empty(verdict.Problems);
        Assert.Equal(day, verdict.NotBefore);
    }

    // ---- The court's order (arts. 18.18 and 18.19, Health and Safety Code sec. 481.159) ----

    [Theory]
    [MemberData(nameof(Governed))]
    public void Contraband_drugs_and_an_offenses_weapon_go_only_on_an_order_named_by_court_and_number(EvidenceDispositionKind kind)
    {
        foreach (var (item, article) in new[]
                 {
                     (Of(EvidenceRetentionClasses.Contraband), "art. 18.18"), (Of(EvidenceRetentionClasses.Drugs), "sec. 481.159"),
                     (Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.WeaponOffense), "art. 18.19"),
                     (Of(EvidenceRetentionClasses.Weapon, EvidenceSeizureBasis.WeaponOffense), "art. 18.19"),
                 })
        {
            // Contraband and drugs are never sold, in any state and by any order.
            var neverSold = kind == Sale && item.SeizureBasis is null;
            Assert.Contains(Check(kind, Plain, item).Problems, p => p.Code == EvidenceDispositionCodes.State && p.Message.Contains(article, StringComparison.Ordinal));
            Assert.Equal(neverSold ? [EvidenceDispositionCodes.UnlawfulReturn] : [], Check(kind, Ordered, item).Problems.Select(p => p.Code));
            // A court with no number names no order.
            Assert.Contains(Check(kind, Ordered with { OrderNumber = " " }, item).Problems, p => p.Code == EvidenceDispositionCodes.State);
        }
    }

    [Fact]
    public void Only_a_licensed_dealer_buys_an_offenses_weapon()
    {
        var gun = Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.WeaponOffense);
        Assert.Equal([EvidenceAttestation.SoldToLicensedDealer], Check(Sale, Ordered, gun).Attestations);
        Assert.Empty(Check(Destroy, Ordered, gun).Attestations);
    }

    [Fact]
    public void An_order_of_the_register_that_directs_the_destruction_is_an_order_and_one_that_only_covers_the_item_is_not()
    {
        var drugs = Of(EvidenceRetentionClasses.Drugs) with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        Refused("sec. 481.159", Check(Destroy, Plain with { CourtOrderId = Order }, drugs));
        GoesFrom(null, Check(Destroy, Plain with { CourtOrderId = Order, OrderDirectsDisposition = true }, drugs));
    }

    [Theory]
    [MemberData(nameof(Governed))]
    public void A_weapon_goes_nowhere_until_why_it_was_seized_is_recorded(EvidenceDispositionKind kind)
    {
        Refused("Reclassify", Check(kind, Ordered, Of(EvidenceRetentionClasses.Firearm)));
        Refused("Reclassify", Check(kind, Ordered, Of(EvidenceRetentionClasses.Weapon)));
        // An agency that left the state cannot record it any more.
        Refused("30 days", Check(kind, Ordered, Of(EvidenceRetentionClasses.Firearm) with { Laws = [new(EvidenceDispositionLaw.Texas, IsCited: false)] }));
    }

    [Fact]
    public void A_weapon_an_order_of_the_register_has_destroyed_is_whyever_it_was_seized()
    {
        var held = Of(EvidenceRetentionClasses.Firearm) with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        GoesFrom(null, Check(Destroy, Plain with { CourtOrderId = Order, OrderDirectsDisposition = true }, held));
        Refused("Reclassify", Check(Destroy, Plain with { CourtOrderId = Order }, held));
    }

    // ---- A firearm taken in an emergency detention (art. 18.191) ----

    [Fact]
    public void An_emergency_detentions_firearm_is_not_destroyed_or_kept_and_goes_to_others_only_on_an_order()
    {
        var gun = Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.EmergencyDetention, EvidenceCustodyReason.Safekeeping);
        foreach (var kind in new[] { Destroy, Convert })
        {
            Refused("art. 18.191", Check(kind, Plain, gun));
            Refused("art. 18.191", Check(kind, Ordered, gun));
        }
        foreach (var kind in new[] { Deliver, Transfer })
        {
            Refused("art. 18.191", Check(kind, Plain, gun));
            GoesFrom(null, Check(kind, Ordered, gun));
        }
        var held = gun with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        GoesFrom(null, Check(Destroy, Plain with { CourtOrderId = Order, OrderDirectsDisposition = true }, held));
    }

    [Fact]
    public void It_is_sold_by_a_licensed_dealer_from_the_121st_day_after_the_notice()
    {
        var gun = Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.EmergencyDetention, EvidenceCustodyReason.Safekeeping);
        Refused("art. 18.191(h)", Check(Sale, Plain, gun));
        // An order is no notice.
        Refused("art. 18.191(h)", Check(Sale, Ordered, gun));
        var sold = Check(Sale, With(new() { ReturnNoticeOn = new DateOnly(2026, 2, 1) }), gun);
        GoesFrom(new DateOnly(2026, 6, 2), sold);
        Assert.Equal(new DateOnly(2026, 2, 1).AddDays(121), sold.NotBefore);
        Assert.Equal([EvidenceAttestation.SoldByLicensedDealer, EvidenceAttestation.NotClaimed], sold.Attestations.Order());
        Refused("before the item was taken in", Check(Sale, With(new() { ReturnNoticeOn = TakenIn.AddDays(-1) }), gun));
        GoesFrom(TakenIn.AddDays(121), Check(Sale, With(new() { ReturnNoticeOn = TakenIn }), gun));
    }

    [Fact]
    public void Another_weapon_taken_then_is_unclaimed_property()
    {
        var knife = Of(EvidenceRetentionClasses.Weapon, EvidenceSeizureBasis.EmergencyDetention, EvidenceCustodyReason.Safekeeping);
        Refused("art. 18.17", Check(Destroy, Plain, knife));
        GoesFrom(TakenIn.AddDays(31), Check(Deliver, Plain, knife));
    }

    // ---- Unclaimed property (art. 18.17) ----

    [Fact]
    public void Unclaimed_property_is_delivered_to_the_citys_officer_once_30_days_are_whole()
    {
        // Taken in on 5 January: the 30th day after is 4 February, and it may still be claimed then.
        GoesFrom(new DateOnly(2026, 2, 5), Check(Deliver, Plain, Item));
        // One told on their release has 31 days from it, whichever is later.
        var theirs = Item with { CustodyReason = EvidenceCustodyReason.Safekeeping };
        GoesFrom(new DateOnly(2026, 2, 5), Check(Deliver, With(new() { OwnerNotice = EvidenceOwnerNotice.AtRelease, OwnerNoticeOn = TakenIn.AddDays(-1) }), theirs));
        GoesFrom(new DateOnly(2026, 4, 1), Check(Deliver, With(new() { OwnerNotice = EvidenceOwnerNotice.AtRelease, OwnerNoticeOn = new DateOnly(2026, 3, 1) }), theirs));
    }

    [Theory]
    [InlineData(Destroy)]
    [InlineData(Convert)]
    public void The_agency_disposes_of_it_itself_from_the_90th_day_after_the_owners_notice(EvidenceDispositionKind kind)
    {
        Refused("art. 18.17", Check(kind, Plain, Item));
        foreach (var how in new[] { EvidenceOwnerNotice.CertifiedMail, EvidenceOwnerNotice.Newspaper, EvidenceOwnerNotice.AgencyWebsites })
        {
            var verdict = Check(kind, With(new() { OwnerNotice = how, OwnerNoticeOn = new DateOnly(2026, 3, 1) }), Item);
            GoesFrom(new DateOnly(2026, 5, 30), verdict);
            Assert.Equal([EvidenceAttestation.NotClaimed], verdict.Attestations);
        }
        // A letter about property the agency did not hold yet says nothing of it.
        Refused(null, Check(kind, With(new() { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = TakenIn.AddDays(-1) }), Item));
        GoesFrom(TakenIn.AddDays(90), Check(kind, With(new() { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = TakenIn }), Item));
        // What was kept safe for its owner, and was never evidence, is theirs as much as what was found.
        Refused("art. 18.17", Check(kind, Plain, Item with { CustodyReason = EvidenceCustodyReason.Safekeeping }));
        // On an order it goes at once, whoever was told.
        GoesFrom(null, Check(kind, Ordered, Item));
    }

    /// <summary>HB 1261 (2025) is for property seized on or after 1 September 2025: before, the owner may claim on the 90th day, and no website notice counts.</summary>
    [Fact]
    public void Property_seized_before_September_2025_has_the_law_as_it_was()
    {
        var mailed = With(new() { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = new DateOnly(2026, 3, 1) });
        var posted = With(new() { OwnerNotice = EvidenceOwnerNotice.AgencyWebsites, OwnerNoticeOn = new DateOnly(2026, 3, 1) });
        var (older, newer) = (Item with { TakenInOn = new DateOnly(2025, 8, 31) }, Item with { TakenInOn = new DateOnly(2025, 9, 1) });
        GoesFrom(new DateOnly(2026, 5, 31), Check(Destroy, mailed, older));
        GoesFrom(new DateOnly(2026, 5, 30), Check(Destroy, mailed, newer));
        Refused("art. 18.17", Check(Destroy, posted, older));
        GoesFrom(new DateOnly(2026, 5, 30), Check(Destroy, posted, newer));
    }

    [Fact]
    public void An_unknown_owner_of_little_needs_no_notice_and_a_release_notice_does_not_count_for_money()
    {
        EvidenceDispositionTerms Unknown(decimal value) => With(new() { OwnerNotice = EvidenceOwnerNotice.OwnerUnknownLowValue, FairMarketValue = value });
        foreach (var kind in new[] { Convert, Sale })
        {
            var small = Check(kind, Unknown(499.99m), Item);
            GoesFrom(TakenIn.AddDays(31), small);
            Assert.Empty(small.Attestations);
        }
        Refused("$500", Check(Convert, Unknown(500m), Item));

        // At a release, for what was taken from its owner when they were arrested.
        var atRelease = With(new() { OwnerNotice = EvidenceOwnerNotice.AtRelease, OwnerNoticeOn = new DateOnly(2026, 3, 1) });
        var theirs = Item with { CustodyReason = EvidenceCustodyReason.Safekeeping };
        GoesFrom(new DateOnly(2026, 4, 1), Check(Convert, atRelease, theirs));
        Refused("found property", Check(Convert, atRelease, Item));
        Refused("money", Check(Convert, atRelease, Of(EvidenceRetentionClasses.Currency, reason: EvidenceCustodyReason.Safekeeping)));
    }

    [Fact]
    public void A_sale_says_what_the_property_is_worth_and_from_500_dollars_is_published_14_days_before()
    {
        var told = new EvidenceStateTerms { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = new DateOnly(2026, 3, 1) };
        Refused("worth", Check(Sale, With(told), Item));
        GoesFrom(new DateOnly(2026, 5, 30), Check(Sale, With(told with { FairMarketValue = 499.99m }), Item));
        Refused("14 days", Check(Sale, With(told with { FairMarketValue = 500m }), Item));
        GoesFrom(new DateOnly(2026, 5, 30), Check(Sale, With(told with { FairMarketValue = 500m, SaleNoticeOn = new DateOnly(2026, 5, 16) }), Item));
        GoesFrom(new DateOnly(2026, 5, 31), Check(Sale, With(told with { FairMarketValue = 500m, SaleNoticeOn = new DateOnly(2026, 5, 17) }), Item));
        Refused("before the item was taken in", Check(Sale, With(told with { FairMarketValue = 500m, SaleNoticeOn = TakenIn.AddDays(-1) }), Item));
        // Whoever was told on their release is told of no sale.
        GoesFrom(new DateOnly(2026, 4, 1), Check(Sale, With(told with { OwnerNotice = EvidenceOwnerNotice.AtRelease, FairMarketValue = 5000m }),
            Item with { CustodyReason = EvidenceCustodyReason.Safekeeping }));
    }

    [Fact]
    public void What_was_evidence_is_destroyed_on_its_sign_offs_and_sold_or_kept_only_after_the_owners_notice()
    {
        var item = Item with { CustodyReason = EvidenceCustodyReason.Evidence };
        GoesFrom(null, Check(Destroy, Plain, item));
        // A notice recorded all the same is kept to.
        var told = With(new() { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = new DateOnly(2026, 3, 1) });
        GoesFrom(new DateOnly(2026, 5, 30), Check(Destroy, told, item));
        Refused("art. 18.17", Check(Convert, Plain, item));
        Refused("art. 18.17", Check(Sale, With(new() { FairMarketValue = 5m }), item));
        // What its owner gave up to be destroyed is destroyed, a weapon too.
        GoesFrom(null, Check(Destroy, Plain, Item with { CustodyReason = EvidenceCustodyReason.ForDestruction }));
        GoesFrom(null, Check(Destroy, Plain, Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.Other, EvidenceCustodyReason.ForDestruction)));
        Refused("art. 18.17", Check(Destroy, Plain, Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.Other)));
    }

    [Fact]
    public void Property_is_transferred_only_to_a_public_office_what_was_evidence_too()
    {
        foreach (var item in new[] { Item, Item with { CustodyReason = EvidenceCustodyReason.Evidence } })
        {
            foreach (var party in new[] { "CrimeLaboratory", "StateCrimeLaboratory", "Court", "ProsecutorsOffice", "OtherAgency" })
                GoesFrom(null, Check(Transfer, Plain with { PartyCode = party }, item));
            Refused("art. 18.17", Check(Transfer, Plain with { PartyCode = "GoodwillStore" }, item));
            GoesFrom(null, Check(Transfer, Ordered with { PartyCode = "GoodwillStore" }, item));
        }
    }

    [Fact]
    public void An_order_of_the_register_is_the_courts_order_the_law_asks_for_only_where_it_directs_this()
    {
        // An expunction holds the item with the report, and says nothing of whose it is or what becomes of it.
        var terms = Plain with { CourtOrderId = Order };
        foreach (var (item, article) in new[]
                 {
                     (Of(EvidenceRetentionClasses.Contraband), "art. 18.18"), (Of(EvidenceRetentionClasses.Drugs), "sec. 481.159"),
                     (Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.WeaponOffense), "art. 18.19"), (Item, "art. 18.17"),
                 })
        {
            var held = item with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
            foreach (var kind in new[] { Convert, Destroy })
            {
                Refused(article, Check(kind, terms, held));
                GoesFrom(null, Check(kind, terms with { OrderDirectsDisposition = true }, held));
                // Another court's order about the property does as well, and the register's still lifts its own hold.
                GoesFrom(null, Check(kind, terms with { OrderCourt = Ordered.OrderCourt, OrderNumber = Ordered.OrderNumber }, held));
            }
            Assert.Contains(EvidenceDispositionCodes.Order, Check(Convert, terms with { OrderDirectsDisposition = true }, item).Problems.Select(p => p.Code));
        }
    }

    [Fact]
    public void Unclaimed_property_is_delivered_only_to_the_officer_who_tells_its_owner()
    {
        foreach (var item in new[] { Item, Item with { CustodyReason = EvidenceCustodyReason.Evidence } })
        {
            foreach (var party in new[] { "OtherAgency", "GoodwillStore" })
            {
                Refused("disposition officer", Check(Deliver, Plain with { PartyCode = party }, item));
                GoesFrom(null, Check(Deliver, Ordered with { PartyCode = party }, item));
            }
        }
    }

    /// <summary>A notice the request gives for its other items holds up what a named order would let go at once.</summary>
    [Fact]
    public void A_notice_recorded_beside_an_order_is_kept_to()
    {
        var told = new EvidenceStateTerms { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = new DateOnly(2026, 3, 1) };
        GoesFrom(null, Check(Destroy, Ordered, Item));
        GoesFrom(new DateOnly(2026, 5, 30), Check(Destroy, Ordered with { State = told }, Item));
        GoesFrom(null, Check(Destroy, Ordered with { State = told }, Of(EvidenceRetentionClasses.Drugs)));
    }

    // ---- Biological evidence (arts. 38.43 and 38.50) ----

    private static readonly EvidenceStateTerms Notices = new()
    {
        Ground = EvidenceReleaseGround.SentenceServed, DefendantNoticeProvedOn = new DateOnly(2026, 6, 1), AttorneyNoticeMailedOn = new DateOnly(2026, 6, 10),
        CourtNoticeMailedOn = new DateOnly(2026, 6, 10),
    };

    [Theory]
    [MemberData(nameof(Governed))]
    public void Biological_evidence_goes_on_a_ground_the_prosecutor_attests(EvidenceDispositionKind kind)
    {
        var swab = Of(EvidenceRetentionClasses.Biological, reason: EvidenceCustodyReason.ForDestruction) with { TakenInOn = new DateOnly(1986, 12, 20) };
        Assert.Contains(Check(kind, Plain, swab).Problems, p => p.Code == EvidenceDispositionCodes.State
            && p.Message.Contains("art. 38.43", StringComparison.Ordinal) && p.Message.Contains("art. 38.50", StringComparison.Ordinal));
        // An order the request only names is no ground: the register's, that directs it, is.
        Assert.Contains(Check(kind, Ordered, swab).Problems, p => p.Message.Contains("ground", StringComparison.Ordinal));

        var verdict = Check(kind, Ordered with { State = new() { Ground = EvidenceReleaseGround.LimitationExpired } }, swab);
        GoesFrom(null, verdict);
        Assert.Contains(EvidenceSignOffKind.Prosecutor, verdict.SignOffs);
        Assert.Equal("someone was never caught for the offense, nobody was convicted of it, and the limitation period for the offense has run "
            + "(Code of Criminal Procedure art. 38.43)", verdict.ProsecutorAttests);
        Assert.Empty(verdict.Attestations);

        // One was convicted and another never caught: whoever was convicted is told first (art. 38.43(d)).
        var told = Check(kind, Ordered with { State = Notices with { Ground = EvidenceReleaseGround.LimitationExpired } }, swab);
        GoesFrom(new DateOnly(2026, 6, 10).AddDays(91), told);
        Assert.Equal([EvidenceAttestation.NoObjectionReceived], told.Attestations);
        Assert.Equal("someone was never caught for the offense, and the limitation period for the offense has run (Code of Criminal Procedure art. 38.43)", told.ProsecutorAttests);
    }

    [Fact]
    public void An_order_that_directs_the_destruction_needs_no_ground()
    {
        var swab = Of(EvidenceRetentionClasses.Biological) with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        var verdict = Check(Destroy, Plain with { CourtOrderId = Order, OrderDirectsDisposition = true }, swab);
        GoesFrom(null, verdict);
        Assert.Null(verdict.ProsecutorAttests);
        // A return asks for no ground yet, so no passing of time frees the evidence for one.
        Assert.Equal([EvidenceDispositionCodes.NotEligible], Check(EvidenceDispositionKind.ReturnToOwner, With(new() { Ground = EvidenceReleaseGround.LimitationExpired }),
            Of(EvidenceRetentionClasses.Biological) with { TakenInOn = new DateOnly(1950, 1, 5) }).Problems.Select(p => p.Code));
    }

    [Theory]
    [InlineData(EvidenceReleaseGround.LimitationExpired, 40)]
    [InlineData(EvidenceReleaseGround.SpecimenNoCharge, 2)]
    public void A_ground_with_years_is_met_once_they_are_whole(EvidenceReleaseGround ground, int years)
    {
        var terms = With(new() { Ground = ground });
        var early = Check(Destroy, terms, Of(EvidenceRetentionClasses.Biological) with { TakenInOn = Today.AddYears(-years) });
        Assert.Equal([EvidenceDispositionCodes.NotEligible], early.Problems.Select(p => p.Code));
        GoesFrom(null, Check(Destroy, terms, Of(EvidenceRetentionClasses.Biological) with { TakenInOn = Today.AddYears(-years).AddDays(-1) }));
    }

    [Fact]
    public void After_a_sentence_it_goes_from_the_91st_day_after_the_later_notice_with_no_objection()
    {
        var swab = Of(EvidenceRetentionClasses.Biological);
        var verdict = Check(Destroy, With(Notices), swab);
        GoesFrom(new DateOnly(2026, 6, 10).AddDays(91), verdict);
        Assert.Equal([EvidenceAttestation.NoObjectionReceived], verdict.Attestations);
        GoesFrom(new DateOnly(2026, 7, 1).AddDays(91), Check(Destroy, With(Notices with { DefendantNoticeProvedOn = new DateOnly(2026, 7, 1) }), swab));
        // Each is about evidence the agency holds.
        foreach (var early in new[] { Notices with { DefendantNoticeProvedOn = TakenIn.AddDays(-1) }, Notices with { AttorneyNoticeMailedOn = TakenIn.AddDays(-1) }, Notices with { CourtNoticeMailedOn = TakenIn.AddDays(-1) } })
            Refused("before the item was taken in", Check(Destroy, With(early), swab));
        Assert.Equal("everyone convicted, supervised or committed for the offense has died, completed it, or been released on parole, mandatory supervision or juvenile probation, "
            + "and nobody is still sought for it (Code of Criminal Procedure art. 38.43)", verdict.ProsecutorAttests);
        // The court's own notice starts no days.
        GoesFrom(new DateOnly(2026, 6, 10).AddDays(91), Check(Destroy, With(Notices with { CourtNoticeMailedOn = new DateOnly(2026, 12, 1) }), swab));
    }

    [Fact]
    public void An_intoxication_specimen_has_grounds_of_its_own_and_a_sexual_assault_kit_none_of_them_and_40_years()
    {
        foreach (var (ground, says) in new[]
                 {
                     (EvidenceReleaseGround.SpecimenNoCharge, "no charge was filed or it was dismissed without prejudice, and the limitation period for the offense has run"),
                     (EvidenceReleaseGround.SpecimenSentenceServed, "the sentence or supervision is over, and the office approves its destruction"),
                     (EvidenceReleaseGround.SpecimenAcquitted, "the case ended in an acquittal or a dismissal with prejudice, and the office approves its destruction"),
                 })
        {
            var terms = With(new() { Ground = ground, RetentionNoticeOn = ground == EvidenceReleaseGround.SpecimenNoCharge ? null : TakenIn });
            var blood = Check(Destroy, terms, Of(EvidenceRetentionClasses.Biological) with { TakenInOn = new DateOnly(2024, 1, 5) });
            GoesFrom(null, blood);
            Assert.Equal($"the item is the blood or urine of an intoxication case, {says} (Code of Criminal Procedure art. 38.50)", blood.ProsecutorAttests);
            Assert.Contains(EvidenceSignOffKind.Prosecutor, blood.SignOffs);
            Assert.Empty(blood.Attestations);
            Refused("limitation period", Check(Destroy, terms, Of(EvidenceRetentionClasses.SexualAssaultKit) with { TakenInOn = new DateOnly(1980, 1, 5) }));
        }

        // A kit is kept for its 40 years and the limitation period, whether or not anyone was caught, charged or sentenced.
        var (early, kit) = (Of(EvidenceRetentionClasses.SexualAssaultKit) with { TakenInOn = Today.AddYears(-40) },
            Of(EvidenceRetentionClasses.SexualAssaultKit) with { TakenInOn = Today.AddYears(-40).AddDays(-1) });
        Refused("limitation period", Check(Destroy, With(Notices), kit));
        var unconvicted = With(new() { Ground = EvidenceReleaseGround.LimitationExpired });
        Assert.Equal([EvidenceDispositionCodes.NotEligible], Check(Destroy, unconvicted, early).Problems.Select(p => p.Code).Distinct());
        var freed = Check(Destroy, unconvicted, kit);
        GoesFrom(null, freed);
        Assert.Equal("nobody was convicted of the offense, and the limitation period for the offense has run (Code of Criminal Procedure art. 38.43)", freed.ProsecutorAttests);
        // Whoever was convicted is told first, as of any biological evidence.
        var told = Check(Destroy, With(Notices with { Ground = EvidenceReleaseGround.LimitationExpired }), kit);
        GoesFrom(new DateOnly(2026, 6, 10).AddDays(91), told);
        Assert.Equal([EvidenceAttestation.NoObjectionReceived], told.Attestations);
        Assert.Equal("the limitation period for the offense has run (Code of Criminal Procedure art. 38.43)", told.ProsecutorAttests);
    }

    // ---- Where the law is not asked ----

    [Fact]
    public void Nothing_is_asked_to_keep_an_item_or_write_it_off_or_of_a_court_or_laboratory()
    {
        foreach (var item in new[]
                 {
                     Of(EvidenceRetentionClasses.Contraband), Of(EvidenceRetentionClasses.Drugs), Of(EvidenceRetentionClasses.Firearm),
                     Of(EvidenceRetentionClasses.Biological), Of(EvidenceRetentionClasses.SexualAssaultKit), Item,
                 })
        {
            GoesFrom(null, Check(EvidenceDispositionKind.Retain, Plain with { ReviewOn = Today.AddYears(1) }, item));
            GoesFrom(null, Check(EvidenceDispositionKind.WriteOff, Plain, item with { Status = EvidenceStatus.Missing }));
            GoesFrom(null, Check(Transfer, Plain with { PartyCode = EvidenceParties.StateCrimeLaboratory }, item));
            GoesFrom(null, Check(EvidenceDispositionKind.KeptByParty, Plain with { PartyCode = EvidenceParties.Court, PartyReference = "C-1" },
                item with { Status = EvidenceStatus.CheckedOut, HolderPartyCode = EvidenceParties.Court }));
        }
    }

    /// <summary>What an agency in a state with no law on file is asked: <see cref="StateProfileTests"/> has which those are.</summary>
    [Fact]
    public void Where_no_law_is_on_file_none_of_it_is_asked()
    {
        foreach (var kind in GovernedKinds)
        {
            foreach (var item in new[]
                     {
                         Of(EvidenceRetentionClasses.Firearm), Of(EvidenceRetentionClasses.Biological), Of(EvidenceRetentionClasses.SexualAssaultKit), Item,
                         Of(EvidenceRetentionClasses.Contraband), Of(EvidenceRetentionClasses.Drugs),
                     })
            {
                var verdict = Check(kind, Plain, item with { Laws = [], Floors = [] });
                // Never sold anywhere (D17).
                Assert.Equal(kind == Sale && item.RetentionClass is EvidenceRetentionClasses.Contraband or EvidenceRetentionClasses.Drugs ? [EvidenceDispositionCodes.UnlawfulReturn] : [],
                    verdict.Problems.Select(p => p.Code));
                Assert.Null(verdict.NotBefore);
                Assert.Null(verdict.ProsecutorAttests);
                Assert.Empty(verdict.Attestations);
            }
        }
    }

    /// <summary>For 30 days after an agency left Texas its law still binds (D27), and no Texas statute is cited to it.</summary>
    [Fact]
    public void The_law_of_a_state_left_is_applied_and_not_cited()
    {
        IReadOnlyList<EvidenceAppliedLaw> left = [new(EvidenceDispositionLaw.Texas, IsCited: false)];
        foreach (var kind in GovernedKinds)
        {
            foreach (var item in new[]
                     {
                         Of(EvidenceRetentionClasses.Contraband), Of(EvidenceRetentionClasses.Drugs), Of(EvidenceRetentionClasses.Biological),
                         Of(EvidenceRetentionClasses.SexualAssaultKit), Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.WeaponOffense),
                         Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.EmergencyDetention), Item,
                     })
            {
                foreach (var ground in Enum.GetValues<EvidenceReleaseGround>().Cast<EvidenceReleaseGround?>().Append(null))
                {
                    var terms = With(new() { Ground = ground });
                    var (there, gone) = (Check(kind, terms, item), Check(kind, terms, item with { Laws = left }));
                    Assert.Equal(there.Problems.Select(p => p.Code), gone.Problems.Select(p => p.Code));
                    Assert.Equal(there.ProsecutorAttests is null, gone.ProsecutorAttests is null);
                    foreach (var text in gone.Problems.Select(p => p.Message).Append(gone.ProsecutorAttests ?? string.Empty))
                    {
                        Assert.DoesNotContain("art.", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("Code", text, StringComparison.Ordinal);
                    }
                }
            }
        }
        // Were it both, what they say alike is said once, and their longer time counts.
        var both = Check(Deliver, Plain, Item with { Laws = [.. Texas, .. left] });
        GoesFrom(TakenIn.AddDays(31), both);
    }

    // ---- What a request records ----

    [Fact]
    public void State_terms_go_together_and_with_the_kind()
    {
        string? Problem(EvidenceDispositionKind kind, EvidenceStateTerms state) => state.ProblemFor(kind, Today)?.Term;
        var mailed = new EvidenceStateTerms { OwnerNotice = EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn = Today };

        Assert.Null(Problem(Destroy, new()));
        Assert.Null(Problem(Destroy, Notices));
        // A sentence with no defendant to notify is not the ground: each of the three notices is needed (art. 38.43(d)).
        Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), Problem(Destroy, Notices with { DefendantNoticeProvedOn = null }));
        Assert.Equal(nameof(EvidenceStateTerms.AttorneyNoticeMailedOn), Problem(Destroy, Notices with { AttorneyNoticeMailedOn = null }));
        Assert.Equal(nameof(EvidenceStateTerms.CourtNoticeMailedOn), Problem(Destroy, Notices with { CourtNoticeMailedOn = null }));
        // With the limitation period they are given where somebody was convicted, all three, and none where nobody was.
        Assert.Null(Problem(Destroy, new() { Ground = EvidenceReleaseGround.LimitationExpired }));
        Assert.Null(Problem(Destroy, Notices with { Ground = EvidenceReleaseGround.LimitationExpired }));
        Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), Problem(Destroy, new() { Ground = EvidenceReleaseGround.LimitationExpired, CourtNoticeMailedOn = Today }));
        Assert.Equal(nameof(EvidenceStateTerms.CourtNoticeMailedOn), Problem(Destroy, Notices with { Ground = EvidenceReleaseGround.LimitationExpired, CourtNoticeMailedOn = null }));
        Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), Problem(Destroy, Notices with { Ground = EvidenceReleaseGround.SpecimenNoCharge }));
        Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), Problem(Destroy, Notices with { Ground = null }));
        Assert.Equal(nameof(EvidenceStateTerms.RetentionNoticeOn), Problem(Destroy, new() { Ground = EvidenceReleaseGround.SpecimenAcquitted }));
        Assert.Equal(nameof(EvidenceStateTerms.RetentionNoticeOn), Problem(Destroy, new() { Ground = EvidenceReleaseGround.SpecimenNoCharge, RetentionNoticeOn = Today }));
        Assert.Equal(nameof(EvidenceStateTerms.Ground), Problem(EvidenceDispositionKind.Retain, new() { Ground = EvidenceReleaseGround.LimitationExpired }));
        Assert.Equal(nameof(EvidenceStateTerms.Ground), Problem(Destroy, new() { Ground = (EvidenceReleaseGround)99 }));

        Assert.Null(Problem(Destroy, mailed));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNoticeOn), Problem(Destroy, mailed with { OwnerNoticeOn = Today.AddDays(1) }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNoticeOn), Problem(Destroy, mailed with { OwnerNoticeOn = new DateOnly(226, 1, 1) }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNoticeOn), Problem(Destroy, mailed with { OwnerNoticeOn = null }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Destroy, mailed with { OwnerNotice = null }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Destroy, mailed with { OwnerNotice = (EvidenceOwnerNotice)99 }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Transfer, mailed));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Deliver, mailed));
        // After a notice at a release the law has the property delivered, sold or kept, and says nothing of destroying it.
        foreach (var kind in new[] { Deliver, Sale, Convert })
            Assert.Null(Problem(kind, mailed with { OwnerNotice = EvidenceOwnerNotice.AtRelease }));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Destroy, mailed with { OwnerNotice = EvidenceOwnerNotice.AtRelease }));
        // Nor of property whose owner nobody knows: it is sold or given away.
        var unknown = new EvidenceStateTerms { OwnerNotice = EvidenceOwnerNotice.OwnerUnknownLowValue, FairMarketValue = 5 };
        Assert.Null(Problem(Sale, unknown));
        Assert.Null(Problem(Convert, unknown));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNotice), Problem(Destroy, unknown));
        Assert.Equal(nameof(EvidenceStateTerms.OwnerNoticeOn), Problem(Sale, unknown with { OwnerNoticeOn = Today }));
        Assert.Equal(nameof(EvidenceStateTerms.FairMarketValue), Problem(Sale, unknown with { FairMarketValue = null }));

        foreach (var value in new[] { -1m, 1.005m, 100_000_000m })
            Assert.Equal(nameof(EvidenceStateTerms.FairMarketValue), Problem(Sale, new() { FairMarketValue = value }));
        Assert.Null(Problem(Sale, new() { FairMarketValue = EvidenceStateTerms.MaxFairMarketValue, SaleNoticeOn = Today, ReturnNoticeOn = Today }));
        // Every day is one that came, in a year that can be.
        foreach (var day in new[] { Today.AddDays(1), new DateOnly(226, 1, 1) })
        {
            Assert.Equal(nameof(EvidenceStateTerms.ReturnNoticeOn), Problem(Sale, new() { ReturnNoticeOn = day }));
            Assert.Equal(nameof(EvidenceStateTerms.SaleNoticeOn), Problem(Sale, new() { SaleNoticeOn = day }));
            Assert.Equal(nameof(EvidenceStateTerms.RetentionNoticeOn), Problem(Destroy, new() { Ground = EvidenceReleaseGround.SpecimenAcquitted, RetentionNoticeOn = day }));
            Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), Problem(Destroy, Notices with { DefendantNoticeProvedOn = day }));
            Assert.Equal(nameof(EvidenceStateTerms.AttorneyNoticeMailedOn), Problem(Destroy, Notices with { AttorneyNoticeMailedOn = day }));
            Assert.Equal(nameof(EvidenceStateTerms.CourtNoticeMailedOn), Problem(Destroy, Notices with { CourtNoticeMailedOn = day }));
        }
        foreach (var kind in new[] { Deliver, Destroy })
            Assert.Equal(nameof(EvidenceStateTerms.FairMarketValue), Problem(kind, new() { FairMarketValue = 5 }));
        Assert.Equal(nameof(EvidenceStateTerms.SaleNoticeOn), Problem(Destroy, new() { SaleNoticeOn = Today }));
        Assert.Equal(nameof(EvidenceStateTerms.ReturnNoticeOn), Problem(Destroy, new() { ReturnNoticeOn = Today }));
    }

    [Fact]
    public void An_order_is_named_by_its_court_and_number_together_and_goes_with_what_an_order_can_let_go()
    {
        var destroyed = Ordered with { DestructionMethodCode = "Incineration" };
        Assert.Null(destroyed.ProblemFor(Destroy, Today));
        Assert.Equal(nameof(Ordered.OrderNumber), (destroyed with { OrderNumber = null }).ProblemFor(Destroy, Today)?.Term);
        Assert.Equal(nameof(Ordered.OrderCourt), (destroyed with { OrderCourt = " " }).ProblemFor(Destroy, Today)?.Term);
        Assert.Null((destroyed with { OrderCourt = new string('c', EvidenceHold.CourtMaxLength), OrderNumber = new string('9', EvidenceHold.NumberMaxLength) }).ProblemFor(Destroy, Today));
        Assert.Equal(nameof(Ordered.OrderCourt), (destroyed with { OrderCourt = new string('c', EvidenceHold.CourtMaxLength + 1) }).ProblemFor(Destroy, Today)?.Term);
        Assert.Equal(nameof(Ordered.OrderNumber), (destroyed with { OrderNumber = new string('9', EvidenceHold.NumberMaxLength + 1) }).ProblemFor(Destroy, Today)?.Term);
        Assert.Equal(nameof(Ordered.OrderNumber), (Ordered with { ReviewOn = Today.AddYears(1) }).ProblemFor(EvidenceDispositionKind.Retain, Today)?.Term);
        Assert.Equal("State.OwnerNoticeOn", (destroyed with { State = new() { OwnerNotice = EvidenceOwnerNotice.Newspaper } }).ProblemFor(Destroy, Today)?.Term);
    }

    [Fact]
    public void An_events_attestations_are_kept_by_name_in_one_order()
    {
        Assert.Null(EvidenceAttestations.Write([]));
        Assert.Equal("SoldByLicensedDealer,NotClaimed", EvidenceAttestations.Write([EvidenceAttestation.NotClaimed, EvidenceAttestation.SoldByLicensedDealer, EvidenceAttestation.NotClaimed]));
        Assert.Equal([EvidenceAttestation.SoldByLicensedDealer, EvidenceAttestation.NotClaimed], EvidenceAttestations.Read("SoldByLicensedDealer,NotClaimed"));
        Assert.Empty(EvidenceAttestations.Read(null));
        // One a later version of the application wrote is passed over, not an error on the item's page.
        Assert.Equal([EvidenceAttestation.NotClaimed], EvidenceAttestations.Read("NotClaimed,SomethingNew"));
        var all = Enum.GetValues<EvidenceAttestation>();
        Assert.True(EvidenceAttestations.Write(all)!.Length <= EvidenceAttestations.MaxLength);
        Assert.All(all, a => Assert.StartsWith("Confirm that ", EvidenceAttestations.Asks(a), StringComparison.Ordinal));
    }
}
