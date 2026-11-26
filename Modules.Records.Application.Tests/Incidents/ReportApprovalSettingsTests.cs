using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Incidents;

/// <summary>Roadmap 1.1: the report review settings accept their documented values and nothing else.</summary>
public sealed class ReportApprovalSettingsTests
{
    [Theory]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement", true)]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "Incident", true)]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "arrest; supplement", true)]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "None", true)]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "Incident,Citation", false)]
    [InlineData(ConfigurationKeys.ReportApprovalRequired, "", false)]
    [InlineData(ConfigurationKeys.ReportApprovalMode, "Supervisor", true)]
    [InlineData(ConfigurationKeys.ReportApprovalMode, "SelfApproval", true)]
    [InlineData(ConfigurationKeys.ReportApprovalMode, "Anyone", false)]
    [InlineData(ConfigurationKeys.ReportApprovalNibrsErrors, "Warn", true)]
    [InlineData(ConfigurationKeys.ReportApprovalNibrsErrors, "Block", true)]
    [InlineData(ConfigurationKeys.ReportApprovalNibrsErrors, "Ignore", false)]
    [InlineData(ConfigurationKeys.ReportAmendmentMode, "Audited", true)]
    [InlineData(ConfigurationKeys.ReportAmendmentMode, "RequiresReapproval", true)]
    [InlineData(ConfigurationKeys.ReportAmendmentMode, "Never", false)]
    public void Each_setting_accepts_only_its_values(string key, string value, bool valid)
    {
        var result = new SetAgencyConfigurationCommandValidator().Validate(new SetAgencyConfigurationCommand(key, value));
        Assert.Equal(valid, result.IsValid);
    }
}
