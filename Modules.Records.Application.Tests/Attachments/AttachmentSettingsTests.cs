using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>Roadmap 1.8, "Settings" with A1: the four attachment settings, in their own area, with their defaults and ranges.</summary>
public sealed class AttachmentSettingsTests
{
    [Fact]
    public void The_four_settings_are_in_the_attachments_area_with_their_defaults()
    {
        Assert.Contains(SettingAreas.Attachments, SettingAreas.All);
        var keys = SettingsCatalog.All.Where(d => d.Area == SettingAreas.Attachments).Select(d => d.Key).ToList();
        Assert.Equal(
            [ConfigurationKeys.AttachmentFileKinds, ConfigurationKeys.AttachmentMaxFileMegabytes, ConfigurationKeys.AttachmentMaxPerRecord,
             ConfigurationKeys.AttachmentTypeRequired],
            keys);

        // No law sets any of them, so no state changes a default.
        foreach (var state in new[] { StateProfile.Texas, new StateProfile("OK") })
        {
            Assert.Equal("Image,Pdf", SettingsCatalog.Get(ConfigurationKeys.AttachmentFileKinds).Default(state));
            Assert.Equal("25", SettingsCatalog.Get(ConfigurationKeys.AttachmentMaxFileMegabytes).Default(state));
            Assert.Equal("200", SettingsCatalog.Get(ConfigurationKeys.AttachmentMaxPerRecord).Default(state));
            Assert.Equal(AttachmentSettingValues.On, SettingsCatalog.Get(ConfigurationKeys.AttachmentTypeRequired).Default(state));
        }
        Assert.All(keys, k => Assert.Equal(Permissions.AdminConfig, SettingsCatalog.Get(k).Permission));
        Assert.All(keys, k => Assert.Null(SettingsCatalog.Get(k).LegalBasis(StateProfile.Texas)));
    }

    [Theory]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "Image", true)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "pdf, image", true)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "", false)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "None", false)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "Image,Audio", true)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "image,pdf,officedocument,text,audio", true)]
    [InlineData(ConfigurationKeys.AttachmentFileKinds, "Image,Video", false)]
    [InlineData(ConfigurationKeys.AttachmentMaxFileMegabytes, "1", true)]
    [InlineData(ConfigurationKeys.AttachmentMaxFileMegabytes, "100", true)]
    [InlineData(ConfigurationKeys.AttachmentMaxFileMegabytes, "0", false)]
    [InlineData(ConfigurationKeys.AttachmentMaxFileMegabytes, "101", false)]
    [InlineData(ConfigurationKeys.AttachmentMaxPerRecord, "10", true)]
    [InlineData(ConfigurationKeys.AttachmentMaxPerRecord, "1000", true)]
    [InlineData(ConfigurationKeys.AttachmentMaxPerRecord, "9", false)]
    [InlineData(ConfigurationKeys.AttachmentMaxPerRecord, "1001", false)]
    [InlineData(ConfigurationKeys.AttachmentTypeRequired, "off", true)]
    [InlineData(ConfigurationKeys.AttachmentTypeRequired, "On", true)]
    [InlineData(ConfigurationKeys.AttachmentTypeRequired, "Sometimes", false)]
    public void Each_takes_its_allowed_values(string key, string value, bool accepted) =>
        Assert.Equal(accepted, SettingsCatalog.Get(key).Validate(value) is null);

    [Fact]
    public void The_kinds_are_kept_in_catalog_order_and_an_unreadable_value_reads_as_the_default()
    {
        Assert.True(AttachmentSettingValues.TryParseFileKinds(" pdf ,IMAGE,pdf", out var kinds, out _));
        Assert.Equal([RecordFileKinds.Image, RecordFileKinds.Pdf], kinds);
        Assert.Equal("Image,Pdf", SettingsCatalog.Get(ConfigurationKeys.AttachmentFileKinds).Canonical("pdf,image"));
        Assert.Equal([RecordFileKinds.Image, RecordFileKinds.Pdf], AttachmentSettingValues.FileKindsFromSetting("Video"));
        Assert.Equal("Off", SettingsCatalog.Get(ConfigurationKeys.AttachmentTypeRequired).Canonical("OFF"));
        Assert.Equal("Image,OfficeDocument,Text,Audio", SettingsCatalog.Get(ConfigurationKeys.AttachmentFileKinds).Canonical("audio,TEXT,officeDocument,Image"));
    }

    [Fact]
    public void Every_kind_a_file_can_be_is_offered_in_words()
    {
        var offered = SettingsCatalog.Get(ConfigurationKeys.AttachmentFileKinds).AllowedValues;

        Assert.Equal(RecordFileKinds.All, offered.Select(v => v.Code));
        Assert.All(RecordFileKinds.All, k => Assert.NotEqual(k, AttachmentSettingValues.FileKindLabel(k)));
    }

    [Fact]
    public void A_stored_value_is_what_the_attachment_commands_use()
    {
        var settings = AgencySettings.From(
        [
            new StoredSetting(ConfigurationKeys.AttachmentFileKinds, "pdf", null),
            new StoredSetting(ConfigurationKeys.AttachmentMaxFileMegabytes, "10", null),
            new StoredSetting(ConfigurationKeys.AttachmentTypeRequired, "Off", null),
        ]);

        Assert.Equal("Pdf", settings.Effective(ConfigurationKeys.AttachmentFileKinds));
        Assert.Equal(10, settings.EffectiveInt(ConfigurationKeys.AttachmentMaxFileMegabytes));
        Assert.Equal(200, settings.EffectiveInt(ConfigurationKeys.AttachmentMaxPerRecord));
        Assert.Equal(AttachmentSettingValues.Off, settings.Effective(ConfigurationKeys.AttachmentTypeRequired));
        Assert.Equal(10L * 1024 * 1024, new AttachmentSettings([RecordFileKinds.Pdf], 10, 200, false).MaxFileBytes);
        Assert.False(new AttachmentSettings([RecordFileKinds.Pdf], 10, 200, false).Allows(RecordFileKinds.Image));
    }
}
