using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// What an item needs before it goes back to its owner (roadmap 1.11, D17 and D18): what every state's agency checks, and each Texas rule: the
/// court's order for an offense's weapon and for stolen property someone contests or a pawnshop had, the written request for a firearm taken in an
/// emergency detention, and biological evidence, which goes back only as an order directs.
/// </summary>
public sealed class EvidenceReturnRulesTests
{
    private const EvidenceDispositionKind Return = EvidenceDispositionKind.ReturnToOwner;

    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly DateOnly TakenIn = new(2026, 1, 5);
    private static readonly Guid Order = Guid.NewGuid();
    private static readonly IReadOnlyList<EvidenceAppliedLaw> Texas = [new(EvidenceDispositionLaw.Texas, IsCited: true)];

    private static readonly EvidenceDispositionFacts Item = new(
        EvidenceStatus.InStorage, null, HasPendingAct: false, EvidenceRetentionClasses.General, EverHeldAsEvidence: false, [],
        new EvidenceRetentionStanding(TakenIn.AddYears(90), StillCounting: true, OnSignOff: false, CloseTimeUnknown: false), TakenIn, StateProfile.Texas.EvidenceRetentionFloors, [], Today,
        EvidenceCustodyReason.Evidence, SeizureBasis: null, RecordedStolen: false, IsFromPawnshop: null, Texas);

    private static readonly EvidenceDispositionTerms Plain = new("The owner asked for it.", RecipientNameId: Guid.NewGuid());
    private static readonly EvidenceDispositionTerms Ordered = Plain with { OrderCourt = "County Court at Law 2", OrderNumber = "26-114" };

    /// <summary>An order of the register that covers the item, and what it says of it.</summary>
    private static readonly EvidenceDispositionTerms Registered = Plain with { CourtOrderId = Order };

    private static readonly EvidenceDispositionTerms Directed = Registered with { OrderDirectsDisposition = true };

    public static TheoryData<string> Classes => new(EvidenceRetentionClasses.All);

    private static EvidenceDispositionFacts Of(string retentionClass, EvidenceSeizureBasis? basis = null) =>
        Item with { RetentionClass = retentionClass, SeizureBasis = basis };

    private static EvidenceDispositionFacts UnderOrder(EvidenceDispositionFacts item) =>
        item with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };

    private static EvidenceDispositionTerms Contested(bool? contested) => Plain with { State = new() { OwnershipContested = contested } };

    private static EvidenceDispositionVerdict Check(EvidenceDispositionTerms terms, EvidenceDispositionFacts item) => EvidenceDispositionRules.Check(Return, terms, item);

    private static void Goes(EvidenceDispositionTerms terms, EvidenceDispositionFacts item)
    {
        var verdict = Check(terms, item);
        Assert.Empty(verdict.Problems);
        Assert.Null(verdict.NotBefore);
    }

    /// <summary>The state's law refuses it, once, in words that hold <paramref name="says"/>.</summary>
    private static void Refused(string says, EvidenceDispositionTerms terms, EvidenceDispositionFacts item)
    {
        var problem = Assert.Single(Check(terms, item).Problems);
        Assert.Equal(EvidenceDispositionCodes.State, problem.Code);
        Assert.Contains(says, problem.Message, StringComparison.Ordinal);
    }

    // ---- Every state ----

    [Theory]
    [MemberData(nameof(Classes))]
    public void Whoever_gives_an_item_back_says_it_is_not_reported_stolen_and_of_a_weapon_that_they_may_have_it(string retentionClass)
    {
        var weapon = retentionClass is EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon;
        foreach (var laws in new[] { [], Texas })
        {
            var item = Of(retentionClass, weapon ? EvidenceSeizureBasis.Other : null) with { Laws = laws, Floors = [] };
            Assert.Equal(weapon ? [EvidenceAttestation.StolenCheckMade, EvidenceAttestation.RecipientMayPossessWeapon] : [EvidenceAttestation.StolenCheckMade],
                Check(Plain, item).Attestations.Order());
        }
        // Nothing of the kind is asked where nobody is given the item.
        Assert.Empty(EvidenceDispositionRules.Check(EvidenceDispositionKind.Destroy, Plain with { RecipientNameId = null }, Of(retentionClass) with { Laws = [], Floors = [] }).Attestations);
    }

    [Fact]
    public void Contraband_goes_back_to_nobody_and_drugs_only_where_the_prosecutor_says_who_gets_them_may_have_them()
    {
        foreach (var laws in new[] { [], Texas })
        {
            foreach (var terms in new[] { Plain, Ordered, Directed })
                Assert.Contains(EvidenceDispositionCodes.UnlawfulReturn, Check(terms, UnderOrder(Of(EvidenceRetentionClasses.Contraband)) with { Laws = laws }).Problems.Select(p => p.Code));

            // Nobody else's sign-off is asked by this agency, and no court's order by any law.
            var drugs = Check(Plain, Of(EvidenceRetentionClasses.Drugs) with { Laws = laws });
            Assert.Empty(drugs.Problems);
            Assert.Equal([EvidenceSignOffKind.Prosecutor], drugs.SignOffs);
            Assert.Equal(EvidenceDispositionRules.MayPossessDrugs, drugs.ProsecutorAttests);
        }
        Assert.Null(Check(Plain, Item).ProsecutorAttests);
    }

    [Fact]
    public void A_state_whose_law_is_not_on_file_asks_none_of_what_Texas_does()
    {
        foreach (var item in new[]
                 {
                     Of(EvidenceRetentionClasses.Firearm), Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.WeaponOffense),
                     Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.EmergencyDetention), Of(EvidenceRetentionClasses.Biological),
                     Item with { RecordedStolen = true }, Item with { RecordedStolen = true, IsFromPawnshop = true },
                 })
            Goes(Plain, item with { Laws = [], Floors = [] });
    }

    // ---- Texas: property like any other ----

    [Fact]
    public void Property_nobody_contests_goes_back_at_once_however_long_the_agency_keeps_what_it_destroys()
    {
        foreach (var reason in Enum.GetValues<EvidenceCustodyReason>())
            Goes(Plain, Item with { CustodyReason = reason });
        Goes(Contested(false), Item);
        // Whose it is, is a court's to say; no article of the law is about property that is not stolen.
        foreach (var item in new[] { Item, Of(EvidenceRetentionClasses.Drugs) })
        {
            var problem = Assert.Single(Check(Contested(true), item).Problems);
            Assert.Equal("Property whose ownership is contested goes back only on a court's order: name the court and the order's number.", problem.Message);
        }
        Goes(Contested(true) with { OrderCourt = Ordered.OrderCourt, OrderNumber = Ordered.OrderNumber }, Item);
    }

    // ---- Texas: stolen property (art. 47.01) ----

    [Theory]
    [InlineData(null, null, "came from a pawnshop is not recorded")]
    [InlineData(null, false, "came from a pawnshop is not recorded")]
    [InlineData(false, null, "Say whether anyone contests who owns the stolen item (Code of Criminal Procedure art. 47.01).")]
    [InlineData(false, true, "A stolen item whose ownership is contested goes back only on a court's order: name the court and the order's number (Code of Criminal Procedure art. 47.01).")]
    [InlineData(false, false, null)]
    [InlineData(true, null, "A stolen item that came from a pawnshop goes back only on a court's order")]
    [InlineData(true, false, "A stolen item that came from a pawnshop goes back only on a court's order")]
    public void A_stolen_item_needs_a_courts_order_where_someone_contests_it_or_a_pawnshop_had_it(bool? pawnshop, bool? contested, string? refused)
    {
        // Medication too: that the person may have it, which the prosecutor says, is not that it is theirs.
        foreach (var retentionClass in new[] { EvidenceRetentionClasses.General, EvidenceRetentionClasses.Drugs })
        {
            var stolen = Of(retentionClass) with { RecordedStolen = true, IsFromPawnshop = pawnshop };
            if (refused is null)
                Goes(Contested(contested), stolen);
            else
                Refused(refused, Contested(contested), stolen);

            // A court's order settles all of it: one named, or one of the register that directs the return.
            var state = Contested(contested).State;
            Goes(Ordered with { State = state }, stolen);
            Goes(Directed with { State = state }, UnderOrder(stolen));
            if (refused is not null)
                Refused(refused, Registered with { State = state }, UnderOrder(stolen));
        }
    }

    [Fact]
    public void An_item_a_pawnshop_had_is_stolen_property_though_no_report_says_so() =>
        Refused("art. 47.01", Contested(false), Item with { IsFromPawnshop = true });

    // ---- Texas: weapons (arts. 18.19 and 18.191) ----

    [Theory]
    [InlineData(EvidenceRetentionClasses.Firearm)]
    [InlineData(EvidenceRetentionClasses.Weapon)]
    public void A_weapon_seized_with_an_offense_goes_back_on_a_courts_order_and_a_stolen_one_as_stolen_property_does(string retentionClass)
    {
        var weapon = Of(retentionClass, EvidenceSeizureBasis.WeaponOffense);
        Refused("A weapon seized with an offense goes back only on a court's order: name the court and the order's number (Code of Criminal Procedure art. 18.19).", Plain, weapon);
        Goes(Ordered, weapon);
        Goes(Directed, UnderOrder(weapon));
        Refused("art. 18.19", Registered, UnderOrder(weapon));

        Goes(Contested(false), weapon with { RecordedStolen = true, IsFromPawnshop = false });
        Refused("art. 47.01", Contested(true), weapon with { RecordedStolen = true, IsFromPawnshop = false });
        Refused("art. 47.01", Contested(false), weapon with { IsFromPawnshop = true });

        Refused("Why the weapon was seized is not recorded", Plain, Of(retentionClass));
        Goes(Ordered, Of(retentionClass));
        Goes(Plain, Of(retentionClass, EvidenceSeizureBasis.Other));
    }

    [Fact]
    public void A_firearm_taken_in_an_emergency_detention_goes_back_on_a_written_request()
    {
        var firearm = Of(EvidenceRetentionClasses.Firearm, EvidenceSeizureBasis.EmergencyDetention);
        Refused("A firearm taken in an emergency detention goes back on a written request: give the day of it (Code of Criminal Procedure art. 18.191).", Plain, firearm);
        Goes(Plain with { State = new() { ReturnRequestedOn = Today } }, firearm);
        Goes(Ordered, firearm);
        // The article is about firearms.
        Goes(Plain, Of(EvidenceRetentionClasses.Weapon, EvidenceSeizureBasis.EmergencyDetention));
        // A stolen one is asked about as both.
        Refused("art. 47.01", Plain with { State = new() { ReturnRequestedOn = Today, OwnershipContested = true } }, firearm with { RecordedStolen = true, IsFromPawnshop = false });
    }

    // ---- Texas: biological evidence (the owner, 22 December 2026) ----

    [Theory]
    [InlineData(EvidenceRetentionClasses.Biological)]
    [InlineData(EvidenceRetentionClasses.SexualAssaultKit)]
    public void Biological_evidence_goes_back_only_where_an_order_of_the_register_directs_it(string retentionClass)
    {
        // However old: no passing of time and no ground of the law is for a return.
        var swab = Of(retentionClass) with { TakenInOn = new DateOnly(1950, 1, 5) };
        foreach (var (terms, item) in new[] { (Plain, swab), (Ordered, swab), (Registered, UnderOrder(swab)) })
            Refused("Biological evidence goes back to its owner only where an order in the court order register directs its return.", terms, item);
        Goes(Directed, UnderOrder(swab));
        // The order lifts the years of a kit taken in last month too.
        Goes(Directed, UnderOrder(swab) with { TakenInOn = Today.AddMonths(-1) });
    }

    // ---- An agency that left Texas ----

    [Fact]
    public void The_law_of_the_state_an_agency_left_is_applied_and_never_cited()
    {
        var left = Item with { Laws = [new(EvidenceDispositionLaw.Texas, IsCited: false)] };
        foreach (var item in new[]
                 {
                     left with { RetentionClass = EvidenceRetentionClasses.Firearm, SeizureBasis = EvidenceSeizureBasis.WeaponOffense },
                     left with { RetentionClass = EvidenceRetentionClasses.Firearm, SeizureBasis = EvidenceSeizureBasis.EmergencyDetention },
                     left with { RetentionClass = EvidenceRetentionClasses.Firearm }, left with { RecordedStolen = true },
                     left with { RecordedStolen = true, IsFromPawnshop = true }, left with { RecordedStolen = true, IsFromPawnshop = false },
                     left with { RetentionClass = EvidenceRetentionClasses.Biological },
                 })
        {
            var problem = Assert.Single(Check(Plain, item).Problems);
            Assert.DoesNotContain("Code of", problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Texas", problem.Message, StringComparison.Ordinal);
        }
    }

    // ---- What the state asks to be told ----

    [Fact]
    public void What_is_said_of_a_return_is_for_a_return_and_the_grounds_and_notices_are_not()
    {
        static string? Problem(EvidenceDispositionKind kind, EvidenceStateTerms state) => state.ProblemFor(kind, Today)?.Term;
        var asked = new EvidenceStateTerms { ReturnRequestedOn = Today.AddDays(-3) };
        Assert.Null(Problem(Return, asked with { OwnershipContested = true }));
        Assert.Equal(nameof(asked.ReturnRequestedOn), Problem(EvidenceDispositionKind.Sale, asked));
        Assert.Equal(nameof(asked.ReturnRequestedOn), Problem(Return, new() { ReturnRequestedOn = Today.AddDays(1) }));
        Assert.Equal(nameof(asked.ReturnRequestedOn), Problem(Return, new() { ReturnRequestedOn = new DateOnly(1026, 12, 1) }));
        foreach (var contested in new[] { true, false })
            Assert.Equal(nameof(asked.OwnershipContested), Problem(EvidenceDispositionKind.Destroy, new() { OwnershipContested = contested }));
        foreach (var ground in Enum.GetValues<EvidenceReleaseGround>())
            Assert.Equal(nameof(asked.Ground), Problem(Return, new() { Ground = ground }));
        Assert.False(asked.IsEmpty);
        Assert.False(new EvidenceStateTerms { OwnershipContested = false }.IsEmpty);
    }

    // ---- Biological evidence the law does not have kept (the owner, 22 December 2026) ----

    [Fact]
    public void Biological_evidence_the_law_does_not_have_kept_goes_on_the_prosecutors_document_alone_and_a_kit_never_does()
    {
        var terms = new EvidenceDispositionTerms("Case dismissed.", DestructionMethodCode: "Incineration", State: new() { Ground = EvidenceReleaseGround.NotKept });
        Assert.Null(terms.ProblemFor(EvidenceDispositionKind.Destroy, Today));
        var free = new EvidenceRetentionStanding(TakenIn, StillCounting: false, OnSignOff: true, CloseTimeUnknown: false);
        var verdict = EvidenceDispositionRules.Check(EvidenceDispositionKind.Destroy, terms, Of(EvidenceRetentionClasses.Biological) with { TakenInOn = Today.AddDays(-1), Retention = free });
        Assert.Empty(verdict.Problems);
        Assert.Null(verdict.NotBefore);
        Assert.Contains(EvidenceSignOffKind.Prosecutor, verdict.SignOffs);
        Assert.Equal("the law does not have the item kept: it is no blood or urine of an intoxication case, and either it is evidence of no felony or the case ended in an "
            + "acquittal or a dismissal and nobody is still sought for the offense (Code of Criminal Procedure art. 38.43)", verdict.ProsecutorAttests);
        Assert.Empty(verdict.Attestations);

        var kit = EvidenceDispositionRules.Check(EvidenceDispositionKind.Destroy, terms, Of(EvidenceRetentionClasses.SexualAssaultKit) with { TakenInOn = new DateOnly(1950, 1, 5), Retention = free });
        Assert.Contains(kit.Problems, p => p.Message.StartsWith("A sexual assault kit goes only once the limitation period", StringComparison.Ordinal));
        // It takes no notice: nobody was convicted, or the law keeps nothing to tell them of.
        Assert.Equal(nameof(EvidenceStateTerms.DefendantNoticeProvedOn), (terms.State! with { DefendantNoticeProvedOn = Today }).ProblemFor(EvidenceDispositionKind.Destroy, Today)?.Term);
        Assert.Equal(nameof(EvidenceStateTerms.RetentionNoticeOn), (terms.State! with { RetentionNoticeOn = Today }).ProblemFor(EvidenceDispositionKind.Destroy, Today)?.Term);
    }
}
