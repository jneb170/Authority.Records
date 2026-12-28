using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Pages.Admin;
using Modules.Records.UI.Services;
using Fakes = Modules.Records.UI.Tests.Admin.ConfigurationsPrintSectionsTests;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// Roadmap 1.3R PR 4a (R10): the Agency Settings page is the only screen that takes unit scope back to the whole agency. It sends
/// the change unconfirmed, shows what the server says it opens, and confirms only that value, by its own button.
/// </summary>
public sealed class ConfigurationsConfirmationTests : IDisposable
{
    private const string Give = "Give the access and save";

    private readonly BunitContext _context = new();
    private readonly AskingService _settings = new();

    public ConfigurationsConfirmationTests()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(_settings);
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new Fakes.TexasAgency());
        _context.Services.AddSingleton<ISender>(new Fakes.NoLogoSender());
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser());
    }

    public void Dispose() => _context.Dispose();

    /// <summary>Refuses to open the whole agency until the request confirms it, as the server does.</summary>
    private sealed class AskingService : IAgencyConfigurationService
    {
        public List<(string What, bool Confirmed)> Stored { get; } = [];

        public Task<AgencySettingsView> GetSettingsAsync()
        {
            var d = SettingsCatalog.Get(ConfigurationKeys.OrganizationScope);
            var scope = new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, null, null, null, d.AllowedValues, null, d.Required,
                CanChange: true, OrganizationScopes.AgencyWide, d.UnsetMeans, OrganizationScopes.Units, OrganizationScopes.Units,
                SettingStatus.Changed, null, null, SettingSource.Agency, false, null, OrganizationScopes.AgencyWide, SettingSource.Default,
                RegionLock.None, false);
            return Task.FromResult(new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.Cases, [scope])], []));
        }

        public Task SetAsync(string key, string value, bool confirmRestrictedAccess = false)
            => Store(value, value == OrganizationScopes.AgencyWide, confirmRestrictedAccess);

        public Task ResetAsync(string key, bool confirmRestrictedAccess = false) => Store("reset", true, confirmRestrictedAccess);

        private Task Store(string what, bool opens, bool confirmed)
        {
            if (opens && !confirmed)
                throw new ConfirmationRequiredException([Permissions.RestrictedJuvenile]);
            Stored.Add((what, confirmed));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() => throw new NotSupportedException();
        public Task<AgencyConfigurationDto?> GetAsync(string key) => throw new NotSupportedException();
        public Task DeleteAsync(string key) => throw new NotSupportedException();
        public Task<AgencyConfigurationDocument> ExportAsync() => throw new NotSupportedException();
        public Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone) => throw new NotSupportedException();
        public Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) => throw new NotSupportedException();
    }

    private static AngleSharp.Dom.IElement? Button(IRenderedComponent<Configurations> page, string text)
        => page.FindAll("button").FirstOrDefault(b => b.TextContent.StartsWith(text, StringComparison.Ordinal));

    private IRenderedComponent<Configurations> EditingTo(string value)
    {
        var page = _context.Render<Configurations>();
        Button(page, "Edit")!.Click();
        page.Find($"#setting-{ConfigurationKeys.OrganizationScope}").Change(value);
        Button(page, "Save")!.Click();
        return page;
    }

    [Fact]
    public void A_value_that_opens_restricted_access_is_saved_only_once_what_it_opens_is_confirmed()
    {
        var page = EditingTo(OrganizationScopes.AgencyWide);

        Assert.Empty(_settings.Stored);
        Assert.Contains(PermissionCatalog.Describe(Permissions.RestrictedJuvenile).Description, page.Find("[role=alert]").TextContent, StringComparison.Ordinal);

        Button(page, Give)!.Click();
        Assert.Equal([(OrganizationScopes.AgencyWide, true)], _settings.Stored);
        Assert.Null(Button(page, Give));
    }

    [Fact]
    public void Another_value_chosen_after_the_question_takes_it_away()
    {
        // Else the button would save the value asked about, not the one the page shows.
        var page = EditingTo(OrganizationScopes.AgencyWide);
        page.Find($"#setting-{ConfigurationKeys.OrganizationScope}").Change(OrganizationScopes.Units);
        Assert.Null(Button(page, Give));

        Button(page, "Save")!.Click();
        Assert.Equal([(OrganizationScopes.Units, false)], _settings.Stored);
    }

    [Fact]
    public void Cancelling_the_question_changes_nothing()
    {
        var page = EditingTo(OrganizationScopes.AgencyWide);
        page.Find("[role=alert]").QuerySelectorAll("button").Single(b => b.TextContent == "Cancel").Click();
        Assert.Null(Button(page, Give));
        Assert.Empty(_settings.Stored);
    }

    [Fact]
    public void A_reset_that_opens_restricted_access_asks_the_same()
    {
        var page = _context.Render<Configurations>();
        Button(page, "Reset to default")!.Click();
        Button(page, "Reset")!.Click();
        Assert.Empty(_settings.Stored);

        Button(page, Give)!.Click();
        Assert.Equal([("reset", true)], _settings.Stored);
    }
}
