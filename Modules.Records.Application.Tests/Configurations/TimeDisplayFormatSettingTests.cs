using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// <see cref="ConfigurationKeys.TimeDisplayFormat"/> takes "24h" or "12h" (#134, decided in #196), saved trimmed.
/// </summary>
public sealed class TimeDisplayFormatSettingTests
{
    private static readonly SetAgencyConfigurationCommandValidator Validator = new();

    [Theory]
    [InlineData("24h")]
    [InlineData("12h")]
    [InlineData(" 12h ")]
    public void Validator_AcceptsBothClocks(string value)
        => Assert.True(Validator.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeDisplayFormat, value)).IsValid);

    [Theory]
    [InlineData("12")]
    [InlineData("12H")]
    [InlineData("AM/PM")]
    [InlineData("")]
    public void Validator_RefusesAnythingElse(string value)
    {
        var result = Validator.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeDisplayFormat, value));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("TimeDisplayFormat must be one of: 24h, 12h"));
    }

    [Fact]
    public async Task Handler_SavesTheValueTrimmed()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new Infrastructure.DefaultAgencyRoles());

        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeDisplayFormat, " 12h "), CancellationToken.None);

        var saved = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.TimeDisplayFormat);
        Assert.Equal(TimeDisplayFormats.Hour12, saved.Value);
    }
}
