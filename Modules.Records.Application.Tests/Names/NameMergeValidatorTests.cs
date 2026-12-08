using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using System.Reflection;

namespace Modules.Records.Application.Tests.Names;

/// <summary>The merge, unmerge and relink requests (phase 2c): their checks and who may send them.</summary>
public sealed class NameMergeValidatorTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    [Fact]
    public void Merge_AcceptsAKnownFieldAndAReason() =>
        Assert.True(new MergeNamesCommandValidator().Validate(
            new MergeNamesCommand(A, B, [NameMergeFields.SocialSecurityNumber], "Same SID")).IsValid);

    [Fact]
    public void Merge_RefusesTheSameName_AnUnknownField_AndNoReason()
    {
        var validator = new MergeNamesCommandValidator();
        Assert.False(validator.Validate(new MergeNamesCommand(A, A, [], "Same")).IsValid);
        Assert.False(validator.Validate(new MergeNamesCommand(A, B, ["Nickname"], "Same")).IsValid);
        Assert.False(validator.Validate(new MergeNamesCommand(A, B, [], " ")).IsValid);
        Assert.False(validator.Validate(new MergeNamesCommand(A, B, [], new string('x', NameMerge.ReasonMaxLength + 1))).IsValid);
    }

    [Fact]
    public void Unmerge_NeedsAReason()
    {
        var validator = new UnmergeNameCommandValidator();
        Assert.True(validator.Validate(new UnmergeNameCommand(Guid.NewGuid(), "Twins")).IsValid);
        Assert.False(validator.Validate(new UnmergeNameCommand(Guid.NewGuid(), "")).IsValid);
        Assert.False(validator.Validate(new UnmergeNameCommand(Guid.Empty, "Twins")).IsValid);
    }

    [Theory]
    [InlineData(NameLinkRecordTypes.Arrest, true)]
    [InlineData(NameLinkRecordTypes.Citation, true)]
    [InlineData(NameLinkRecordTypes.CaseFiling, true)]
    [InlineData(NameLinkRecordTypes.Involvement, true)]
    [InlineData(NameLinkRecordTypes.Mugshot, false)]
    [InlineData(NameLinkRecordTypes.Employer, false)]
    [InlineData("Incident", false)]
    public void Relink_OnlyMovesReportLinks(string recordType, bool valid) =>
        Assert.Equal(valid, new RelinkNameRecordCommandValidator().Validate(
            new RelinkNameRecordCommand(recordType, Guid.NewGuid(), A, B, "Wrong person chosen")).IsValid);

    [Fact]
    public void Relink_RefusesTheSameName_AndNoReason()
    {
        var validator = new RelinkNameRecordCommandValidator();
        Assert.False(validator.Validate(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, Guid.NewGuid(), A, A, "Same")).IsValid);
        Assert.False(validator.Validate(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, Guid.NewGuid(), A, B, "")).IsValid);
    }

    [Theory]
    [InlineData(typeof(MergeNamesCommand))]
    [InlineData(typeof(UnmergeNameCommand))]
    [InlineData(typeof(RelinkNameRecordCommand))]
    [InlineData(typeof(GetNameMergePreviewQuery))]
    [InlineData(typeof(GetNameLinksQuery))]
    public void ChangingTheIndex_IsForAdminSupervisorAndRecords(Type request) =>
        Assert.Equal(
            [RoleNames.Admin, RoleNames.Supervisor, RoleNames.Records, RoleNames.RecordsSupervisor],
            RolePermissions.RolesWith(request.GetCustomAttribute<RequiresPermissionAttribute>()!.Permission));

    [Fact]
    public void MergeHistory_IsVisibleToAgencyStaff() =>
        Assert.Equal(
            Permissions.NameRead,
            typeof(GetNameMergesQuery).GetCustomAttribute<RequiresPermissionAttribute>()!.Permission);
}
