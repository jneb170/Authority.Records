using Modules.Records.Application.Involvements.Commands.LinkLocationInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Involvements;

public sealed class InvolvementCommandValidatorTests
{
    [Fact]
    public void LinkName_AcceptsEveryReportType()
    {
        var validator = new LinkNameInvolvementCommandValidator();
        foreach (var ownerType in new[] { InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation })
            Assert.True(validator.Validate(new LinkNameInvolvementCommand(ownerType, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())).IsValid);
    }

    [Fact]
    public void LinkName_RejectsANonReportOwner_AndMissingIds()
    {
        var validator = new LinkNameInvolvementCommandValidator();

        Assert.False(validator.Validate(new LinkNameInvolvementCommand("Name", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, Guid.Empty, Guid.NewGuid(), Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.Empty, Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty)).IsValid);
    }

    [Fact]
    public void LinkLocation_RejectsAMissingRole()
    {
        var validator = new LinkLocationInvolvementCommandValidator();

        Assert.True(validator.Validate(new LinkLocationInvolvementCommand(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new LinkLocationInvolvementCommand(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), Guid.NewGuid(), Guid.Empty)).IsValid);
    }

    [Theory]
    [InlineData(MasterIndexTypes.Name, true)]
    [InlineData(MasterIndexTypes.Location, true)]
    [InlineData(MasterIndexTypes.Vehicle, true)]
    [InlineData("Organization", false)]
    [InlineData("", false)]
    public void UpdateAndUnlink_OnlyAcceptKnownIndices(string indexType, bool valid)
    {
        Assert.Equal(valid, new UpdateInvolvementCommandValidator()
            .Validate(new UpdateInvolvementCommand(indexType, Guid.NewGuid(), Guid.NewGuid(), null)).IsValid);
        Assert.Equal(valid, new UnlinkInvolvementCommandValidator()
            .Validate(new UnlinkInvolvementCommand(indexType, Guid.NewGuid())).IsValid);
    }
}
