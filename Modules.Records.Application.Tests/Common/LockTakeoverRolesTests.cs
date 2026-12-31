using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Common;

/// <summary>The LockTakeoverRoles setting and the takeover reason rules (issue #127).</summary>
public sealed class LockTakeoverRolesTests
{
    [Theory]
    [InlineData("Supervisor,Admin", new[] { RoleNames.Supervisor, RoleNames.Admin })]
    [InlineData(" supervisor ; ADMIN ; Supervisor ", new[] { RoleNames.Supervisor, RoleNames.Admin })]
    [InlineData("Officer", new[] { RoleNames.Officer })]
    [InlineData("Records,Investigator", new[] { RoleNames.Records, RoleNames.Investigator })]
    [InlineData("Dispatcher", new[] { RoleNames.Dispatcher })] // refused on save unless the agency lets it edit records
    [InlineData("custom-abcdef123456, officer", new[] { "custom-abcdef123456", RoleNames.Officer })] // one of an agency's own (1.3R, R16)
    [InlineData("None", new string[0])]
    [InlineData("none", new string[0])]
    public void TryParse_AcceptsAgencyRoles_OrNone(string value, string[] expected)
    {
        Assert.True(LockTakeoverRoles.TryParse(value, out var roles, out var error));
        Assert.Null(error);
        Assert.Equal(expected, roles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",,")]
    [InlineData("Super")]
    [InlineData("Supervisor,Sergeant")]
    [InlineData("custom-abc")]
    public void TryParse_RefusesSuperOrUnknownRoles_AndEmptyLists(string value)
    {
        Assert.False(LockTakeoverRoles.TryParse(value, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Default_IsSupervisorAndAdmin()
    {
        Assert.Equal([RoleNames.Supervisor, RoleNames.Admin], LockTakeoverRoles.Default);
        Assert.Equal("Supervisor,Admin", LockTakeoverRoles.DefaultValue);
        Assert.True(LockTakeoverRoles.TryParse(LockTakeoverRoles.DefaultValue, out _, out _));
    }

    [Fact]
    public void TheDefaultReadOnlyRolesDoNotEditRecords()
    {
        Assert.Equal(
            [RoleNames.Command, RoleNames.Dispatcher, RoleNames.EvidenceTechnician, RoleNames.Analyst, RoleNames.Auditor, RoleNames.CustodianOfRecords,
                RoleNames.RecordsManagementOfficer],
            LockTakeoverRoles.NotEditingRecords(RoleNames.Agency, new Infrastructure.DefaultAgencyRoles(), Guid.NewGuid()));
    }

    [Theory]
    [InlineData("Supervisor", true)]
    [InlineData("None", true)]
    [InlineData("Night sergeant", true)] // may be what the agency calls a role: its roles say, in the handler (1.3R, R16)
    [InlineData("Supervisor,Night sergeant", true)]
    [InlineData("Super", false)]
    [InlineData("Supervisor,Super", false)]
    [InlineData("Night sergeant,x", false)]
    [InlineData("", false)]
    public void ConfigurationValidator_ChecksTheSetting(string value, bool valid)
    {
        var result = new SetAgencyConfigurationCommandValidator()
            .Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, value));
        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [InlineData("Officer off shift", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void TakeOverValidator_RequiresAReason(string reason, bool valid)
    {
        var result = new TakeOverIncidentLockCommandValidator()
            .Validate(new TakeOverIncidentLockCommand(Guid.NewGuid(), reason));
        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void TakeOverValidator_CapsTheReasonLength()
    {
        var validator = new TakeOverIncidentLockCommandValidator();
        Assert.True(validator.Validate(new TakeOverIncidentLockCommand(Guid.NewGuid(), new string('x', 250))).IsValid);
        Assert.False(validator.Validate(new TakeOverIncidentLockCommand(Guid.NewGuid(), new string('x', 251))).IsValid);
    }
}
