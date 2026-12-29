using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The agency's requirement of a second person for its interfaces ends with a second person (roadmap 1G.0 PR 23, second part, automatic acceptance A13): the row
/// itself refuses one who would switch it off alone, and every other setting is as it was.
/// </summary>
public sealed class AgencyConfigurationSecondPersonTests
{
    private const string Key = ConfigurationKeys.InterfaceSecondPersonActivates;
    private static readonly Guid One = Guid.NewGuid(), Two = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 29, 15, 0, 0, DateTimeKind.Utc);

    private static AgencyConfiguration Setting(string value, string key = Key) => new(Guid.NewGuid(), Guid.NewGuid(), key, value);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Theory]
    [InlineData("On", "Off")]
    [InlineData("on", "off")]
    [InlineData("On", "")]
    [InlineData("On", "Sometimes")]
    public void Switched_on_it_is_switched_off_by_nobody_alone(string stored, string value)
    {
        var setting = Setting(stored);
        Assert.Equal(AgencyConfiguration.SecondPersonCode, Code(() => setting.Update(value)));
        Assert.Equal(stored, setting.Value);
    }

    [Fact]
    public void Everything_else_is_one_persons_to_change()
    {
        var off = Setting("Off");
        off.Update("On");
        off.Update("on");
        Assert.Equal("on", off.Value);
        var other = Setting("On", ConfigurationKeys.ReportApprovalRequired);
        other.Update("Off");
        Assert.Equal("Off", other.Value);
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, Code(() => other.ProposeEnd(One, Now)));
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, Code(() => Setting("Off").ProposeEnd(One, Now)));
    }

    [Fact]
    public void Two_people_end_it()
    {
        var setting = Setting("On");
        setting.ProposeEnd(One, Now);
        Assert.Equal((One, Now, Now.AddDays(7)), setting.EndProposalAt(Now));
        // It still refuses one alone, the proposal or not.
        Assert.Equal(AgencyConfiguration.SecondPersonCode, Code(() => setting.Update("Off")));
        Assert.Equal(AgencyConfiguration.SecondPersonCode, Code(() => setting.ConfirmEnd(Now, One, Now)));
        Assert.Throws<RecordVersionConflictException>(() => setting.ConfirmEnd(Now.AddSeconds(-1), Two, Now));
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, Code(() => setting.ConfirmEnd(Now, Two, Now.AddDays(7))));

        setting.ConfirmEnd(Now, Two, Now.AddDays(6));

        Assert.Equal("Off", setting.Value);
        Assert.Null(setting.EndProposalAt(Now));
        // Switched on again, the old proposal is no proposal, and it is held as before.
        setting.Update("On");
        Assert.Null(setting.EndProposalAt(Now));
        Assert.Equal(AgencyConfiguration.SecondPersonCode, Code(() => setting.Update("Off")));
    }

    [Fact]
    public void A_proposal_taken_back_is_gone_and_a_newer_one_takes_the_place_of_an_older()
    {
        var setting = Setting("On");
        setting.ProposeEnd(One, Now);
        setting.ProposeEnd(Two, Now.AddHours(1));
        Assert.Equal(Two, setting.EndProposalAt(Now.AddHours(1))!.Value.ByUserId);
        Assert.Throws<RecordVersionConflictException>(() => setting.ConfirmEnd(Now, One, Now.AddHours(1)));
        setting.TakeBackEndProposal();
        Assert.Null(setting.EndProposalAt(Now.AddHours(1)));
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, Code(setting.TakeBackEndProposal));
    }
}
