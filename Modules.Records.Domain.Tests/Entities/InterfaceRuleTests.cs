using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>One version of a rule that says what a connection is sent (roadmap 1G.0 PR 12b, D26, D35).</summary>
public class InterfaceRuleTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Editor = Guid.NewGuid(), Second = Guid.NewGuid();
    private static readonly InterfaceRuleTerms Terms = new("Recorded", null, []);

    private static InterfaceRule Draft(InterfaceRuleTerms? terms = null) => InterfaceRule.Draft(
        InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "loopback", "County jail", Editor, Now), "arrest-for-booking", 1, 1, terms ?? Terms, Editor, Now);

    [Fact]
    public void A_draft_keeps_what_it_says_with_each_field_once_and_can_be_changed()
    {
        var jail = Guid.NewGuid();
        var rule = Draft(new InterfaceRuleTerms("Approved", jail, ["height", "eye-color", "height"]));

        Assert.Equal((InterfaceRuleStatus.Draft, "Approved", jail, "eye-color,height", 0L),
            (rule.Status, rule.Trigger, rule.FacilityId, rule.HeldBackFieldKeys, rule.Revision));
        Assert.Equal(["eye-color", "height"], rule.HeldBackFields.Order());

        rule.Save(Terms, Second, Now.AddMinutes(1));
        Assert.Equal(("Recorded", (Guid?)null, (string?)null, 1L, Second), (rule.Trigger, rule.FacilityId, rule.HeldBackFieldKeys, rule.Revision, rule.LastEditedByUserId));
        Assert.Empty(rule.HeldBackFields);
    }

    [Fact]
    public void The_last_editor_cannot_put_it_live_where_a_second_person_is_required()
    {
        var rule = Draft();

        Assert.Equal("interface.second-person", Assert.Throws<DomainException>(() => rule.PutLive(true, Editor, Now)).Code);
        rule.PutLive(true, Second, Now);
        Assert.Equal((InterfaceRuleStatus.Live, Second), (rule.Status, rule.WentLiveByUserId));

        var alone = Draft();
        alone.PutLive(false, Editor, Now);
        Assert.Equal(InterfaceRuleStatus.Live, alone.Status);
    }

    [Fact]
    public void A_live_version_never_changes_and_ends_replaced_or_turned_off()
    {
        var replaced = Draft();
        replaced.PutLive(false, Editor, Now);
        Assert.Equal("interface.rule.not-draft", Assert.Throws<DomainException>(() => replaced.Save(Terms, Editor, Now)).Code);
        Assert.Equal("interface.rule.not-draft", Assert.Throws<DomainException>(() => replaced.Discard(Editor, Now)).Code);
        replaced.Supersede(Second, Now.AddDays(1));
        Assert.Equal((InterfaceRuleStatus.Earlier, Second, Now.AddDays(1)), (replaced.Status, replaced.EndedByUserId, replaced.EndedUtc));

        var off = Draft();
        Assert.Equal("interface.rule.not-live", Assert.Throws<DomainException>(() => off.TurnOff(Editor, Now)).Code);
        off.PutLive(false, Editor, Now);
        off.TurnOff(Editor, Now);
        Assert.Equal(InterfaceRuleStatus.TurnedOff, off.Status);
        Assert.Throws<DomainException>(() => off.PutLive(false, Editor, Now));
        Assert.Throws<DomainException>(() => off.SoftDelete(Editor));
    }

    [Fact]
    public void A_rule_without_a_trigger_or_with_an_empty_jail_is_refused()
    {
        Assert.Throws<DomainException>(() => Draft(new InterfaceRuleTerms(" ", null, [])));
        Assert.Throws<DomainException>(() => Draft(new InterfaceRuleTerms("Recorded", Guid.Empty, [])));
        Assert.All(Enum.GetNames<InterfaceRuleStatus>(), n => Assert.True(n.Length <= InterfaceRule.StatusMaxLength));
    }
}
