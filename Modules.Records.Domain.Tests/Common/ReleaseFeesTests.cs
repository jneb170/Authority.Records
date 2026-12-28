using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// The cost of a public information request (Documents/specs/3.4-letters-and-fees.md, "Fees"). Every expected amount
/// here is worked by hand, in the comment beside it, from Gov't Code 552.261, 552.2615, 552.262 and 552.263 (read on
/// tcss.legis.texas.gov) and 1 Tex. Admin. Code 70.3 and 70.7 (as reprinted in the Attorney General's Public
/// Information Act Handbook 2026, pages 204 to 222), all read on 2026-12-28. A changed rate fails here until the
/// provision is read again.
/// </summary>
public sealed class ReleaseFeesTests
{
    private static readonly ReleaseFeeRules Texas = StateProfile.Texas.ReleaseFeeRules!;
    private static readonly ReleaseFeeRates State = Texas.StateRates;

    private static ReleaseFeeLineInput Pages(long n) => new(ReleaseFees.StandardPage, n);
    private static ReleaseFeeLineInput Labor(long quarterHours, string? purpose = null) => new(ReleaseFees.Labor, quarterHours, Purpose: purpose);
    private static ReleaseFeeLineInput Cost(string kind, long cents, string? note = null) => new(kind, 0, cents, Note: note);

    private static ReleaseFeeResult Texan(bool separate, params ReleaseFeeLineInput[] lines) =>
        ReleaseFees.Calculate(lines, State, Texas, separate);

    private static long Amount(ReleaseFeeResult result, string kind) => result.Lines.Where(l => l.Kind == kind).Sum(l => l.AmountCents);

    [Fact]
    public void The_state_rates_are_those_of_rule_70_3()
    {
        // 70.3(b)(1) $.10; (b)(2)(L) $.50; (A), (E), (F) $1.00; (G) $3.00; (J) $2.50; (K) $1.00; (d)(1) $15; (c)(1) $28.50;
        // (e)(3) 20%; (h)(3) mainframe $10 and midsize $1.50 a CPU minute, client/server $2.20 and PC or LAN $1.00 a clock hour.
        var expected = new Dictionary<string, long>
        {
            [ReleaseFees.StandardPage] = 10, [ReleaseFees.OversizePage] = 50, [ReleaseFees.Disc] = 100, [ReleaseFees.Dvd] = 300,
            [ReleaseFees.VhsTape] = 250, [ReleaseFees.AudioCassette] = 100, [ReleaseFees.Labor] = 1500,
            [ReleaseFees.Programming] = 2850, [ReleaseFees.OverheadPercent] = 20, [ReleaseFees.Mainframe] = 1000,
            [ReleaseFees.Midsize] = 150, [ReleaseFees.ClientServer] = 220, [ReleaseFees.Pc] = 100,
        };
        Assert.Equal(expected.Keys.Order(), ReleaseFees.Rated.Select(r => r.Code).Order());
        Assert.All(expected, e => Assert.Equal(e.Value, State[e.Key]));
    }

    [Fact]
    public void The_fixed_amounts_and_days_are_the_statutes()
    {
        Assert.Equal(4000, Texas.StatementOverCents); // 552.2615(a): "exceeds $40"
        Assert.Equal(50, Texas.PagesWithoutLabor); // 552.261(a): "50 or fewer pages of paper records"
        Assert.Equal(10, Texas.AnswerBusinessDays); // 552.2615(b): "within 10 business days after the date the statement is sent"
        Assert.Equal(20, Texas.UpdatedStatementPercent); // 552.2615(c), (d)(2): "20 percent or more"
        Assert.Equal(10000, Texas.DepositOverCents); // 552.263(a)(2)(A): "exceed $100, if ... more than 15 full-time employees"
        Assert.Equal(5000, Texas.SmallBodyDepositOverCents); // 552.263(a)(2)(B): "$50, if ... fewer than 16"
        Assert.Equal(10000, Texas.EarlierUnpaidOverCents); // 552.263(c): "if those unpaid amounts exceed $100"
        Assert.Equal(10, Texas.DepositBusinessDays); // 552.263(f): "before the 10th business day after the date the deposit or bond is required"
        Assert.Equal(60, Texas.UnpaidWithdrawalDays); // 552.221(e): "on or before the 60th day"
        Assert.Equal(10, Texas.ProductionAfterAnswerBusinessDays); // 70.7(h)
        Assert.Equal(25, Texas.LocalCeilingPercent); // 552.262(a): not "greater than 25 percent more"
        Assert.Null(new StateProfile("OK").ReleaseFeeRules);
    }

    [Fact]
    public void Fifty_pages_are_charged_by_the_page_only_and_fifty_one_take_labor_and_overhead()
    {
        // 50 pages x $.10 = $5.00; an hour of labor is typed and not charged (552.261(a)); so no overhead either.
        var fifty = Texan(false, Pages(50), Labor(4));
        Assert.True(fifty.PageRuleApplied);
        Assert.Equal(500, fifty.TotalCents);
        Assert.Equal(0, Amount(fifty, ReleaseFees.Labor));
        Assert.Contains("552.261(a)", fifty.Lines.Single(l => l.Kind == ReleaseFees.Labor).Rule);
        Assert.DoesNotContain(fifty.Lines, l => l.Kind == ReleaseFees.Overhead);

        // 51 pages x $.10 = $5.10; 1 hour = $15.00; overhead 20% of $15.00 = $3.00; total $23.10.
        var fiftyOne = Texan(false, Pages(51), Labor(4));
        Assert.False(fiftyOne.PageRuleApplied);
        Assert.Equal(510 + 1500 + 300, fiftyOne.TotalCents);
        Assert.All(fiftyOne.Lines, l => Assert.Null(l.Rule));
    }

    [Fact]
    public void Fifty_pages_in_two_buildings_or_remote_storage_take_labor()
    {
        // 552.261(a)(1), (2): $5.00 + $15.00 + $3.00 = $23.00.
        var result = Texan(true, Pages(50), Labor(4));
        Assert.False(result.PageRuleApplied);
        Assert.Equal(2300, result.TotalCents);
    }

    [Fact]
    public void Supplies_retrieval_and_the_card_fee_go_at_fifty_pages_and_stay_at_fifty_one()
    {
        ReleaseFeeLineInput[] extras =
        [
            Cost(ReleaseFees.Supplies, 250, "A box"), Cost(ReleaseFees.Retrieval, 1200), Cost(ReleaseFees.CardFee, 75),
            Cost(ReleaseFees.Postage, 480),
        ];
        // 50 pages: $5.00 and the postage $4.80 = $9.80; the rest is typed and not charged.
        var fifty = Texan(false, [Pages(50), .. extras]);
        Assert.Equal(500 + 480, fifty.TotalCents);
        Assert.All(fifty.Lines.Where(l => l.Kind is ReleaseFees.Supplies or ReleaseFees.Retrieval or ReleaseFees.CardFee),
            l => { Assert.Equal(0, l.AmountCents); Assert.NotNull(l.Rule); });
        // What was typed is kept for the form, so nothing is typed again when the pages turn out to be more.
        Assert.Equal(250, fifty.Lines.Single(l => l.Kind == ReleaseFees.Supplies).CostCents);
        // 51 pages: $5.10 + $2.50 + $12.00 + $0.75 + $4.80 = $25.15.
        Assert.Equal(510 + 250 + 1200 + 75 + 480, Texan(false, [Pages(51), .. extras]).TotalCents);
        // 50 pages in remote storage: the limit is lifted whole. $5.00 + $2.50 + $12.00 + $0.75 + $4.80 = $25.05.
        Assert.Equal(500 + 250 + 1200 + 75 + 480, Texan(true, [Pages(50), .. extras]).TotalCents);
    }

    [Fact]
    public void Oversize_pages_count_as_paper_and_a_disc_makes_it_more_than_a_request_for_paper()
    {
        // 30 standard and 20 oversize are 50 pages of paper: $3.00 + $10.00, no labor.
        Assert.Equal(300 + 1000, Texan(false, Pages(30), new(ReleaseFees.OversizePage, 20), Labor(2)).TotalCents);
        // 31 and 20 are 51: $3.10 + $10.00 + half an hour $7.50 + overhead $1.50 = $22.10.
        Assert.Equal(310 + 1000 + 750 + 150, Texan(false, Pages(31), new(ReleaseFees.OversizePage, 20), Labor(2)).TotalCents);
        // 10 pages and a CD: not a request for 50 or fewer pages of paper (70.9, table 2). $1.00 + $1.00 + $7.50 + $1.50 = $11.00.
        Assert.Equal(100 + 100 + 750 + 150, Texan(false, Pages(10), new(ReleaseFees.Disc, 1), Labor(2)).TotalCents);
        // Labor alone, for records sent as files: no page of paper, so the page rule does not reach it. $15.00 + $3.00.
        Assert.Equal(1800, Texan(false, Labor(4)).TotalCents);
    }

    [Fact]
    public void Overhead_is_twenty_percent_of_labor_and_programming_as_in_the_rules_example()
    {
        // 70.3(e)(3): "$15.00 + $28.50 = $43.50 x .20 = $8.70".
        var result = Texan(false, Labor(4), new(ReleaseFees.Programming, 4));
        Assert.Equal(870, Amount(result, ReleaseFees.Overhead));
        Assert.Equal(1500 + 2850 + 870, result.TotalCents);
        // One hour of each alone: $3.00 and $5.70.
        Assert.Equal(300, Amount(Texan(false, Labor(4)), ReleaseFees.Overhead));
        Assert.Equal(570, Amount(Texan(false, new ReleaseFeeLineInput(ReleaseFees.Programming, 4)), ReleaseFees.Overhead));
    }

    [Fact]
    public void There_is_no_overhead_without_labor_charged()
    {
        // 60 pages and a DVD: $6.00 + $3.00, nothing else.
        var result = Texan(false, Pages(60), new(ReleaseFees.Dvd, 1));
        Assert.Equal(900, result.TotalCents);
        Assert.DoesNotContain(result.Lines, l => l.Kind == ReleaseFees.Overhead);
        // Labor that is typed and not charged brings none either.
        Assert.DoesNotContain(Texan(false, Pages(60), Labor(8, ReleaseFees.DecideOrRuling)).Lines, l => l.Kind == ReleaseFees.Overhead);
    }

    [Fact]
    public void Labor_is_counted_in_quarter_hours_rounded_half_up_at_the_line()
    {
        // A quarter hour at $15.00 is $3.75; at $28.50 it is $7.125, which is $7.13.
        Assert.Equal(375, Amount(Texan(false, Pages(60), Labor(1)), ReleaseFees.Labor));
        Assert.Equal(713, Amount(Texan(false, new ReleaseFeeLineInput(ReleaseFees.Programming, 1)), ReleaseFees.Programming));
        // Overhead on $7.13 is $1.426, which is $1.43.
        Assert.Equal(143, Amount(Texan(false, new ReleaseFeeLineInput(ReleaseFees.Programming, 1)), ReleaseFees.Overhead));
    }

    [Fact]
    public void No_labor_for_deciding_what_to_withhold_nor_for_blacking_out_what_no_mandatory_exception_covers()
    {
        // 70.3(d)(3), (4). 80 pages $8.00; locating half an hour $7.50; blacking out mandatory half an hour $7.50;
        // two hours deciding and an hour blacking out by choice are not charged; overhead 20% of $15.00 = $3.00. Total $26.00.
        var result = Texan(false, Pages(80), Labor(2), Labor(2, ReleaseFees.RedactMandatory), Labor(8, ReleaseFees.DecideOrRuling),
            Labor(4, ReleaseFees.RedactChosen));
        Assert.Equal(800 + 750 + 750 + 300, result.TotalCents);
        Assert.Contains("70.3(d)(3)", result.Lines.Single(l => l.Purpose == ReleaseFees.DecideOrRuling).Rule);
        Assert.Contains("70.3(d)(4)", result.Lines.Single(l => l.Purpose == ReleaseFees.RedactChosen).Rule);
    }

    [Fact]
    public void Computer_time_is_billed_on_the_actual_seconds()
    {
        // 70.3(h)(4): 20 seconds of a mainframe, "$10 / 60 x 20 = $3.33".
        Assert.Equal(333, Texan(false, new ReleaseFeeLineInput(ReleaseFees.Mainframe, 20)).TotalCents);
        // Midsize, 90 seconds: $1.50 x 1.5 = $2.25. Client/server, half an hour: $1.10. PC, 3 minutes: $1.00 / 20 = $0.05.
        Assert.Equal(225, Texan(false, new ReleaseFeeLineInput(ReleaseFees.Midsize, 90)).TotalCents);
        Assert.Equal(110, Texan(false, new ReleaseFeeLineInput(ReleaseFees.ClientServer, 1800)).TotalCents);
        Assert.Equal(5, Texan(false, new ReleaseFeeLineInput(ReleaseFees.Pc, 180)).TotalCents);
    }

    [Fact]
    public void The_handbooks_examples_come_out_as_printed()
    {
        // Handbook 2026, page 52, example 1: 120 pages $12.00, 1.5 hours $22.50, overhead $4.50: $39.00.
        Assert.Equal(3900, Texan(false, Pages(120), Labor(6)).TotalCents);
        // Example 2: labor .5 h $7.50, programming .5 h $14.25, labor .5 h $7.50, overhead 20% of $29.25 = $5.85,
        // client/server .5 h $1.10, one CD $1.00: $37.20.
        var two = Texan(false, Labor(2), new(ReleaseFees.Programming, 2), Labor(2), new(ReleaseFees.ClientServer, 1800), new(ReleaseFees.Disc, 1));
        Assert.Equal(585, Amount(two, ReleaseFees.Overhead));
        Assert.Equal(3720, two.TotalCents);
        // Example 3 prints $0.18 for .05 hours of a client/server at $2.20, which is $0.11; the rest is as printed:
        // 80 pages $8.00, labor $7.50 + $7.50 + $3.75, overhead $3.75, one CD $1.00. $31.61, not the printed $31.68.
        var three = Texan(false, Pages(80), Labor(2), Labor(2, ReleaseFees.RedactMandatory), Labor(1), new(ReleaseFees.ClientServer, 180), new(ReleaseFees.Disc, 1));
        Assert.Equal(3161, three.TotalCents);
    }

    [Fact]
    public void The_other_media_are_charged_at_the_rate_or_at_cost_and_another_laws_charge_as_typed()
    {
        // 2 CDs $2.00, a DVD $3.00, a VHS tape $2.50, 3 audio cassettes $3.00, a drive at its cost $14.99, a crash report $6.00.
        var result = Texan(false, new(ReleaseFees.Disc, 2), new(ReleaseFees.Dvd, 1), new(ReleaseFees.VhsTape, 1), new(ReleaseFees.AudioCassette, 3),
            Cost(ReleaseFees.OtherMedia, 1499, "USB drive"), Cost(ReleaseFees.OtherLaw, 600, "Transp. Code 550.065"));
        Assert.Equal(200 + 300 + 250 + 300 + 1499 + 600, result.TotalCents);
        // What another law sets stays beside 50 pages or fewer: it is outside rule 70.3.
        Assert.Equal(100 + 600, Texan(false, Pages(10), Cost(ReleaseFees.OtherLaw, 600, "Transp. Code 550.065")).TotalCents);
        Assert.Equal("release.fees.citation",
            Assert.Throws<DomainException>(() => Texan(false, Cost(ReleaseFees.OtherLaw, 600))).Code);
    }

    [Theory]
    [InlineData(4000, false)] // $40.00 does not exceed $40
    [InlineData(4001, true)]
    public void A_statement_is_due_over_forty_dollars(long total, bool due) =>
        Assert.Equal(due, ReleaseFees.NeedsStatement(total, Texas));

    [Theory]
    [InlineData(10000, true, false)] // $100.00 does not exceed $100 (552.263(a)(2)(A); the rule's "$100 or more" is the looser)
    [InlineData(10001, true, true)]
    [InlineData(5000, false, false)] // a body with fewer than 16 full-time employees: over $50
    [InlineData(5001, false, true)]
    [InlineData(5001, true, false)]
    public void A_deposit_may_be_asked_for_only_over_the_statutes_amount(long estimate, bool largeStaff, bool allowed) =>
        Assert.Equal(allowed, ReleaseFees.DepositAllowed(estimate, largeStaff, Texas));

    [Theory]
    [InlineData(10001, true, true)]
    [InlineData(10000, true, false)] // 552.263(c): "exceed $100"
    [InlineData(50000, false, false)] // 70.7(f)(1): the statements were provided and accepted
    public void A_deposit_for_earlier_unpaid_amounts_needs_accepted_statements_and_over_a_hundred_dollars(long unpaid, bool accepted, bool allowed) =>
        Assert.Equal(allowed, ReleaseFees.EarlierUnpaidDepositAllowed(unpaid, accepted, Texas));

    [Fact]
    public void An_agency_rate_may_be_a_quarter_above_the_states_rounded_down_and_not_a_cent_more()
    {
        // $.10 x 1.25 = $.125, down to $.12; $15.00 x 1.25 = $18.75; $28.50 x 1.25 = $35.625, down to $35.62; $2.20 x 1.25 = $2.75.
        Assert.Equal(12, Texas.Ceiling(ReleaseFees.StandardPage));
        Assert.Equal(1875, Texas.Ceiling(ReleaseFees.Labor));
        Assert.Equal(3562, Texas.Ceiling(ReleaseFees.Programming));
        Assert.Equal(275, Texas.Ceiling(ReleaseFees.ClientServer));
        // The overhead is a percent of labor that may itself be a quarter higher, so the percent stays 20.
        Assert.Equal(20, Texas.Ceiling(ReleaseFees.OverheadPercent));

        ReleaseFeeRates With(string code, long cents) =>
            new(ReleaseFees.Rated.ToDictionary(r => r.Code, r => r.Code == code ? cents : State[r.Code]));
        Assert.Empty(State.Over(Texas));
        Assert.Empty(With(ReleaseFees.Labor, 1875).Over(Texas));
        Assert.Contains("$18.75", Assert.Single(With(ReleaseFees.Labor, 1876).Over(Texas)));
        Assert.Empty(With(ReleaseFees.StandardPage, 12).Over(Texas));
        Assert.Single(With(ReleaseFees.StandardPage, 13).Over(Texas));
        Assert.Single(With(ReleaseFees.OverheadPercent, 21).Over(Texas));
        Assert.Empty(With(ReleaseFees.Labor, 99999).Over(null)); // no law on file: no ceiling
        // An agency that charges nothing saves zeros.
        Assert.Empty(new ReleaseFeeRates(new Dictionary<string, long>()).Over(Texas));
    }

    [Fact]
    public void Rates_are_stored_as_text_and_read_back_whole_or_not_at_all()
    {
        var text = State.ToString();
        Assert.StartsWith("StandardPage=10,OversizePage=50,", text);
        var read = ReleaseFeeRates.TryParse(text)!;
        Assert.All(ReleaseFees.Rated, r => Assert.Equal(State[r.Code], read[r.Code]));
        Assert.Null(ReleaseFeeRates.TryParse(null));
        Assert.Null(ReleaseFeeRates.TryParse("StandardPage=10")); // a rate missing
        Assert.Null(ReleaseFeeRates.TryParse(text.Replace("Labor=1500", "Labor=15.00")));
        Assert.Null(ReleaseFeeRates.TryParse(text.Replace("Labor=1500", "Labor=-1")));
        Assert.Null(ReleaseFeeRates.TryParse(text + ",Labor=1500"));
        Assert.Null(ReleaseFeeRates.TryParse(text.Replace("OverheadPercent=20", "OverheadPercent=101")));
    }

    [Fact]
    public void A_final_charge_stays_under_twenty_percent_above_the_first_statement()
    {
        // A statement of $100.00: 20 percent more is $120.00, which is "20 percent or more" (552.2615(d)(2)); $119.99 is under it.
        var (max, why) = ReleaseFees.FinalChargeLimit(10000, null, Texas)!.Value;
        Assert.Equal(11999, max);
        Assert.Contains("552.2615(d)(2)", why);
        // $41.00: 20 percent more is $49.20, so $49.19.
        Assert.Equal(4919, ReleaseFees.FinalChargeLimit(4100, null, Texas)!.Value.MaxCents);
    }

    [Fact]
    public void A_final_charge_is_at_most_the_updated_statement()
    {
        var (max, why) = ReleaseFees.FinalChargeLimit(10000, 15000, Texas)!.Value;
        Assert.Equal(15000, max);
        Assert.Contains("552.2615(d)(1)", why);
        // An updated statement of $35.00 limits nothing at $40.00 or less: (d) is about charges that exceed $40.
        var lower = ReleaseFees.FinalChargeLimit(10000, 3500, Texas)!.Value;
        Assert.Equal(4000, lower.MaxCents);
        Assert.Contains("The updated estimate is $35.00, so the final charge may not be more than $40.00", lower.Why);
    }

    [Fact]
    public void With_no_statement_sent_no_more_than_forty_dollars_is_collected()
    {
        var (max, why) = ReleaseFees.FinalChargeLimit(null, null, Texas)!.Value;
        Assert.Equal(4000, max);
        Assert.Contains("70.7(a)", why);
        Assert.Null(ReleaseFees.FinalChargeLimit(null, null, null));
    }

    [Theory]
    [InlineData(11999, 10000, false)]
    [InlineData(12000, 10000, true)] // 552.2615(c): "by 20 percent or more"
    public void An_updated_statement_is_due_at_twenty_percent_or_more(long estimate, long stated, bool due) =>
        Assert.Equal(due, ReleaseFees.NeedsUpdatedStatement(estimate, stated, Texas));

    [Theory]
    [InlineData(12000, 10000, true)]
    [InlineData(11999, 10000, false)] // worked out again for a little more, or for less: nothing (c) speaks of was determined
    [InlineData(8000, 10000, false)]
    public void An_updated_statement_says_twenty_percent_only_when_it_is_so(long estimate, long before, bool said)
    {
        var first = ReleaseFees.StatementParagraphs(Texas, new(estimate, null, "R-2026-000001-C1", new DateOnly(2026, 8, 3), before))[0];
        Assert.StartsWith("This is an updated itemized statement. It replaces estimate R-2026-000001-C1, provided to you on August 3, 2026, which estimated $100.00.", first);
        Assert.Equal(said, first.Contains("will exceed that estimate by 20 percent or more", StringComparison.Ordinal));
    }

    [Fact]
    public void Where_no_law_is_on_file_every_line_is_charged_as_typed()
    {
        var rates = new ReleaseFeeRates(new Dictionary<string, long>
        {
            [ReleaseFees.StandardPage] = 25, [ReleaseFees.Labor] = 4000, [ReleaseFees.OverheadPercent] = 10,
        });
        // 10 pages x $.25 = $2.50; an hour at $40.00, whatever it was for; overhead 10% = $4.00; supplies $3.00. $49.50.
        var result = ReleaseFees.Calculate(
            [Pages(10), Labor(4, ReleaseFees.DecideOrRuling), Cost(ReleaseFees.Supplies, 300)], rates, null, false);
        Assert.Equal(250 + 4000 + 400 + 300, result.TotalCents);
        Assert.False(result.PageRuleApplied);
        Assert.All(result.Lines, l => Assert.Null(l.Rule));
        Assert.False(ReleaseFees.NeedsStatement(1_000_00, null));
    }

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("4111 1111 1111 1111", true)]
    [InlineData("Card 4111-1111-1111-1111 exp 12/29", true)]
    [InlineData("4111  1111  1111  1111", true)]
    [InlineData("4111.1111.1111.1111", true)]
    [InlineData("4111\u00A01111\u00A01111\u00A01111", true)] // no-break spaces, as a web page gives them
    [InlineData("4111 \u2013 1111 \u2013 1111 \u2013 1111", true)]
    [InlineData("1234567890123", true)] // 13 digits
    [InlineData("123456789012", false)] // 12
    [InlineData("Check 1042, receipt 2026-000381", false)]
    [InlineData("Receipt 884213, 12/28/2026, drawer 2", false)]
    [InlineData(null, false)]
    public void A_text_with_thirteen_digits_in_a_row_looks_like_a_card_number(string? text, bool looks) =>
        Assert.Equal(looks, ReleaseFees.LooksLikeCardNumber(text));

    [Fact]
    public void A_line_needs_its_quantity_or_its_cost_and_a_known_kind()
    {
        Assert.Equal("release.fees.quantity", Assert.Throws<DomainException>(() => Texan(false, Pages(0))).Code);
        Assert.Equal("release.fees.cost", Assert.Throws<DomainException>(() => Texan(false, new ReleaseFeeLineInput(ReleaseFees.Postage, 1))).Code);
        Assert.Equal("release.fees.kind", Assert.Throws<DomainException>(() => Texan(false, new ReleaseFeeLineInput(ReleaseFees.Overhead, 1))).Code);
        Assert.Equal("release.fees.purpose", Assert.Throws<DomainException>(() => Texan(false, Labor(1, "Thinking"))).Code);
    }

    [Fact]
    public void Money_prints_in_dollars_and_cents()
    {
        Assert.Equal("$0.10", ReleaseFees.Money(10));
        Assert.Equal("$1,234.05", ReleaseFees.Money(123405));
        Assert.Equal("-$3.00", ReleaseFees.Money(-300));
    }
}
