using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>The print and export settings (1.7): bounds, defaults and the fixed internal-copy line.</summary>
public sealed class PrintSettingsTests
{
    private static bool Valid(string key, string value) =>
        new SetAgencyConfigurationCommandValidator().Validate(new SetAgencyConfigurationCommand(key, value)).IsValid;

    [Theory]
    [InlineData("City of Example Police Department", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void PrintHeaderText_is_one_to_120_characters(string value, bool valid)
    {
        Assert.Equal(valid, Valid(ConfigurationKeys.PrintHeaderText, value));
        Assert.False(Valid(ConfigurationKeys.PrintHeaderText, new string('x', ConfigurationKeys.MaxPrintHeaderTextLength + 1)));
    }

    [Fact]
    public void PrintMarking_may_be_blank_but_not_too_long()
    {
        Assert.True(Valid(ConfigurationKeys.PrintMarking, ""));
        Assert.True(Valid(ConfigurationKeys.PrintMarking, "Dissemination logged."));
        Assert.False(Valid(ConfigurationKeys.PrintMarking, new string('x', ConfigurationKeys.MaxPrintMarkingLength + 1)));
    }

    [Theory]
    [InlineData(ConfigurationKeys.IncidentPrintSectionsOff, "persons,narratives", true)]
    [InlineData(ConfigurationKeys.IncidentPrintSectionsOff, "none", true)]
    [InlineData(ConfigurationKeys.IncidentPrintSectionsOff, "property", true)]
    [InlineData(ConfigurationKeys.IncidentPrintSectionsOff, "photo", false)]
    [InlineData(ConfigurationKeys.ArrestPrintSectionsOff, "photo,charges", true)]
    [InlineData(ConfigurationKeys.ArrestPrintSectionsOff, "case", false)]
    [InlineData(ConfigurationKeys.CasePrintSectionsOff, "filings", true)]
    [InlineData(ConfigurationKeys.CasePrintSectionsOff, "", false)]
    public void Section_settings_take_only_their_report_codes(string key, string value, bool valid)
    {
        Assert.Equal(valid, Valid(key, value));
    }

    [Theory]
    [InlineData(ConfigurationKeys.IncidentPrintSectionsOff)]
    [InlineData(ConfigurationKeys.ArrestPrintSectionsOff)]
    [InlineData(ConfigurationKeys.CasePrintSectionsOff)]
    public void Section_settings_store_the_sections_left_out_and_default_to_none(string key)
    {
        var definition = Modules.Records.Application.Configurations.Settings.SettingsCatalog.Get(key);
        Assert.True(definition.ListsLeftOut);
        Assert.Equal(PrintSections.None, definition.Default(StateProfile.Texas));
        Assert.Equal(PrintSections.None, definition.Resolve(null, StateProfile.Texas));
    }

    [Theory]
    [InlineData("IncidentPrintSections", "persons,offenses", "narratives,links,case")]
    [InlineData("IncidentPrintSections", "persons,offenses,narratives,links,case", "none")]
    [InlineData("IncidentPrintSections", "persons,offenses,property,narratives,links,case", "none")]
    [InlineData("IncidentPrintSections", " Property , NARRATIVES", "persons,offenses,links,case")]
    [InlineData("IncidentPrintSections", "None", "persons,offenses,narratives,links,case")]
    [InlineData("ArrestPrintSections", "photo", "charges,incidents,narratives")]
    [InlineData("CasePrintSections", "tasks,screening", "activities,filings")]
    [InlineData("IncidentPrintSections", "weather", null)]
    [InlineData("IncidentPrintSections", "photo", null)]
    [InlineData("CasePrintSections", " ", null)]
    public void A_kept_list_leaves_out_the_sections_its_report_had_before_property_that_it_did_not_keep(string key, string kept, string? leftOut)
    {
        Assert.Equal(leftOut, LegacyPrintSectionSettings.LeftOut(LegacyPrintSectionSettings.Find(key)!, kept));
    }

    [Fact]
    public void The_old_lists_hold_sections_their_report_still_has_and_only_the_incident_report_gained_one()
    {
        // Property came with #424; every other section was there before. A section added from now on is in no old list,
        // so these lists stay as they are.
        var incident = LegacyPrintSectionSettings.Find("IncidentPrintSections")!;
        Assert.Equal(incident.All.Where(c => c != PrintSections.Property), incident.KnownBefore);
        Assert.Contains(PrintSections.Property, incident.All);
        foreach (var (legacy, report) in new[]
                 {
                     (incident, PrintSections.Incident),
                     (LegacyPrintSectionSettings.Find("ArrestPrintSections")!, PrintSections.Arrest),
                     (LegacyPrintSectionSettings.Find("CasePrintSections")!, PrintSections.CaseReport),
                 })
        {
            // In the report's order, so a converted value is the new key's canonical form.
            Assert.Equal(legacy.All, report.Where(legacy.All.Contains));
            Assert.Equal(legacy.KnownBefore, legacy.All.Where(legacy.KnownBefore.Contains));
            Assert.Equal(legacy.All.Count, report.Count(legacy.All.Contains));
        }
        Assert.All(LegacyPrintSectionSettings.All.Where(l => l != incident), legacy => Assert.Equal(legacy.All, legacy.KnownBefore));
    }

    [Fact]
    public void The_old_keys_that_listed_the_sections_kept_are_no_longer_settings()
    {
        Assert.All(LegacyPrintSectionSettings.All, legacy =>
        {
            Assert.Null(Modules.Records.Application.Configurations.Settings.SettingsCatalog.Find(legacy.OldKey));
            Assert.NotNull(Modules.Records.Application.Configurations.Settings.SettingsCatalog.Find(legacy.NewKey));
        });
    }

    [Theory]
    [InlineData("100", true)]
    [InlineData("50000", true)]
    [InlineData("99", false)]
    [InlineData("50001", false)]
    [InlineData("lots", false)]
    public void ExportMaxRows_is_bounded(string value, bool valid)
    {
        Assert.Equal(valid, Valid(ConfigurationKeys.ExportMaxRows, value));
    }

    [Fact]
    public void The_marking_always_starts_with_the_internal_copy_line()
    {
        Assert.Equal($"{ConfigurationKeys.PrintInternalCopyLine} {ConfigurationKeys.DefaultPrintMarking}", PrintSettings.MarkingFrom(null));
        Assert.Equal(ConfigurationKeys.PrintInternalCopyLine, PrintSettings.MarkingFrom("  "));
        Assert.Equal($"{ConfigurationKeys.PrintInternalCopyLine} Logged.", PrintSettings.MarkingFrom(" Logged. "));
    }

    [Theory]
    [InlineData(null, ConfigurationKeys.DefaultExportMaxRows)]
    [InlineData("2500", 2500)]
    [InlineData("10", ConfigurationKeys.DefaultExportMaxRows)]
    [InlineData("x", ConfigurationKeys.DefaultExportMaxRows)]
    public void An_unset_or_invalid_row_cap_falls_back_to_the_default(string? value, int expected)
    {
        Assert.Equal(expected, PrintSettings.ExportRows(value));
    }
}

/// <summary>The print logo upload (1.7): PNG or JPEG by content, never by name, and small.</summary>
public sealed class PrintLogoValidationTests
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] JpegHeader = [0xFF, 0xD8, 0xFF, 0xE0, 0x00];

    [Fact]
    public void The_type_comes_from_the_first_bytes()
    {
        Assert.Equal("image/png", PrintLogoImage.ContentTypeOf(PngHeader));
        Assert.Equal("image/jpeg", PrintLogoImage.ContentTypeOf(JpegHeader));
        Assert.Null(PrintLogoImage.ContentTypeOf("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()));
        Assert.Null(PrintLogoImage.ContentTypeOf([]));
    }

    [Fact]
    public void Only_a_png_or_jpeg_within_the_size_limit_is_accepted()
    {
        var validator = new SetAgencyPrintLogoValidator();
        Assert.True(validator.Validate(new SetAgencyPrintLogoCommand(PngHeader)).IsValid);
        Assert.False(validator.Validate(new SetAgencyPrintLogoCommand([])).IsValid);
        Assert.False(validator.Validate(new SetAgencyPrintLogoCommand("GIF89a"u8.ToArray())).IsValid);

        var tooBig = new byte[AgencyPrintLogo.MaxBytes + 1];
        PngHeader.CopyTo(tooBig, 0);
        Assert.False(validator.Validate(new SetAgencyPrintLogoCommand(tooBig)).IsValid);
    }
}

/// <summary>Who may print and export by default (1.7).</summary>
public sealed class PrintPermissionDefaultsTests
{
    [Fact]
    public void Every_role_that_reads_records_may_print()
    {
        Assert.Equal(
            new[] { RoleNames.Admin, RoleNames.Analyst, RoleNames.Command, RoleNames.Dispatcher, RoleNames.EvidenceTechnician,
                    RoleNames.InternalAffairs, RoleNames.Investigator, RoleNames.InvestigationsSupervisor, RoleNames.Officer,
                    RoleNames.Records, RoleNames.RecordsSupervisor, RoleNames.Supervisor }.Order(),
            RolePermissions.RolesWith(Permissions.RecordsPrint).Order());
        Assert.All(RoleNames.Agency.Where(r => RolePermissions.For(r).Contains(Permissions.IncidentRead)),
            r => Assert.Contains(Permissions.RecordsPrint, RolePermissions.For(r)));
    }

    [Fact]
    public void Export_goes_to_supervisors_command_records_analysts_and_administrators()
    {
        Assert.Equal(
            new[] { RoleNames.Admin, RoleNames.Analyst, RoleNames.Command, RoleNames.Records, RoleNames.RecordsSupervisor, RoleNames.Supervisor }.Order(),
            RolePermissions.RolesWith(Permissions.RecordsExport).Order());
    }

    [Fact]
    public void Both_permissions_are_in_the_catalogue_an_agency_can_grant()
    {
        Assert.Contains(Permissions.RecordsPrint, Permissions.Agency);
        Assert.Contains(Permissions.RecordsExport, Permissions.Agency);
    }
}
