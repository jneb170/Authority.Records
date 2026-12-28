using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;
using static Modules.Records.UI.Tests.Admin.ConfigurationsPrintSectionsTests;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Agency Settings page's charges for copies of public information (roadmap 3.4): a box a rate in dollars, the
/// state's amounts offered to an agency that has confirmed none, and the most a local body may charge beside each.
/// </summary>
public sealed class ConfigurationsReleaseFeeRatesTests : IDisposable
{
    private const string Key = ConfigurationKeys.ReleaseFeeRates;
    private readonly BunitContext _context = new();
    private readonly SettingsService _settings = new();

    public ConfigurationsReleaseFeeRatesTests()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(_settings);
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new TexasAgency());
        _context.Services.AddSingleton<ISender>(new NoLogoSender());
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser());
    }

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<Modules.Records.UI.Pages.Admin.Configurations> Render(string? stored, string state = UsStates.Texas)
    {
        _settings.View = new AgencySettingsView(state, [new AgencySettingAreaDto(SettingAreas.RecordsRelease, [Setting(Key, stored, stored)])], []);
        return _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();
    }

    private static string Box(string rate) => $"#setting-{Key}-{rate}";

    [Fact]
    public void Offers_the_states_amounts_and_saves_them_only_when_somebody_confirms_them()
    {
        var page = Render(null);
        Assert.Contains("Not confirmed: no cost estimate is made", page.Markup);
        page.Find("button:contains('Edit')").Click();

        Assert.Contains("Check them, then save to confirm them", page.Markup);
        Assert.Equal("0.10", page.Find(Box(ReleaseFees.StandardPage)).GetAttribute("value"));
        Assert.Equal("15.00", page.Find(Box(ReleaseFees.Labor)).GetAttribute("value"));
        Assert.Equal("20", page.Find(Box(ReleaseFees.OverheadPercent)).GetAttribute("value"));
        // A local body may add 25 percent to an amount (552.262(a)), and nothing to the overhead's percent.
        Assert.Contains("$ a page, up to 0.12", page.Markup);
        Assert.Contains("percent of labor, up to 20", page.Markup);
        Assert.Empty(_settings.Saved);

        page.Find("button:contains('Save')").Click();
        Assert.Equal((Key, ReleaseFeeRules.Texas.StateRates.ToString()), Assert.Single(_settings.Saved));
    }

    [Fact]
    public void Saves_what_was_typed_in_cents_and_says_what_is_no_amount_or_over_the_limit()
    {
        var page = Render(ReleaseFeeRules.Texas.StateRates.ToString());
        Assert.Contains("$0.10 a page, $15.00 an hour of labor, 20 percent overhead, and 10 more", page.Markup);
        page.Find("button:contains('Edit')").Click();
        Assert.DoesNotContain("save to confirm them", page.Markup);

        page.Find(Box(ReleaseFees.StandardPage)).Input("0.13");
        Assert.Contains("At most 0.12.", page.Markup);
        page.Find(Box(ReleaseFees.StandardPage)).Input("ten cents");
        Assert.Equal("true", page.Find(Box(ReleaseFees.StandardPage)).GetAttribute("aria-invalid"));
        page.Find(Box(ReleaseFees.StandardPage)).Input(".05");
        page.Find(Box(ReleaseFees.Labor)).Input("$12.50");
        page.Find("button:contains('Save')").Click();

        var saved = ReleaseFeeRates.TryParse(Assert.Single(_settings.Saved).Value)!;
        Assert.Equal((5, 12_50, 3_00, 20), (saved[ReleaseFees.StandardPage], saved[ReleaseFees.Labor], saved[ReleaseFees.Dvd], saved[ReleaseFees.OverheadPercent]));
    }

    [Fact]
    public void An_amount_left_out_is_no_full_list_so_the_server_refuses_it()
    {
        var page = Render(ReleaseFeeRules.Texas.StateRates.ToString());
        page.Find("button:contains('Edit')").Click();
        page.Find(Box(ReleaseFees.Dvd)).Input("");
        page.Find("button:contains('Save')").Click();
        Assert.Null(ReleaseFeeRates.TryParse(Assert.Single(_settings.Saved).Value));
    }

    [Fact]
    public void An_agency_outside_Texas_types_its_own_with_no_amount_or_limit_offered()
    {
        var page = Render(null, "OK");
        page.Find("button:contains('Edit')").Click();
        Assert.DoesNotContain("up to", page.Find("fieldset").TextContent);
        Assert.DoesNotContain("state's amounts", page.Find("fieldset").TextContent);
        Assert.All(page.FindAll("fieldset input"), box => Assert.Equal("", box.GetAttribute("value")));
    }
}
