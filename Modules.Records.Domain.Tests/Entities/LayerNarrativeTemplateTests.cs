using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The narrative templates of a region, a role and a person (roadmap 3.11, D32), and who may hide one: what each holder's row
/// names, and the rules they share with an agency's.
/// </summary>
public sealed class LayerNarrativeTemplateTests
{
    private static readonly Guid Region = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);

    private static LayerNarrativeTemplate New(NarrativeTemplateOwner owner) =>
        new(Region, owner, NarrativeTemplateContent.Of(" Burglary ", ["220", "13a", " 220 "], "Entry:\n[how]"), Now);

    public static TheoryData<NarrativeTemplateOwner, NarrativeTemplateLayer, Guid, string, Guid> Holders => new()
    {
        { NarrativeTemplateOwner.Region, NarrativeTemplateLayer.Region, Guid.Empty, "", Guid.Empty },
        { NarrativeTemplateOwner.Role(Agency, "Officer"), NarrativeTemplateLayer.Role, Agency, "Officer", Guid.Empty },
        { NarrativeTemplateOwner.User(Person), NarrativeTemplateLayer.User, Guid.Empty, "", Person },
    };

    [Theory]
    [MemberData(nameof(Holders))]
    public void A_template_names_its_holder_and_nothing_else(NarrativeTemplateOwner owner, NarrativeTemplateLayer layer, Guid agency, string role, Guid user)
    {
        var template = New(owner);

        Assert.Equal((Region, layer, agency, role, user), (template.JurisdictionId, template.Layer, template.AgencyId, template.RoleName, template.UserId));
        Assert.Equal(("Burglary", "13A 220", true, 1, Now), (template.Name, template.Codes, template.IsActive, template.Edition, template.UpdatedAtUtc));
    }

    [Fact]
    public void An_agencys_own_is_no_row_of_this_table_and_a_region_hides_nothing()
    {
        Assert.Throws<ArgumentException>(() => New(NarrativeTemplateOwner.Agency(Agency)));
        Assert.Throws<ArgumentException>(() => new HiddenNarrativeTemplate(Region, Guid.NewGuid(), NarrativeTemplateOwner.Region, Now));
        Assert.Throws<ArgumentException>(() => new HiddenNarrativeTemplate(Region, Guid.Empty, NarrativeTemplateOwner.Agency(Agency), Now));
        Assert.Throws<ArgumentException>(() => new LayerNarrativeTemplate(Guid.Empty, NarrativeTemplateOwner.Region, NarrativeTemplateContent.Of("N", [], "T"), Now));
    }

    [Fact]
    public void A_holder_is_named_whole()
    {
        Assert.Throws<ArgumentException>(() => NarrativeTemplateOwner.Agency(Guid.Empty));
        Assert.Throws<ArgumentException>(() => NarrativeTemplateOwner.Role(Guid.Empty, "Officer"));
        Assert.Throws<ArgumentException>(() => NarrativeTemplateOwner.Role(Agency, " "));
        Assert.Throws<ArgumentException>(() => NarrativeTemplateOwner.User(Guid.Empty));
    }

    [Fact]
    public void A_change_counts_and_saving_what_is_there_does_not()
    {
        var template = New(NarrativeTemplateOwner.Region);
        var later = Now.AddMinutes(5);

        Assert.False(template.Update(NarrativeTemplateContent.Of("Burglary", ["13A", "220"], "Entry:\n[how]"), later));
        Assert.False(template.SetActive(true, later));
        Assert.Equal((1, Now), (template.Edition, template.UpdatedAtUtc));

        Assert.True(template.Update(NarrativeTemplateContent.Of("Burglary", [], "Entry:\n[how]"), later));
        Assert.True(template.SetActive(false, later));
        Assert.Equal((3, later, false, ""), (template.Edition, template.UpdatedAtUtc, template.IsActive, template.Codes));
    }

    [Fact]
    public void What_a_template_says_is_held_to_the_agencys_rules()
    {
        Assert.Equal("narrative-template.name", Code(() => NarrativeTemplateContent.Of(" ", [], "T")));
        Assert.Equal("narrative-template.text", Code(() => NarrativeTemplateContent.Of("N", [], " ")));
        Assert.Equal("narrative-template.codes", Code(() => NarrativeTemplateContent.Of("N", ["2 20"], "T")));

        static string? Code(Action act) => Assert.Throws<DomainException>(act).Code;
    }
}
