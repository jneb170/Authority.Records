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

    [Fact]
    public void A_core_module_stops_the_start()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => DemoModules.Parse(ModuleCatalog.Administration));
        Assert.Contains("core module", refused.Message);
    }
}
