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
    [InlineData(ConfigurationKeys.IncidentPrintSections, "persons,narratives", true)]
    [InlineData(ConfigurationKeys.IncidentPrintSections, "none", true)]
    [InlineData(ConfigurationKeys.IncidentPrintSections, "photo", false)]
    [InlineData(ConfigurationKeys.ArrestPrintSections, "photo,charges", true)]
    [InlineData(ConfigurationKeys.ArrestPrintSections, "case", false)]
    [InlineData(ConfigurationKeys.CasePrintSections, "filings", true)]
    [InlineData(ConfigurationKeys.CasePrintSections, "", false)]
    public void Section_settings_take_only_their_report_codes(string key, string value, bool valid)
    {
        Assert.Equal(valid, Valid(key, value));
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
            new[] { RoleNames.Admin, RoleNames.Analyst, RoleNames.Command, RoleNames.Dispatcher, RoleNames.Investigator,
                    RoleNames.Officer, RoleNames.Records, RoleNames.Supervisor }.Order(),
            RolePermissions.RolesWith(Permissions.RecordsPrint).Order());
        Assert.All(RoleNames.Agency.Where(r => RolePermissions.For(r).Contains(Permissions.IncidentRead)),
            r => Assert.Contains(Permissions.RecordsPrint, RolePermissions.For(r)));
    }

    [Fact]
    public void Export_goes_to_supervisors_command_records_analysts_and_administrators()
    {
        Assert.Equal(
            new[] { RoleNames.Admin, RoleNames.Analyst, RoleNames.Command, RoleNames.Records, RoleNames.Supervisor }.Order(),
            RolePermissions.RolesWith(Permissions.RecordsExport).Order());
    }

    [Fact]
    public void Both_permissions_are_in_the_catalogue_an_agency_can_grant()
    {
        Assert.Contains(Permissions.RecordsPrint, Permissions.Agency);
        Assert.Contains(Permissions.RecordsExport, Permissions.Agency);
    }
}
