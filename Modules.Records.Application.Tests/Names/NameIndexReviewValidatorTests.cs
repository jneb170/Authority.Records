using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Names;

public sealed class NameIndexReviewValidatorTests
{
    [Fact]
    public void AddNickname_AcceptsTwoDifferentNames() =>
        Assert.True(new AddNicknameCommandValidator().Validate(new AddNicknameCommand("Guillermo", "Memo")).IsValid);

    [Theory]
    [InlineData("", "Memo")]
    [InlineData("Guillermo", "")]
    [InlineData("...", "Memo")]
    [InlineData("Guillermo", "123")]
    [InlineData("Guillermo", "guillermo.")]
    public void AddNickname_RefusesMissingLetterlessOrSameNames(string given, string nickname) =>
        Assert.False(new AddNicknameCommandValidator().Validate(new AddNicknameCommand(given, nickname)).IsValid);

    [Fact]
    public void AddNickname_RefusesNamesLongerThanTheColumn() =>
        Assert.False(new AddNicknameCommandValidator().Validate(
            new AddNicknameCommand(new string('A', NameNickname.MaxNameLength + 1), "Al")).IsValid);

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, GetNicknamesQuery.MaxPageSize, true)]
    [InlineData(-1, 10, false)]
    [InlineData(0, 0, false)]
    [InlineData(0, GetNicknamesQuery.MaxPageSize + 1, false)]
    public void GetNicknames_ChecksPaging(int skip, int take, bool valid) =>
        Assert.Equal(valid, new GetNicknamesQueryValidator().Validate(new GetNicknamesQuery(null, true, skip, take)).IsValid);

    [Theory]
    [InlineData(NameDuplicateStatuses.Open, true)]
    [InlineData(NameDuplicateStatuses.Dismissed, true)]
    [InlineData(NameDuplicateStatuses.Closed, true)]
    [InlineData(NameDuplicateStatuses.Merged, true)]
    [InlineData("Deleted", false)]
    [InlineData("", false)]
    public void GetNameDuplicateCandidates_AcceptsTheKnownStatuses(string status, bool valid) =>
        Assert.Equal(valid, new GetNameDuplicateCandidatesQueryValidator().Validate(new GetNameDuplicateCandidatesQuery(status)).IsValid);

    [Fact]
    public void GetNameDuplicateCandidates_ChecksPaging()
    {
        var validator = new GetNameDuplicateCandidatesQueryValidator();
        Assert.False(validator.Validate(new GetNameDuplicateCandidatesQuery(Take: 0)).IsValid);
        Assert.False(validator.Validate(new GetNameDuplicateCandidatesQuery(Take: GetNameDuplicateCandidatesQuery.MaxPageSize + 1)).IsValid);
        Assert.False(validator.Validate(new GetNameDuplicateCandidatesQuery(Skip: -1)).IsValid);
    }
}
