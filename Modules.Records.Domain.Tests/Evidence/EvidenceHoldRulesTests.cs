using Modules.Records.Domain.Evidence;
using static Modules.Records.Domain.Evidence.EvidenceDispositionKind;
using static Modules.Records.Domain.Evidence.EvidenceHoldEffect;
using static Modules.Records.Domain.Evidence.EvidenceHoldReason;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 4a, D11: what each hold blocks, cell for cell the table under "Holds and retention" of
/// <c>Documents/specs/1.11-evidence-custody.md</c>, written out here so a change of the rule is a change of this table too.
/// </summary>
public class EvidenceHoldRulesTests
{
    private static readonly EvidenceDispositionKind[] Ending =
        [ReturnToOwner, Destroy, Sale, DeliverForDisposition, ConvertToAgencyUse, TransferPermanently, KeptByParty, WriteOff];

    [Theory]
    [InlineData(CourtOrder)]
    [InlineData(LegalHold)]
    [InlineData(Prosecutor)]
    [InlineData(Other)]
    public void A_hold_someone_placed_blocks_everything_but_keeping_the_item(EvidenceHoldReason reason)
    {
        Assert.True(EvidenceHoldRules.IsPlaceable(reason));
        Assert.All(Ending, kind => Assert.Equal(Blocked, EvidenceHoldRules.Effect(reason, derived: false, kind)));
        Assert.Equal(Allowed, EvidenceHoldRules.Effect(reason, derived: false, Retain));
    }

    [Theory]
    [InlineData(ReportOpen)]
    [InlineData(ReportVoided)]
    [InlineData(CaseOpen)]
    [InlineData(ProsecutionPending)]
    public void A_hold_of_an_unfinished_matter_lets_the_item_go_only_where_the_table_says(EvidenceHoldReason reason)
    {
        Assert.Equal(
            [WithProsecutorSignOff, Blocked, Blocked, Blocked, Blocked, ToCourtOrLaboratoryOrWithSignOff, Allowed, Allowed],
            Ending.Select(kind => EvidenceHoldRules.Effect(reason, derived: true, kind)));
        Assert.Equal(Allowed, EvidenceHoldRules.Effect(reason, derived: true, Retain));
        // Nobody places one of these.
        Assert.False(EvidenceHoldRules.IsPlaceable(reason));
        Assert.Throws<ArgumentOutOfRangeException>(() => EvidenceHoldRules.Effect(reason, derived: false, Destroy));
    }

    [Fact]
    public void An_order_of_the_register_lets_the_item_go_only_as_that_order_says()
    {
        Assert.Equal(
            [OnThatOrderOnly, OnThatOrderOnly, OnThatOrderOnly, OnThatOrderOnly, OnThatOrderOnly, OnThatOrderOnly, Blocked, Blocked],
            Ending.Select(kind => EvidenceHoldRules.Effect(CourtOrder, derived: true, kind)));
        Assert.Equal(Allowed, EvidenceHoldRules.Effect(CourtOrder, derived: true, Retain));
    }

    [Theory]
    [InlineData(LegalHold)]
    [InlineData(Prosecutor)]
    [InlineData(Other)]
    public void The_records_give_no_hold_for_a_reason_only_a_person_can_have(EvidenceHoldReason reason) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EvidenceHoldRules.Effect(reason, derived: true, Destroy));

    [Fact]
    public void Every_kind_and_every_reason_is_in_the_table()
    {
        Assert.Equal(Enum.GetValues<EvidenceDispositionKind>().Order(), Ending.Append(Retain).Order());
        foreach (var reason in Enum.GetValues<EvidenceHoldReason>())
            Assert.True(EvidenceHoldRules.IsPlaceable(reason) || Enum.IsDefined(EvidenceHoldRules.Effect(reason, derived: true, Destroy)), reason.ToString());
    }
}
