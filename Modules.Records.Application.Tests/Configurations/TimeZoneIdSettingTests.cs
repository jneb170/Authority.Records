using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// <see cref="ConfigurationKeys.TimeZoneId"/> is stored as an IANA id only (#196, question 8): a Windows id is
/// converted when the setting is saved, and an id that names no zone, or no IANA zone, is refused.
/// </summary>
public sealed class TimeZoneIdSettingTests
{
    private static readonly SetAgencyConfigurationCommandValidator Validator = new();

    [Theory]
    [InlineData("America/Chicago")]
    [InlineData("America/Phoenix")]
    [InlineData(" America/Denver ")]
    [InlineData("Central Standard Time")]   // Windows: converted on save
    [InlineData("US Mountain Standard Time")]
    public void Validator_AcceptsIanaIds_AndWindowsIdsThatConvert(string value)
        => Assert.True(Validator.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, value)).IsValid);

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("Central Time")]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_RefusesUnknownIds(string value)
    {
        var result = Validator.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, value));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("IANA"));
    }

    [Theory]
    [InlineData("Central Standard Time", "America/Chicago")]
    [InlineData("Eastern Standard Time", "America/New_York")]
    [InlineData("US Mountain Standard Time", "America/Phoenix")]
    [InlineData("America/Chicago", "America/Chicago")]
    [InlineData("  America/Denver  ", "America/Denver")]
    public async Task Handler_SavesTheIanaId(string entered, string stored)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new Infrastructure.DefaultAgencyRoles());

        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, entered), CancellationToken.None);

        var saved = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.TimeZoneId);
        Assert.Equal(stored, saved.Value);
    }

    [Fact]
    public async Task Handler_ConvertsAWindowsId_WhenItReplacesAnExistingValue()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new Infrastructure.DefaultAgencyRoles());
        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Chicago"), CancellationToken.None);

        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific Standard Time"), CancellationToken.None);

        var saved = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.TimeZoneId);
        Assert.Equal("America/Los_Angeles", saved.Value);
    }
}
