using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Names.Nicknames;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;
using Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>The jurisdiction's nickname table: the standard list, local pairs and switching pairs off.</summary>
public sealed class NicknameTableFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    [Fact]
    public async Task StandardList_LoadsEachPairOnce_AndKeepsSwitchedOffPairsOff()
    {
        var distinct = StandardNicknameList.Pairs
            .Select(p => (MatchNormalizer.Name(p.GivenName), MatchNormalizer.Name(p.Nickname)))
            .Distinct()
            .Count();

        Assert.Equal(distinct, await Send(new LoadStandardNicknamesCommand()));
        Assert.Equal(0, await Send(new LoadStandardNicknamesCommand()));
        Assert.Equal(0, await Send(new LoadStandardNicknamesCommand(OnlyWhenEmpty: true)));

        var page = await Send(new GetNicknamesQuery("bill"));
        var pair = page.Items.First(p => p.GivenName == "bill" && p.Nickname == "billy");
        await Send(new SetNicknameActiveCommand(pair.Id, false));
        Assert.Equal(0, await Send(new LoadStandardNicknamesCommand()));

        var after = await Send(new GetNicknamesQuery("bill"));
        Assert.False(after.Items.Single(p => p.Id == pair.Id).IsActive);
        Assert.Equal(distinct, after.TableCount);
        Assert.Equal(distinct - 1, after.ActiveCount);

        // One outbox message for the load, not one per pair.
        await using var db = CreateDb();
        Assert.Single(await db.OutboxMessages.Where(o => o.Type.Contains("NameNicknamesLoaded")).ToListAsync());
        Assert.Equal(0, await db.OutboxMessages.CountAsync(o => o.Type.Contains("NameNicknameAdded")));
    }

    [Fact]
    public async Task LocalPair_IsUsedForMatching_AndCannotBeAddedTwice()
    {
        await Send(new LoadStandardNicknamesCommand());
        var nameId = await CreateNameAsync("Garza", "Guillermo", Dob);
        Assert.Empty(await Send(new FindNameMatchesQuery(NameTypes.Person, "Garza", "Memo", Dob)));

        var pairId = await Send(new AddNicknameCommand("Guillermo", "Memo"));

        var match = Assert.Single(await Send(new FindNameMatchesQuery(NameTypes.Person, "Garza", "Memo", Dob)));
        Assert.Equal(nameId, match.NameId);
        Assert.Equal("NICKNAME_DOB", Assert.Single(match.Evidence).Code);

        var duplicate = await Assert.ThrowsAsync<DomainException>(() => Send(new AddNicknameCommand("GUILLERMO", "memo.")));
        Assert.Equal("nickname.duplicate", duplicate.Code);

        await Send(new SetNicknameActiveCommand(pairId, false));
        var switchedOff = await Assert.ThrowsAsync<DomainException>(() => Send(new AddNicknameCommand("Guillermo", "Memo")));
        Assert.Contains("Switch it on", switchedOff.Message);

        var listed = Assert.Single((await Send(new GetNicknamesQuery("memo"))).Items);
        Assert.False(listed.IsStandard);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == pairId).OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal(2, audit.Count);
        Assert.Contains("Memo for Guillermo", audit[0].Message);
    }

    [Fact]
    public async Task AddingASameOrEmptyPair_IsAValidationError() =>
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new AddNicknameCommand("Ann", "ANN")));

    [Fact]
    public async Task Search_MatchesEitherName_FromTheStart()
    {
        await Send(new LoadStandardNicknamesCommand());

        var page = await Send(new GetNicknamesQuery("Liz", Take: 200));

        Assert.Contains(page.Items, p => p.GivenName == "elizabeth" && p.Nickname == "liz");
        Assert.All(page.Items, p => Assert.True(
            MatchNormalizer.Name(p.GivenName).StartsWith("LIZ") || MatchNormalizer.Name(p.Nickname).StartsWith("LIZ")));
    }
}
