using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>The maintenance notice settings (roadmap 2.9): what the set command accepts and when the notice still applies.</summary>
public sealed class MaintenanceNoticeTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);

    private static bool Valid(string key, string value) =>
        new SetAgencyConfigurationCommandValidator().Validate(new SetAgencyConfigurationCommand(key, value)).IsValid;

    [Theory]
    [InlineData("2026-12-07T09:07:00Z", true)]
    [InlineData("2026-12-07T04:07:00-05:00", true)]
    [InlineData("2026-12-07T09:07Z", true)]
    [InlineData("2026-12-07 09:07", false)] // no zone: it would depend on the server's clock
    [InlineData("2026-12-07", false)]
    [InlineData("soon", false)]
    [InlineData("", false)]
    public void The_time_is_a_UTC_instant_with_a_zone(string value, bool valid) =>
        Assert.Equal(valid, Valid(ConfigurationKeys.MaintenanceNoticeAtUtc, value));

    [Fact]
    public void The_message_is_one_to_300_characters()
    {
        Assert.True(Valid(ConfigurationKeys.MaintenanceNoticeMessage, "Restart at 09:07 UTC."));
        Assert.False(Valid(ConfigurationKeys.MaintenanceNoticeMessage, "  "));
        Assert.True(Valid(ConfigurationKeys.MaintenanceNoticeMessage, new string('x', ConfigurationKeys.MaxMaintenanceNoticeLength)));
        Assert.False(Valid(ConfigurationKeys.MaintenanceNoticeMessage, new string('x', ConfigurationKeys.MaxMaintenanceNoticeLength + 1)));
    }

    [Fact]
    public void The_notice_applies_until_its_time()
    {
        var notice = MaintenanceNotice.Current(" Restart soon ", "2026-12-07T09:07:00Z", Now);
        Assert.NotNull(notice);
        Assert.Equal("Restart soon", notice.Message);
        Assert.Equal(new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc), notice.AtUtc);

        // The offset form is the same instant.
        Assert.Equal(notice.AtUtc, MaintenanceNotice.Current("x", "2026-12-07T04:07:00-05:00", Now)!.AtUtc);
        Assert.Null(MaintenanceNotice.Current("Restart soon", "2026-12-07T09:07:00Z", new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc)));
        Assert.Null(MaintenanceNotice.Current("Restart soon", "2026-12-07T09:07:00Z", Now.AddDays(1)));
    }

    [Theory]
    [InlineData(null, "2026-12-07T09:07:00Z")]
    [InlineData("  ", "2026-12-07T09:07:00Z")]
    [InlineData("Restart soon", null)]
    [InlineData("Restart soon", "not a time")]
    public void No_message_or_no_time_means_no_notice(string? message, string? at) =>
        Assert.Null(MaintenanceNotice.Current(message, at, Now));
}
