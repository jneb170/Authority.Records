using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Demo;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// <c>Demo:DisabledModules</c> (roadmap 1.3): the conductor hides unfinished modules from the demo with it, so a
/// mistyped key must stop the start rather than leave the module showing.
/// </summary>
public sealed class DemoModulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Nothing_configured_switches_nothing_off(string? value)
        => Assert.Empty(DemoModules.Parse(value));

    [Fact]
    public void Keys_are_trimmed_and_deduplicated()
        => Assert.Equal([ModuleCatalog.Arrests, ModuleCatalog.Cases], DemoModules.Parse(" arrests, cases ,arrests,"));

    [Fact]
    public void An_unknown_key_stops_the_start()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => DemoModules.Parse("arrests,arests"));
        Assert.Contains("\"arests\" is not a module", refused.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("arrests")]
    [InlineData("warrants,arrests")]
    public void A_module_without_screens_is_off_whatever_is_configured(string? value)
    {
        var disabled = DemoModules.Disabled(value);
        Assert.All(DemoModules.WithoutScreens, key => Assert.Contains(key, disabled));
        Assert.Equal(disabled.Count, disabled.Distinct().Count());
        Assert.All(DemoModules.Parse(value), key => Assert.Contains(key, disabled));
    }

    /// <summary>Warrants have their React screens (roadmap 1.16, PR 5), so the demo shows them unless configured off.</summary>
    [Fact]
    public void Warrants_are_on_for_the_demo_unless_configured_off()
    {
        Assert.DoesNotContain(ModuleCatalog.Warrants, DemoModules.Disabled(null));
        Assert.Contains(ModuleCatalog.Warrants, DemoModules.Disabled("warrants"));
    }

    /// <summary>Reports have their React screens (roadmap 1.21, PR 6), so the demo shows them unless configured off.</summary>
    [Fact]
    public void Reports_are_on_for_the_demo_unless_configured_off()
    {
        Assert.DoesNotContain(ModuleCatalog.Reports, DemoModules.Disabled(null));
        Assert.Contains(ModuleCatalog.Reports, DemoModules.Disabled("reports"));
    }

    /// <summary>
    /// Property and evidence has its React screens (roadmap 1.11, PR 9), so the demo shows it, with its seeded items, unless
    /// configured off.
    /// </summary>
    [Fact]
    public void Evidence_is_on_for_the_demo_unless_configured_off()
    {
        Assert.DoesNotContain(ModuleCatalog.Evidence, DemoModules.Disabled(null));
        Assert.Contains(ModuleCatalog.Evidence, DemoModules.Disabled("evidence"));
    }

    /// <summary>Interfaces have their first React screens (roadmap 1G.0, PR 6), so the demo shows them unless configured off.</summary>
    [Fact]
    public void Interfaces_are_on_for_the_demo_unless_configured_off()
    {
        Assert.DoesNotContain(ModuleCatalog.Interfaces, DemoModules.Disabled(null));
        Assert.Contains(ModuleCatalog.Interfaces, DemoModules.Disabled("interfaces"));
    }

    /// <summary>Field contacts have their React screens (roadmap 1.17, PR 8a), so the demo shows them unless configured off.</summary>
    [Fact]
    public void Field_contacts_are_on_for_the_demo_unless_configured_off()
    {
        Assert.DoesNotContain(ModuleCatalog.FieldContacts, DemoModules.Disabled(null));
        Assert.Contains(ModuleCatalog.FieldContacts, DemoModules.Disabled("field-contacts"));
    }

    [Fact]
    public void Every_module_without_screens_is_a_switchable_module()
        => Assert.All(DemoModules.WithoutScreens, key => Assert.True(ModuleCatalog.Find(key)?.Switchable));

    [Fact]
    public void A_core_module_stops_the_start()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => DemoModules.Parse(ModuleCatalog.Administration));
        Assert.Contains("core module", refused.Message);
    }
}
