using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class AgencyModuleTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    [Fact]
    public void A_new_module_setting_is_on_and_records_nothing()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, " arrests ");

        Assert.True(module.IsEnabled);
        Assert.Equal("arrests", module.ModuleKey);
        Assert.Empty(module.DomainEvents);
    }

    [Fact]
    public void Switching_off_and_on_records_each_change()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "arrests");

        module.SetEnabled(false);
        var off = Assert.IsType<AgencyModuleChangedDomainEvent>(Assert.Single(module.DomainEvents));
        Assert.False(off.IsEnabled);
        Assert.Equal("arrests", off.ModuleKey);
        Assert.Equal(Agency, off.AgencyId);

        module.SetEnabled(true);
        Assert.Equal(2, module.DomainEvents.Count);
        Assert.True(module.IsEnabled);
    }

    [Fact]
    public void A_choice_that_changes_nothing_records_nothing()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "arrests");
        module.SetEnabled(true);
        Assert.Empty(module.DomainEvents);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_module_setting_needs_a_key(string key)
        => Assert.Throws<ArgumentException>(() => AgencyModule.Create(Jurisdiction, Agency, key));

    [Fact]
    public void A_module_setting_belongs_to_an_agency()
    {
        Assert.Throws<ArgumentException>(() => AgencyModule.Create(Guid.Empty, Agency, "arrests"));
        Assert.Throws<ArgumentException>(() => AgencyModule.Create(Jurisdiction, Guid.Empty, "arrests"));
        Assert.Throws<ArgumentException>(() => AgencyModule.Create(Jurisdiction, Agency, new string('x', AgencyModule.ModuleKeyMaxLength + 1)));
    }

    [Fact]
    public void A_module_that_is_off_until_chosen_starts_off_and_switching_it_on_is_a_change()
    {
        // Legacy import (roadmap 3.2) is off until an agency switches it on: its first stored choice starts from off.
        var module = AgencyModule.Create(Jurisdiction, Agency, "legacy-import", onUntilChosen: false);
        Assert.False(module.IsEnabled);
        Assert.Empty(module.DomainEvents);

        // Limiting it to units switches nothing on by the way.
        module.LimitToUnits([Guid.NewGuid()]);
        Assert.False(module.IsEnabled);
        module.ClearDomainEvents();

        module.SetEnabled(true);
        Assert.True(module.IsEnabled);
        Assert.Single(module.DomainEvents); // so it reaches the audit trail
    }
}
