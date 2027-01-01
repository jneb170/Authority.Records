using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// What stands in a disposition's way (roadmap 1.11, D11, D12, D14 and D16 to D18): the item's state, holds, retention and the law's floors for
/// every kind, the sign-offs each asks for, and the two settings.
/// </summary>
public sealed class EvidenceDispositionRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly DateOnly TakenIn = new(2026, 1, 5);
    private static readonly Guid Order = Guid.NewGuid();
    private static readonly EvidenceRetentionStanding Free = new(new DateOnly(2026, 6, 1), StillCounting: false, OnSignOff: false, CloseTimeUnknown: false);

    private static readonly EvidenceDispositionFacts Item = new(
        EvidenceStatus.InStorage, null, HasPendingAct: false, EvidenceRetentionClasses.General, EverHeldAsEvidence: true, [], Free, TakenIn, [],
        EvidenceDispositionSignOffs.Default, Today, EvidenceCustodyReason.Evidence, SeizureBasis: null, RecordedStolen: false, IsFromPawnshop: null, Laws: []);

    private static readonly EvidenceDispositionTerms Plain = new("No longer needed.");

    public static TheoryData<EvidenceDispositionKind> Kinds => new(Enum.GetValues<EvidenceDispositionKind>());

    /// <summary>The state and the terms a kind needs, so that only what a test changes can refuse it.</summary>
    private static (EvidenceDispositionTerms Terms, EvidenceDispositionFacts Item) Ready(EvidenceDispositionKind kind, EvidenceDispositionFacts? item = null)
    {
        var facts = item ?? Item;
        return kind switch
        {
            EvidenceDispositionKind.WriteOff => (Plain, facts with { Status = EvidenceStatus.Missing }),
            EvidenceDispositionKind.KeptByParty => (Plain with { PartyCode = "CrimeLaboratory", PartyReference = "L-7" },
                facts with { Status = EvidenceStatus.CheckedOut, HolderPartyCode = "CrimeLaboratory" }),
            EvidenceDispositionKind.Retain => (Plain with { ReviewOn = Today.AddYears(1) }, facts),
            EvidenceDispositionKind.TransferPermanently or EvidenceDispositionKind.DeliverForDisposition => (Plain with { PartyCode = "OtherAgency" }, facts),
            _ => (Plain, facts),
        };
    }

    private static string[] Refused(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, EvidenceDispositionFacts item) =>
        EvidenceDispositionRules.Check(kind, terms, item).Problems.Select(p => p.Code).ToArray();

    // ---- The kinds ----

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_item_nothing_holds_may_go_in_every_way_and_the_agencys_sign_offs_are_asked_but_to_keep_it(EvidenceDispositionKind kind)
    {
        var (terms, item) = Ready(kind);
        var verdict = EvidenceDispositionRules.Check(kind, terms, item);
        Assert.Empty(verdict.Problems);
        Assert.Equal(kind == EvidenceDispositionKind.Retain ? [] : EvidenceDispositionSignOffs.Default, verdict.SignOffs.Order());

        // What was never evidence needs nobody's sign-off by the setting.
        Assert.Empty(EvidenceDispositionRules.Check(kind, terms, item with { EverHeldAsEvidence = false }).SignOffs);
        // An agency that asks for one gets that one.
        Assert.Equal(kind == EvidenceDispositionKind.Retain ? [] : [EvidenceSignOffKind.CaseOfficer],
            EvidenceDispositionRules.Check(kind, terms, item with { AgencySignOffs = [EvidenceSignOffKind.CaseOfficer] }).SignOffs);
    }

    // ---- State ----

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_item_must_be_where_the_kind_ends_its_custody_from(EvidenceDispositionKind kind)
    {
        var (terms, ready) = Ready(kind);
        foreach (var status in Enum.GetValues<EvidenceStatus>())
        {
            var refused = Refused(kind, terms, ready with { Status = status, HolderPartyCode = null });
            // Held by an agency user, or by nobody the terms name, unless the kind takes it from there.
            var allowed = kind switch
            {
                EvidenceDispositionKind.WriteOff => status == EvidenceStatus.Missing,
                EvidenceDispositionKind.KeptByParty => false,
                _ => status == EvidenceStatus.InStorage,
            };
            Assert.Equal(allowed ? [] : [EvidenceDispositionCodes.State], refused);
        }
    }

    [Fact]
    public void Only_the_party_that_has_the_item_keeps_it_or_is_given_it_for_good()
    {
        var out1 = Item with { Status = EvidenceStatus.CheckedOut, HolderPartyCode = "CrimeLaboratory" };
        foreach (var kind in new[] { EvidenceDispositionKind.KeptByParty, EvidenceDispositionKind.TransferPermanently })
        {
            Assert.Empty(Refused(kind, Plain with { PartyCode = "CrimeLaboratory" }, out1));
            Assert.Equal([EvidenceDispositionCodes.State], Refused(kind, Plain with { PartyCode = "Court" }, out1));
        }
        Assert.Equal([EvidenceDispositionCodes.State], Refused(EvidenceDispositionKind.Destroy, Plain, out1));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_act_waiting_for_a_second_person_is_settled_first(EvidenceDispositionKind kind)
    {
        var (terms, item) = Ready(kind);
        Assert.Equal([EvidenceDispositionCodes.State], Refused(kind, terms, item with { HasPendingAct = true }));
    }

    // ---- Holds ----

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_hold_someone_placed_keeps_the_item_from_everything_but_being_kept(EvidenceDispositionKind kind)
    {
        var (terms, item) = Ready(kind);
        foreach (var reason in new[] { EvidenceHoldReason.CourtOrder, EvidenceHoldReason.LegalHold, EvidenceHoldReason.Prosecutor, EvidenceHoldReason.Other })
            Assert.Equal(kind == EvidenceDispositionKind.Retain ? [] : [EvidenceDispositionCodes.OnHold],
                Refused(kind, terms, item with { Holds = [new EvidenceHoldOnItem(reason, IsDerived: false, null)] }));
    }

    [Theory]
    [InlineData(EvidenceHoldReason.ReportOpen)]
    [InlineData(EvidenceHoldReason.ReportVoided)]
    [InlineData(EvidenceHoldReason.CaseOpen)]
    [InlineData(EvidenceHoldReason.ProsecutionPending)]
    public void What_the_records_hold_goes_back_or_away_only_with_the_prosecutors_sign_off_whatever_the_agency_asks(EvidenceHoldReason reason)
    {
        var item = Item with { Holds = [new EvidenceHoldOnItem(reason, IsDerived: true, null)], AgencySignOffs = [] };
        foreach (var kind in new[] { EvidenceDispositionKind.Destroy, EvidenceDispositionKind.Sale, EvidenceDispositionKind.DeliverForDisposition, EvidenceDispositionKind.ConvertToAgencyUse })
        {
            var (terms, facts) = Ready(kind, item);
            Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, terms, facts));
        }

        EvidenceDispositionVerdict Verdict(EvidenceDispositionKind kind, string? party = null)
        {
            var (terms, facts) = Ready(kind, item);
            return EvidenceDispositionRules.Check(kind, party is null ? terms : terms with { PartyCode = party }, facts);
        }
        Assert.Equal([EvidenceSignOffKind.Prosecutor], Verdict(EvidenceDispositionKind.ReturnToOwner).SignOffs);
        Assert.Empty(Verdict(EvidenceDispositionKind.ReturnToOwner).Problems);
        // To a court or a laboratory it goes; to anyone else, a party the agency added included, with the sign-off.
        foreach (var party in new[] { EvidenceParties.Court, EvidenceParties.CrimeLaboratory, EvidenceParties.StateCrimeLaboratory })
            Assert.Empty(Verdict(EvidenceDispositionKind.TransferPermanently, party).SignOffs);
        foreach (var party in new[] { "OtherAgency", "CountyCourt" })
            Assert.Equal([EvidenceSignOffKind.Prosecutor], Verdict(EvidenceDispositionKind.TransferPermanently, party).SignOffs);
        foreach (var kind in new[] { EvidenceDispositionKind.KeptByParty, EvidenceDispositionKind.WriteOff, EvidenceDispositionKind.Retain })
            Assert.Equal((0, 0), (Verdict(kind).Problems.Count, Verdict(kind).SignOffs.Count));
    }

    [Fact]
    public void An_order_lifts_its_own_hold_and_no_other_and_is_no_basis_for_an_item_it_does_not_hold()
    {
        var held = Item with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        var naming = Plain with { CourtOrderId = Order };
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(EvidenceDispositionKind.Destroy, Plain, held));
        Assert.Empty(Refused(EvidenceDispositionKind.Destroy, naming, held));

        // A second order, or anything else that holds it, still does.
        var second = new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Guid.NewGuid());
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(EvidenceDispositionKind.Destroy, naming, held with { Holds = [.. held.Holds, second] }));
        var placed = new EvidenceHoldOnItem(EvidenceHoldReason.LegalHold, IsDerived: false, null);
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(EvidenceDispositionKind.Destroy, naming, held with { Holds = [.. held.Holds, placed] }));

        // An order about something else lifts nothing here, and the item is refused though nothing holds it.
        Assert.Equal([EvidenceDispositionCodes.Order], Refused(EvidenceDispositionKind.Destroy, naming, Item));
        Assert.Equal([EvidenceDispositionCodes.Order, EvidenceDispositionCodes.OnHold],
            Refused(EvidenceDispositionKind.Destroy, naming with { CourtOrderId = Guid.NewGuid() }, held));
    }

    /// <summary>
    /// Two orders on one report that each say what becomes of an item would otherwise wait for each other for good (1.20 PR 10e-1). The other order's hold gives way only where it was read and
    /// leaves the item, and only to an order that itself says what becomes of it: never to one that merely covers the item, nor to nobody's order.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_order_that_was_read_and_leaves_the_item_lets_it_go_on_another_order_that_directs_it(EvidenceDispositionKind kind)
    {
        // Nobody rests keeping an item on an order; one a party kept, or written off, no order lets go.
        if (!EvidenceDispositionRules.TakesAnOrder(kind))
            return;
        var (terms, item) = Ready(kind);
        var directing = terms with { CourtOrderId = Order, OrderDirectsDisposition = true };
        EvidenceDispositionFacts Under(bool leaves, params EvidenceHoldOnItem[] more) => item with
        {
            Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order),
                new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Guid.NewGuid(), LeftToOtherOrders: leaves), .. more],
        };

        Assert.Empty(Refused(kind, directing, Under(leaves: true)));
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, directing, Under(leaves: false)));
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, directing with { OrderDirectsDisposition = false }, Under(leaves: true)));
        // The order named was answered as directing nothing: the tick on the request takes nothing from the other one, and its own hold it still lifts.
        var read = Under(leaves: true);
        var directsNothing = read with { Holds = [.. read.Holds.Select(h => h.CourtOrderId == Order ? h with { OrderDirectsNothing = true } : h)] };
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, directing, directsNothing));
        Assert.Empty(Refused(kind, directing, directsNothing with { Holds = [directsNothing.Holds[0]] }));
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, terms, Under(leaves: true)));
        Assert.Equal([EvidenceDispositionCodes.Order, EvidenceDispositionCodes.OnHold], Refused(kind, directing with { CourtOrderId = Guid.NewGuid() }, Under(leaves: true)));
        // A third order that nobody has read, and a hold that somebody placed, still hold it.
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, directing, Under(leaves: true, new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Guid.NewGuid()))));
        Assert.Equal([EvidenceDispositionCodes.OnHold], Refused(kind, directing, Under(leaves: true, new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: false, null))));
    }

    // ---- Retention and the law's floors ----

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_agencys_rules_gate_what_ends_the_item_and_not_what_sends_it_on(EvidenceDispositionKind kind)
    {
        var gated = kind is EvidenceDispositionKind.Destroy or EvidenceDispositionKind.Sale or EvidenceDispositionKind.DeliverForDisposition or EvidenceDispositionKind.ConvertToAgencyUse;
        var (terms, item) = Ready(kind, Item with { AgencySignOffs = [] });

        string[] With(EvidenceRetentionStanding retention) => Refused(kind, terms, item with { Retention = retention });
        string[] refusedWhenGated = gated ? [EvidenceDispositionCodes.NotEligible] : [];
        Assert.Equal(refusedWhenGated, With(Free with { StillCounting = true }));
        Assert.Equal(refusedWhenGated, With(Free with { FreeOn = Today.AddDays(1) }));
        Assert.Empty(With(Free with { FreeOn = Today }));

        IEnumerable<EvidenceSignOffKind> SignOffs(EvidenceRetentionStanding retention) =>
            EvidenceDispositionRules.Check(kind, terms, item with { Retention = retention }).SignOffs.Order();
        // No day frees it, so the people who know the case do, though the agency asks for nobody.
        Assert.Equal(gated ? [EvidenceSignOffKind.Prosecutor] : [], SignOffs(new(null, false, OnSignOff: true, false)));
        Assert.Equal(gated ? EvidenceDispositionSignOffs.Default : [], SignOffs(new(null, false, false, CloseTimeUnknown: true)));
        Assert.Empty(With(new(null, false, false, CloseTimeUnknown: true)));
        // And neither replaces the days that still count.
        Assert.Equal(refusedWhenGated, With(new(Today.AddDays(5), false, OnSignOff: true, CloseTimeUnknown: true)));
    }

    [Fact]
    public void The_laws_floor_stands_beside_the_agencys_rules_until_it_has_run_or_an_order_directs_the_disposition()
    {
        var kit = Item with
        {
            RetentionClass = EvidenceRetentionClasses.SexualAssaultKit, Floors = StateProfile.Texas.EvidenceRetentionFloors, TakenInOn = new DateOnly(1986, 12, 21),
        };
        // Forty years, whole: free the day after the anniversary.
        Assert.Equal([EvidenceDispositionCodes.NotEligible], Refused(EvidenceDispositionKind.Destroy, Plain, kit));
        Assert.Empty(Refused(EvidenceDispositionKind.Destroy, Plain, kit with { TakenInOn = new DateOnly(1986, 12, 20) }));
        // The floor is of its class alone, and time never ends the one of biological evidence.
        Assert.Empty(Refused(EvidenceDispositionKind.Destroy, Plain, kit with { RetentionClass = EvidenceRetentionClasses.General }));
        Assert.Equal([EvidenceDispositionCodes.NotEligible],
            Refused(EvidenceDispositionKind.Destroy, Plain, kit with { RetentionClass = EvidenceRetentionClasses.Biological, TakenInOn = new DateOnly(1950, 1, 1) }));

        // A return and a transfer are asked it too, but not one to a court or a laboratory, nor what keeps or accounts for the item.
        foreach (var kind in Enum.GetValues<EvidenceDispositionKind>())
        {
            var (terms, facts) = Ready(kind, kit);
            var asks = kind is not (EvidenceDispositionKind.KeptByParty or EvidenceDispositionKind.WriteOff or EvidenceDispositionKind.Retain);
            Assert.Equal(asks ? [EvidenceDispositionCodes.NotEligible] : [], Refused(kind, terms, facts));
        }
        Assert.Empty(Refused(EvidenceDispositionKind.TransferPermanently, Plain with { PartyCode = EvidenceParties.Court }, kit));

        // Only the order that holds it, directing the destruction itself, sets the floor aside.
        var ordered = kit with { Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.CourtOrder, IsDerived: true, Order)] };
        var naming = Plain with { CourtOrderId = Order };
        Assert.Equal([EvidenceDispositionCodes.NotEligible], Refused(EvidenceDispositionKind.Destroy, naming, ordered));
        Assert.Empty(Refused(EvidenceDispositionKind.Destroy, naming with { OrderDirectsDisposition = true }, ordered));
        // And the agency's own days with it: a kit whose floor has not run is kept by them as well.
        foreach (var retention in new[] { Free with { FreeOn = Today.AddYears(30) }, Free with { StillCounting = true } })
        {
            Assert.Equal([EvidenceDispositionCodes.NotEligible, EvidenceDispositionCodes.NotEligible],
                Refused(EvidenceDispositionKind.Destroy, naming, ordered with { Retention = retention }));
            Assert.Empty(Refused(EvidenceDispositionKind.Destroy, naming with { OrderDirectsDisposition = true }, ordered with { Retention = retention }));
        }
        // Whoever signs for an item no day frees still does.
        Assert.Equal(EvidenceDispositionSignOffs.Default, EvidenceDispositionRules.Check(EvidenceDispositionKind.Destroy, naming with { OrderDirectsDisposition = true },
            ordered with { AgencySignOffs = [], Retention = new(null, false, false, CloseTimeUnknown: true) }).SignOffs.Order());
        Assert.Contains(EvidenceDispositionCodes.NotEligible, Refused(EvidenceDispositionKind.Sale, naming with { OrderDirectsDisposition = true }, ordered));
        Assert.Contains(EvidenceDispositionCodes.NotEligible, Refused(EvidenceDispositionKind.Destroy, naming with { OrderDirectsDisposition = true }, kit));
    }

    [Fact]
    public void An_item_is_not_kept_until_a_day_that_has_come()
    {
        Assert.Equal([EvidenceDispositionCodes.ReviewDay], Refused(EvidenceDispositionKind.Retain, Plain with { ReviewOn = Today }, Item));
        Assert.Empty(Refused(EvidenceDispositionKind.Retain, Plain with { ReviewOn = Today.AddDays(1) }, Item));
    }

    [Fact]
    public void Contraband_and_drugs_are_never_sold_contraband_never_returned_and_drugs_only_with_the_prosecutors_sign_off()
    {
        var drugs = Item with { RetentionClass = EvidenceRetentionClasses.Drugs, AgencySignOffs = [] };
        var contraband = drugs with { RetentionClass = EvidenceRetentionClasses.Contraband };
        Assert.Equal([EvidenceDispositionCodes.UnlawfulReturn], Refused(EvidenceDispositionKind.Sale, Plain, drugs));
        Assert.Equal([EvidenceDispositionCodes.UnlawfulReturn], Refused(EvidenceDispositionKind.Sale, Plain, contraband));
        Assert.Equal([EvidenceDispositionCodes.UnlawfulReturn], Refused(EvidenceDispositionKind.ReturnToOwner, Plain, contraband));
        var returned = EvidenceDispositionRules.Check(EvidenceDispositionKind.ReturnToOwner, Plain, drugs);
        Assert.Empty(returned.Problems);
        Assert.Equal([EvidenceSignOffKind.Prosecutor], returned.SignOffs);
        Assert.Empty(Refused(EvidenceDispositionKind.Destroy, Plain, contraband));
    }

    [Fact]
    public void Everything_in_the_way_is_said_at_once_and_names_no_report_order_or_person()
    {
        var verdict = EvidenceDispositionRules.Check(EvidenceDispositionKind.Destroy, Plain with { CourtOrderId = Order }, Item with
        {
            HasPendingAct = true, Retention = Free with { StillCounting = true },
            Holds = [new EvidenceHoldOnItem(EvidenceHoldReason.ReportOpen, IsDerived: true, null)],
        });
        Assert.Equal([EvidenceDispositionCodes.State, EvidenceDispositionCodes.Order, EvidenceDispositionCodes.OnHold, EvidenceDispositionCodes.NotEligible],
            verdict.Problems.Select(p => p.Code));
        Assert.DoesNotContain(verdict.Problems, p => p.Message.Contains(Order.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    // ---- Where the rules leave an item ----

    [Fact]
    public void The_standing_tells_days_that_still_count_from_a_close_nobody_dated_and_a_rule_with_no_day()
    {
        var rules = EvidenceRetentionRules.FromSetting(null);
        EvidenceRetentionStanding Of(string retentionClass, EvidenceEnds ends, EvidenceCustodyReason reason = EvidenceCustodyReason.Evidence,
            IReadOnlyList<EvidenceRetentionFloor>? floors = null) =>
            EvidenceRetention.StandingOf(reason, retentionClass, TakenIn, ends, rules, floors ?? []);

        var closed = new DateOnly(2026, 3, 1);
        Assert.Equal(new(closed.AddDays(90), false, false, false), Of(EvidenceRetentionClasses.General, new(true, false, closed)));
        Assert.Equal(new(closed.AddDays(90), true, false, false), Of(EvidenceRetentionClasses.General, new(false, false, closed)));
        Assert.Equal(new(null, true, false, false), Of(EvidenceRetentionClasses.General, new(false, false, null)));
        Assert.Equal(new(null, false, false, true), Of(EvidenceRetentionClasses.General, new(true, true, null)));
        // One close is known and one is not: the days from the first count, and the sign-offs answer for the other.
        Assert.Equal(new(closed.AddDays(90), false, false, true), Of(EvidenceRetentionClasses.General, new(true, true, closed)));
        Assert.Equal(new(null, false, true, false), Of(EvidenceRetentionClasses.Biological, new(true, false, closed)));
        // What is counted from the intake does not wait for a report.
        Assert.Equal(new(TakenIn.AddDays(30), false, false, false), Of(EvidenceRetentionClasses.General, new(false, false, null), EvidenceCustodyReason.FoundProperty));
    }

    // ---- The two settings ----

    [Theory]
    [InlineData("None", "None")]
    [InlineData(" none ", "None")]
    [InlineData("prosecutor, CaseOfficer", "CaseOfficer,Prosecutor")]
    [InlineData("CaseOfficer", "CaseOfficer")]
    public void The_sign_offs_setting_reads_any_order_and_case(string value, string written)
    {
        Assert.True(EvidenceDispositionSignOffs.TryParse(value, out var kinds, out var error), error);
        Assert.Equal(written, EvidenceDispositionSignOffs.Write(kinds));
    }

    [Theory]
    [InlineData("")]
    [InlineData("None,Prosecutor")]
    [InlineData("Sheriff")]
    [InlineData("CaseOfficer,Sheriff")]
    [InlineData("0")]
    public void A_sign_offs_setting_that_cannot_be_read_is_refused_and_counts_as_both(string value)
    {
        Assert.False(EvidenceDispositionSignOffs.TryParse(value, out _, out var error));
        Assert.NotNull(error);
        Assert.Equal(EvidenceDispositionSignOffs.Default, EvidenceDispositionSignOffs.FromSetting(value));
        Assert.Equal(EvidenceDispositionSignOffs.Default, EvidenceDispositionSignOffs.FromSetting(null));
    }

    [Fact]
    public void While_a_looser_setting_waits_whoever_either_asks_for_is_asked()
    {
        Assert.Equal(EvidenceDispositionSignOffs.Default,
            EvidenceDispositionSignOffs.WhileLooseningWaits([EvidenceSignOffKind.CaseOfficer], [EvidenceSignOffKind.Prosecutor]));
        Assert.Equal([EvidenceSignOffKind.Prosecutor], EvidenceDispositionSignOffs.WhileLooseningWaits([EvidenceSignOffKind.Prosecutor], []));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Required", true)]
    [InlineData("anything else", true)]
    [InlineData("NotRequired", false)]
    public void A_destruction_is_witnessed_unless_the_agency_says_not(string? value, bool required) =>
        Assert.Equal(required, EvidenceDestructionWitness.IsRequired(value));
}
