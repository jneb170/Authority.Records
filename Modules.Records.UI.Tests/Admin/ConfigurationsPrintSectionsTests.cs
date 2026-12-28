using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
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
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser());
    }

    public void Dispose() => _context.Dispose();

    internal static AgencySettingDto Setting(string key, string? stored, string? effective)
    {
        var d = SettingsCatalog.Get(key);
        return new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, null, null, null, d.AllowedValues, null, d.Required,
            CanChange: true, d.Default(StateProfile.Texas), d.UnsetMeans, stored, effective,
            stored is null ? SettingStatus.Default : SettingStatus.Changed, null, null,
            stored is null ? SettingSource.Default : SettingSource.Agency, AtStateMinimum: false, ChangedBy: null,
            InheritedValue: d.Default(StateProfile.Texas), InheritedSource: SettingSource.Default, RegionLock.None, StoredValueLockedOut: false,
            FixedWords: d.FixedWordsFor?.Invoke(StateProfile.Texas));
    }

    private IRenderedComponent<Modules.Records.UI.Pages.Admin.Configurations> Render(params AgencySettingDto[] settings)
    {
        _settings.View = new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.PrintsAndExports, settings)], []);
        return _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();
    }

    private static AngleSharp.Dom.IElement RowOf(IRenderedComponent<Modules.Records.UI.Pages.Admin.Configurations> page, string key) =>
        page.FindAll("tbody tr").Single(r => r.TextContent.Contains(key, StringComparison.Ordinal));

    [Fact]
    public void Shows_the_wording_that_an_agencys_line_is_printed_with_and_none_for_a_setting_without_one()
    {
        var page = Render(Setting(ConfigurationKeys.AffidavitAddedLine, null, null), Setting(ConfigurationKeys.PrintMarking, null, "x"));

        var row = RowOf(page, ConfigurationKeys.AffidavitAddedLine);
        Assert.Contains("Nothing is added", row.TextContent);
        var words = row.QuerySelector("details")!;
        Assert.False(words.HasAttribute("open"));
        Assert.Equal("Read the wording it is printed with", words.QuerySelector("summary")!.TextContent);
        Assert.Equal(StateProfile.Texas.Affidavit.Wording.Select(w => w.Text), words.QuerySelectorAll("dd").Select(d => d.TextContent));
        Assert.Contains(words.QuerySelectorAll("dt"), d => d.TextContent == $"Below an affidavit that is sworn ({StateProfile.Texas.Affidavit.OathLaw})");
        Assert.Null(RowOf(page, ConfigurationKeys.PrintMarking).QuerySelector("details"));
    }

    [Fact]
    public void Shows_the_sections_that_print_not_the_ones_stored_as_left_out()
    {
        var page = Render(Setting(ConfigurationKeys.IncidentPrintSectionsOff, "narratives,case", "narratives,case"));

        var row = RowOf(page, ConfigurationKeys.IncidentPrintSectionsOff);
        Assert.Contains("Persons, Offenses and charges, Family violence, Property, Attachments, Arrests and citations", row.TextContent);
        Assert.Contains("Default: Persons, Offenses and charges, Family violence, Property, Narratives, Attachments, Arrests and citations, Case", row.TextContent);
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

    /// <summary>A setting that names roles stores their keys (roadmap 1.3R, R16), and the preview's table reads them by name.</summary>
    [Fact]
    public void The_import_preview_reads_the_roles_a_setting_names_by_their_names()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _settings.Preview = new ConfigurationImportPreview("fingerprint", new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            "TX", "TX", "America/Chicago", "America/Chicago", false, false,
            [
                new ImportRow(ConfigurationSections.Settings, ConfigurationKeys.LockTakeoverRoles, "Who may take over a lock",
                    ImportRowKind.Change, "Supervisor", "Supervisor,custom-abcdef123456", null,
                    CurrentNames: "Patrol supervisor", IncomingNames: "Patrol supervisor, Night sergeant"),
            ],
            true);
        var panel = _context.Render<Modules.Records.UI.Components.ConfigurationTransferPanel>();
        panel.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(
            InputFileContent.CreateFromText(
                """{"format":"authority-records.agency-configuration","version":1,"exportedAtUtc":"2026-11-01T00:00:00Z","source":{"agencyName":"Source PD","state":"TX"},"sections":["settings"],"settings":[]}""",
                "configuration.json"));

        panel.WaitForAssertion(() => Assert.Single(panel.FindAll("tbody tr")));
        var cells = panel.Find("tbody tr").QuerySelectorAll("td").Select(c => c.TextContent.Trim()).ToArray();
        Assert.Equal(["Patrol supervisor", "Patrol supervisor, Night sergeant"], cells[3..5]);
    }

    /// <summary>
    /// The region's layer in the preview (roadmap 3.11, D17): a reset goes back to the region's value and says so, a value
    /// the region's lock keeps out of use is shown with the reason although nothing changes, and a file that changes
    /// nothing can't be imported.
    /// </summary>
    [Fact]
    public void The_import_preview_shows_what_the_region_gives_and_locks()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        ImportRow lockedOut = new(ConfigurationSections.Settings, ConfigurationKeys.SessionAbsoluteLimitHours, "Session limit",
            ImportRowKind.Skipped, null, "12", "Your region's limit is 10.", RegionValue: "10");
        ImportRow same = new(ConfigurationSections.Settings, ConfigurationKeys.CaseStalledAfterDays, "Stalled", ImportRowKind.Unchanged, "21", "21", null);
        ImportRow noted = new(ConfigurationSections.Settings, ConfigurationKeys.MustCloseAllArrests, "Close rule",
            ImportRowKind.Unchanged, "true", "true", "Kept out of use by the region's lock.", RegionValue: "false");
        ImportRow reset = new(ConfigurationSections.Settings, ConfigurationKeys.SessionIdleLockMinutes, "Idle lock",
            ImportRowKind.ResetToDefault, "15", null, null, RegionValue: "20");

        ImportRow unknown = new(ConfigurationSections.Settings, "FromANewerVersion", null, ImportRowKind.Skipped, null, "x", "Nothing is imported.");

        var panel = Preview(lockedOut, same, noted, reset, unknown);
        Assert.Equal(4, panel.FindAll("tbody tr").Count);
        string[] Cells(string key) => panel.FindAll("tbody tr").Single(r => r.TextContent.Contains(key, StringComparison.Ordinal))
            .QuerySelectorAll("td").Select(c => c.TextContent.Trim()).ToArray();
        Assert.Equal(["Skipped", "The region's: 10", "12", "Your region's limit is 10."], Cells(ConfigurationKeys.SessionAbsoluteLimitHours)[2..6]);
        Assert.Equal(["Unchanged", "true", "true", "Kept out of use by the region's lock."], Cells(ConfigurationKeys.MustCloseAllArrests)[2..6]);
        Assert.Equal(["Reset to the region's", "15", "The region's: 20", ""], Cells(ConfigurationKeys.SessionIdleLockMinutes)[2..6]);
        Assert.Equal(["Skipped", "Not compared", "x", "Nothing is imported."], Cells("FromANewerVersion")[2..6]);
        Assert.False(panel.Find("button:contains('Import these changes')").HasAttribute("disabled"));

        panel = Preview(lockedOut, same);
        Assert.Single(panel.FindAll("tbody tr"));
        Assert.Contains("Importing this file would change nothing in your agency.", panel.Markup);
        Assert.True(panel.Find("button:contains('Import these changes')").HasAttribute("disabled"));
    }

    private IRenderedComponent<Modules.Records.UI.Components.ConfigurationTransferPanel> Preview(params ImportRow[] rows)
    {
        _settings.Preview = new ConfigurationImportPreview("fingerprint", new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            "TX", "TX", "America/Chicago", "America/Chicago", false, false, rows, CanImport: true);
        var panel = _context.Render<Modules.Records.UI.Components.ConfigurationTransferPanel>();
        panel.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(
            InputFileContent.CreateFromText(
                """{"format":"authority-records.agency-configuration","version":1,"exportedAtUtc":"2026-11-01T00:00:00Z","source":{"agencyName":"Source PD","state":"TX"},"sections":["settings"],"settings":[]}""",
                "configuration.json"));
        panel.WaitForAssertion(() => Assert.NotEmpty(panel.FindAll("tbody tr")));
        return panel;
    }

    internal sealed class SettingsService : IAgencyConfigurationService
    {
        public AgencySettingsView View { get; set; } = new("TX", [], []);
        public ConfigurationImportPreview? Preview { get; set; }
        public List<(string Key, string Value)> Saved { get; } = [];

        public Task<AgencySettingsView> GetSettingsAsync() => Task.FromResult(View);
        public Task SetAsync(string key, string value, bool confirmRestrictedAccess = false)
        {
            Saved.Add((key, value));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AgencyConfigurationDto>> GetAllAsync() => throw new NotSupportedException();
        public Task<AgencyConfigurationDto?> GetAsync(string key) => throw new NotSupportedException();
        public Task DeleteAsync(string key) => throw new NotSupportedException();
        public Task ResetAsync(string key, bool confirmRestrictedAccess = false) => throw new NotSupportedException();
        public Task<AgencyConfigurationDocument> ExportAsync() => throw new NotSupportedException();
        public Task<ConfigurationImportPreview> PreviewImportAsync(AgencyConfigurationDocument document, bool changeStateAndTimeZone) =>
            Task.FromResult(Preview ?? throw new NotSupportedException());
        public Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document, string baseFingerprint, bool changeStateAndTimeZone) => throw new NotSupportedException();
    }

    /// <summary>The print logo panel asks for the logo: the agency has none.</summary>
    internal sealed class NoLogoSender : ISender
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

    internal sealed class TexasAgency : IAgencyStateService
    {
        public Modules.Records.Application.Configurations.AgencyStateSettings Current { get; } =
            Modules.Records.Application.Configurations.AgencyStateSettings.From(UsStates.Texas, null, null);
        public Task<Modules.Records.Application.Configurations.AgencyStateSettings> GetAsync() => Task.FromResult(Current);
        public void Reset() { }
    }

    internal sealed class FakeClock : IAgencyClock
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
