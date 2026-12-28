using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class NarrativeTemplateTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static NarrativeTemplate New(string name = "Burglary", IEnumerable<string>? codes = null, string text = "Entry:\n[how]") =>
        NarrativeTemplate.Create(Jurisdiction, Agency, name, codes ?? ["220"], text);

    [Fact]
    public void Create_TrimsAndNormalisesTheCodes_AndRaisesOneEventWithoutTheText()
    {
        var template = New("  Burglary  ", [" 220 ", "23h", "220"], "Secret prompt text");

        Assert.Equal("Burglary", template.Name);
        Assert.Equal(["220", "23H"], template.CodeList);
        Assert.True(template.IsActive);
        var saved = Assert.IsType<NarrativeTemplateSavedDomainEvent>(Assert.Single(template.DomainEvents));
        Assert.True(saved.Created);
        Assert.Equal(2, saved.CodeCount);
        Assert.DoesNotContain(typeof(NarrativeTemplateSavedDomainEvent).GetProperties(), p => p.GetValue(saved) is string s && s.Contains("Secret"));
    }

    [Fact]
    public void Create_WithNoCodes_IsOfferedForEveryReport()
    {
        Assert.Empty(New(codes: []).CodeList);
    }

    [Theory]
    [InlineData("", "narrative-template.name")]
    [InlineData("   ", "narrative-template.name")]
    public void Create_WithoutAName_IsRefused(string name, string code)
    {
        var ex = Assert.Throws<DomainException>(() => New(name));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Create_RefusesNoTextTooLongATextTooLongANameAndTooManyCodes()
    {
        Assert.Equal("narrative-template.text", Assert.Throws<DomainException>(() => New(text: "  ")).Code);
        Assert.Equal("narrative-template.text", Assert.Throws<DomainException>(() => New(text: new string('x', NarrativeTemplates.TextMaxLength + 1))).Code);
        Assert.Equal("narrative-template.name", Assert.Throws<DomainException>(() => New(new string('n', NarrativeTemplates.NameMaxLength + 1))).Code);
        Assert.Equal("narrative-template.codes", Assert.Throws<DomainException>(() => New(codes: Enumerable.Range(0, 21).Select(i => $"C{i}"))).Code);
        Assert.Equal("narrative-template.codes", Assert.Throws<DomainException>(() => New(codes: ["has space"])).Code);
        Assert.Equal("narrative-template.codes", Assert.Throws<DomainException>(() => New(codes: ["", "220"])).Code);
    }

    [Fact]
    public void Create_ForNoAgency_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => NarrativeTemplate.Create(Jurisdiction, Guid.Empty, "x", [], "y"));
    }

    [Fact]
    public void Update_RaisesAnEventOnlyWhenSomethingChanged_AndSaysWhetherTheTextChanged()
    {
        var template = New();
        template.ClearDomainEvents();

        template.Update("Burglary", ["220"], "Entry:\n[how]");
        Assert.Empty(template.DomainEvents);

        template.Update("Burglary", ["220", "23H"], "Entry:\n[how]");
        var codesOnly = Assert.IsType<NarrativeTemplateSavedDomainEvent>(Assert.Single(template.DomainEvents));
        Assert.False(codesOnly.Created);
        Assert.False(codesOnly.TextChanged);
        Assert.False(codesOnly.KindChanged);

        template.ClearDomainEvents();
        template.Update("Burglary", ["220", "23H"], "Changed");
        Assert.True(Assert.IsType<NarrativeTemplateSavedDomainEvent>(Assert.Single(template.DomainEvents)).TextChanged);

        // The kind it starts (post-MVP item 12) is said by itself, and leaving it out clears it.
        foreach (var kind in new[] { NarrativeKinds.Statement, null })
        {
            template.ClearDomainEvents();
            template.Update("Burglary", ["220", "23H"], "Changed", kind);
            var kindOnly = Assert.IsType<NarrativeTemplateSavedDomainEvent>(Assert.Single(template.DomainEvents));
            Assert.Equal((false, true), (kindOnly.TextChanged, kindOnly.KindChanged));
        }
    }

    [Fact]
    public void SetActive_RaisesAnEventOnlyOnAChange()
    {
        var template = New();
        template.ClearDomainEvents();

        template.SetActive(true);
        Assert.Empty(template.DomainEvents);

        template.SetActive(false);
        var off = Assert.IsType<NarrativeTemplateActiveChangedDomainEvent>(Assert.Single(template.DomainEvents));
        Assert.False(off.IsActive);
        Assert.False(template.IsActive);
    }
}
