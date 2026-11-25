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
    [InlineData("None", new string[0])]
    [InlineData("none", new string[0])]
    public void TryParse_AcceptsRolesThatEditRecords_OrNone(string value, string[] expected)
    {
        Assert.True(LockTakeoverRoles.TryParse(value, out var roles, out var error));
        Assert.Null(error);
        Assert.Equal(expected, roles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",,")]
    [InlineData("Dispatcher")]
    [InlineData("Super")]
    [InlineData("Supervisor,Sergeant")]
    public void TryParse_RefusesReadOnlyOrUnknownRoles_AndEmptyLists(string value)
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
    public void EligibleRoles_AreTheRecordWriters()
    {
        Assert.Equal(
            [RoleNames.Admin, RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator, RoleNames.Records],
            LockTakeoverRoles.Eligible);
    }

    [Theory]
    [InlineData("Supervisor", true)]
    [InlineData("None", true)]
    [InlineData("Dispatcher", false)]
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
