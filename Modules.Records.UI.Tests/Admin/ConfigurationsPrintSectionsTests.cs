using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Agency Settings page's print-section fields (#424, option 3): the setting stores the sections left out, and the
/// page still shows and ticks the sections that print, and saves the ones unticked; an import preview says its values
/// list the sections left out. A list that stores the codes chosen is shown and saved as before.
/// </summary>
public sealed class ConfigurationsPrintSectionsTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly SettingsService _settings = new();

    public ConfigurationsPrintSectionsTests()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(_settings);
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new TexasAgency());
        _context.Services.AddSingleton<ISender>(new NoLogoSender());
    }

    public void Dispose() => _context.Dispose();

    private static AgencySettingDto Setting(string key, string? stored, string? effective)
    {
        var d = SettingsCatalog.Get(key);
        return new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, null, null, null, d.AllowedValues, null, d.Required,
            CanChange: true, d.Default(StateProfile.Texas), d.UnsetMeans, stored, effective,
            stored is null ? SettingStatus.Default : SettingStatus.Changed, null, null);
    }

    private IRenderedComponent<Modules.Records.UI.Pages.Admin.Configurations> Render(params AgencySettingDto[] settings)
    {
        _settings.View = new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.PrintsAndExports, settings)], []);
        return _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();
    }

    private static AngleSharp.Dom.IElement RowOf(IRenderedComponent<Modules.Records.UI.Pages.Admin.Configurations> page, string key) =>
        page.FindAll("tbody tr").Single(r => r.TextContent.Contains(key, StringComparison.Ordinal));

    [Fact]
    public void Shows_the_sections_that_print_not_the_ones_stored_as_left_out()
    {
        var page = Render(Setting(ConfigurationKeys.IncidentPrintSectionsOff, "narratives,case", "narratives,case"));

        var row = RowOf(page, ConfigurationKeys.IncidentPrintSectionsOff);
        Assert.Contains("Persons, Offenses and charges, Property, Arrests and citations", row.TextContent);
        Assert.Contains("Default: Persons, Offenses and charges, Property, Narratives, Arrests and citations, Case", row.TextContent);
    }

    [Fact]
    public void Ticks_the_sections_that_print_and_saves_the_unticked_ones_as_left_out()
    {
        var page = Render(Setting(ConfigurationKeys.IncidentPrintSectionsOff, "narratives,case", "narratives,case"));
        page.Find("button:contains('Edit')").Click();

        string Box(string code) => $"#setting-{ConfigurationKeys.IncidentPrintSectionsOff}-{code}";
        Assert.True(page.Find(Box(PrintSections.Persons)).HasAttribute("checked"));
        Assert.True(page.Find(Box(PrintSections.Property)).HasAttribute("checked"));
        Assert.False(page.Find(Box(PrintSections.Narratives)).HasAttribute("checked"));
        Assert.False(page.Find(Box(PrintSections.Case)).HasAttribute("checked"));

        page.Find(Box(PrintSections.Property)).Change(false);
        page.Find(Box(PrintSections.Narratives)).Change(true);
        page.Find("button:contains('Save')").Click();

        Assert.Equal((ConfigurationKeys.IncidentPrintSectionsOff, "property,case"), Assert.Single(_settings.Saved));
    }

    [Fact]
    public void Every_section_ticked_leaves_none_out_and_none_ticked_leaves_every_one_out()
    {
        var page = Render(Setting(ConfigurationKeys.ArrestPrintSectionsOff, "photo", "photo"));
        string Box(string code) => $"#setting-{ConfigurationKeys.ArrestPrintSectionsOff}-{code}";

        page.Find("button:contains('Edit')").Click();
        page.Find(Box(PrintSections.Photo)).Change(true);
        page.Find("button:contains('Save')").Click();

        page.Find("button:contains('Edit')").Click();
        foreach (var code in PrintSections.Arrest)
            page.Find(Box(code)).Change(false);
        page.Find("button:contains('Save')").Click();

        Assert.Equal(
            [(ConfigurationKeys.ArrestPrintSectionsOff, "None"), (ConfigurationKeys.ArrestPrintSectionsOff, string.Join(",", PrintSections.Arrest))],
            _settings.Saved);
    }

    [Fact]
    public void Unset_it_shows_and_ticks_every_section()
    {
        var page = Render(Setting(ConfigurationKeys.CasePrintSectionsOff, null, PrintSections.None));

        Assert.Contains("Screening and solvability, Activity log, Tasks, Prosecutor filings", RowOf(page, ConfigurationKeys.CasePrintSectionsOff).TextContent);
        page.Find("button:contains('Edit')").Click();
        Assert.All(PrintSections.CaseReport, code =>
            Assert.True(page.Find($"#setting-{ConfigurationKeys.CasePrintSectionsOff}-{code}").HasAttribute("checked")));
    }

    [Fact]
    public void A_list_that_stores_the_codes_chosen_still_ticks_and_saves_those()
    {
        var page = Render(Setting(ConfigurationKeys.VehicleStatusNotice, "Stolen", "Stolen"));
        var row = RowOf(page, ConfigurationKeys.VehicleStatusNotice);
        var stolen = SettingsCatalog.Get(ConfigurationKeys.VehicleStatusNotice).AllowedValues.Single(c => c.Code == "Stolen");
        Assert.Contains(stolen.Label, row.TextContent);

        page.Find("button:contains('Edit')").Click();
        Assert.True(page.Find($"#setting-{ConfigurationKeys.VehicleStatusNotice}-Stolen").HasAttribute("checked"));
        page.Find("button:contains('Save')").Click();

        Assert.Equal((ConfigurationKeys.VehicleStatusNotice, "Stolen"), Assert.Single(_settings.Saved));
    }

    [Fact]
    public void The_import_preview_says_a_print_section_value_lists_the_sections_left_out()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _settings.Preview = new ConfigurationImportPreview("fingerprint", new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            "TX", "TX", "America/Chicago", "America/Chicago", false, false,
            [
                new ImportRow(ConfigurationSections.Settings, ConfigurationKeys.IncidentPrintSectionsOff, "Incident report sections",
                    ImportRowKind.Change, "links", "narratives,links,case", null),
                new ImportRow(ConfigurationSections.Settings, ConfigurationKeys.CasePrintSectionsOff, "Case report sections",
                    ImportRowKind.Add, null, PrintSections.None, null),
                new ImportRow(ConfigurationSections.Settings, ConfigurationKeys.VehicleStatusNotice, "Vehicle statuses",
                    ImportRowKind.Change, "Stolen", "None", null),
                // An older file's kept list the rules refuse: its value is the file's, not a list of sections left out.
                new ImportRow(ConfigurationSections.Settings, ConfigurationKeys.ArrestPrintSectionsOff, "Arrest report sections",
                    ImportRowKind.Refused, "photo", "weather", "Not a section. The file holds ArrestPrintSections \"weather\", the sections kept."),
            ],
            false);
        var panel = _context.Render<Modules.Records.UI.Components.ConfigurationTransferPanel>();

        panel.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(
            InputFileContent.CreateFromText(
                """{"format":"authority-records.agency-configuration","version":1,"exportedAtUtc":"2026-11-01T00:00:00Z","source":{"agencyName":"Source PD","state":"TX"},"sections":["settings"],"settings":[]}""",
                "configuration.json"));

        panel.WaitForAssertion(() => Assert.Equal(4, panel.FindAll("tbody tr").Count));
        string[] Cells(string key) => panel.FindAll("tbody tr").Single(r => r.TextContent.Contains(key, StringComparison.Ordinal))
            .QuerySelectorAll("td").Select(c => c.TextContent.Trim()).ToArray();
        Assert.Equal(["Left out: links", "Left out: narratives,links,case"], Cells(ConfigurationKeys.IncidentPrintSectionsOff)[3..5]);
        Assert.Equal(["Default", "Left out: none"], Cells(ConfigurationKeys.CasePrintSectionsOff)[3..5]);
        Assert.Equal(["Stolen", "None"], Cells(ConfigurationKeys.VehicleStatusNotice)[3..5]);
        Assert.Equal(["Left out: photo", "weather"], Cells(ConfigurationKeys.ArrestPrintSectionsOff)[3..5]);
    }

    private sealed class SettingsService : IAgencyConfigurationService
    {
        public AgencySettingsView View { get; set; } = new("TX", [], []);
        public ConfigurationImportPreview? Preview { get; set; }
        public List<(string Key, string Value)> Saved { get; } = [];

        public Task<AgencySettingsView> GetSettingsAsync() => Task.FromResult(View);
        public Task SetAsync(string key, string value)
        {
            Saved.Add((key, value));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() => throw new NotSupportedException();
        public Task<AgencyConfigurationDto?> GetAsync(string key) => throw new NotSupportedException();
        public Task<Modules.Records.Application.Configurations.Queries.GetClientSettings.ClientSettingsDto> GetClientSettingsAsync() => throw new NotSupportedException();
        public Task DeleteAsync(string key) => throw new NotSupportedException();
        public Task ResetAsync(string key) => throw new NotSupportedException();
        public Task<AgencyConfigurationDocument> ExportAsync() => throw new NotSupportedException();
        public Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone) =>
            Task.FromResult(Preview ?? throw new NotSupportedException());
        public Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) => throw new NotSupportedException();
        public Task<string> GenerateIncidentNumAsync() => throw new NotSupportedException();
        public Task<string> GenerateArrestNumAsync() => throw new NotSupportedException();
        public Task<string> GenerateCitationNumAsync() => throw new NotSupportedException();
    }

    /// <summary>The print logo panel asks for the logo: the agency has none.</summary>
    private sealed class NoLogoSender : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult(default(TResponse)!);
        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TexasAgency : IAgencyStateService
    {
        public Modules.Records.Application.Configurations.AgencyStateSettings Current { get; } =
            Modules.Records.Application.Configurations.AgencyStateSettings.From(UsStates.Texas, null, null);
        public Task<Modules.Records.Application.Configurations.AgencyStateSettings> GetAsync() => Task.FromResult(Current);
        public void Reset() { }
    }

    private sealed class FakeClock : IAgencyClock
    {
        public DateTime Today => new(2026, 11, 30);
        public DateTime Now => Today.AddHours(9);
        public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;
        public LocalTimeEntryPolicy EntryPolicy => LocalTimeEntryPolicy.Default;
        public string TimePattern => "HH:mm";
        public string DateTimePattern => "yyyy-MM-dd HH:mm";
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public void Reset() { }
        public DateTime ToAgencyTime(DateTime utc) => utc;
        public DateTime ToUtc(DateTime agencyLocal) => agencyLocal;
        public string Format(DateTime utc, string format, bool withZone = false) => utc.ToString(format);
        public string Format(DateTime? utc, string format, bool withZone = false, string empty = "") => utc?.ToString(format) ?? empty;
        public string ZoneLabel(DateTime agencyLocal) => "UTC";
        public LocalTimeEntryResult ReadEntry(DateTime agencyLocal, AmbiguousTimeChoice? choice) => throw new NotSupportedException();
        public AmbiguousTimeChoice? EntryChoice(DateTime agencyLocal, AmbiguousTimeChoice? choice) => null;
        public string FormatRecordTime(DateTime utc, short? offsetMinutes, string? timeZoneId, string format) => utc.ToString(format);
        public string FormatWallClock(DateTime wallClock, string? storedZoneLabel, string format) => wallClock.ToString(format);
    }
}
