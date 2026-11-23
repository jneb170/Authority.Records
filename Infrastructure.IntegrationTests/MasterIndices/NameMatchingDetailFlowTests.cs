using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Matching on a name's detail (phase 2b of Documents/master-indices-plan.md): aliases,
/// additional dates of birth and SIDs get match keys, first names match on nicknames from the
/// standard list, and unidentified names never match on name.
/// </summary>
public sealed class NameMatchingDetailFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private Task<IReadOnlyList<Modules.Records.Application.DTOs.NameMatchCandidateDto>> Find(FindNameMatchesQuery query) => Send(query);

    private static IReadOnlyList<string> Codes(Modules.Records.Application.DTOs.NameMatchCandidateDto m) => m.Evidence.Select(e => e.Code).ToList();

    private async Task<IReadOnlyList<string>> KeySourcesAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.NameMatchKeyReadModels.Where(k => k.NameId == nameId).Select(k => k.KeySource).OrderBy(s => s).ToListAsync();
    }

    [Fact]
    public async Task Alias_IsFound_WithTheSameWeightAsTheName()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        await Send(new SaveNameAliasCommand(nameId, null, null, "Smith-Reyes", "John", null));

        var byAlias = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Reyes", "John", Dob)));

        Assert.Equal(nameId, byAlias.NameId);
        Assert.Equal(["NAME_DOB", "ALIAS"], Codes(byAlias));
        Assert.Equal(MatchStrength.Strong, byAlias.Strength);
        Assert.Equal("Carter", byAlias.LastOrBusinessName); // the record, not the alias, is returned
    }

    [Fact]
    public async Task RemovingAnAlias_RemovesItsKeys()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        var aliasId = await Send(new SaveNameAliasCommand(nameId, null, null, "Smith", "John", null));
        Assert.Contains(NameMatchKeyReadModel.AliasKeySource, await KeySourcesAsync(nameId));

        await Send(new RemoveNameProfileItemCommand(nameId, NameProfileItemKinds.Alias, aliasId));

        Assert.DoesNotContain(NameMatchKeyReadModel.AliasKeySource, await KeySourcesAsync(nameId));
        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Smith", "John", Dob)));
    }

    [Fact]
    public async Task AdditionalDateOfBirth_IsFound_AndSaysSo()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", new DateTime(1990, 11, 30));
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, Dob));

        var match = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob)));

        Assert.Equal(["NAME_DOB", "OTHER_DOB"], Codes(match));
        Assert.False(match.HasConflicts);
    }

    [Fact]
    public async Task StateIdNumbers_GetKeys_ButOtherIdentifiersDoNot()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var other = await RoleAsync(PicklistTypes.NameIdentifierType, "PP");
        await Send(new SaveNameIdentifierCommand(nameId, null, sid, "TX-0123456", "TX"));
        await Send(new SaveNameIdentifierCommand(nameId, null, other, "P1234567", "US"));

        await using var db = CreateDb();
        var key = await db.NameMatchKeyReadModels.SingleAsync(k => k.NameId == nameId && k.KeySource == NameMatchKeyReadModel.StateIdKeySource);
        Assert.Equal(("TX0123456", "TX"), (key.StateIdKey, key.StateIdIssuerKey));
    }

    [Fact]
    public async Task Nickname_MatchesWithTheSameDateOfBirth_FromTheStandardList()
    {
        var nameId = await CreateNameAsync("Jones", "William", Dob);
        await CreateNameAsync("Jones", "William", new DateTime(1960, 1, 1));

        var match = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Jones", "Bill", Dob)));

        Assert.Equal(nameId, match.NameId);
        Assert.Equal(["NICKNAME_DOB"], Codes(match));

        // The first person search loaded the standard list, once, with one audit row.
        await using var db = CreateDb();
        Assert.True(await db.NameNicknames.CountAsync() > 2000);
        Assert.Single(await db.AuditLogReadModels.Where(a => a.EventType.Contains("NameNicknamesLoaded")).ToListAsync());
    }

    [Fact]
    public async Task SwitchingANicknameOff_StopsItMatching()
    {
        await CreateNameAsync("Jones", "William", Dob);
        Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Jones", "Bill", Dob)));

        // The list holds the pair both ways round (William has Bill, Bill has William); switch off both.
        List<Guid> pairIds;
        await using (var db = CreateDb())
            pairIds = await db.NameNicknames
                .Where(n => n.GivenNameKey == "WILLIAM" && n.NicknameKey == "BILL" || n.GivenNameKey == "BILL" && n.NicknameKey == "WILLIAM")
                .Select(n => n.Id)
                .ToListAsync();
        Assert.Equal(2, pairIds.Count);
        foreach (var pairId in pairIds)
            await Send(new SetNicknameActiveCommand(pairId, false));

        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Jones", "Bill", Dob)));
        // Billy is still William's nickname, so Billy still matches William.
        Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Jones", "Billy", Dob)));
    }

    [Fact]
    public async Task UnidentifiedNames_NeverMatchOnName()
    {
        var recordNumber = (await Send(new CreateNameCommand(
            NameTypes.Person, "Doe", "John", null, null, null, Dob, null, null, null, null, null, null,
            null, null, "123456AB9", null, null, false, null, IsUnidentified: true))).RecordNumber;
        var realJohnDoe = await CreateNameAsync("Doe", "John", Dob);

        // A real John Doe being entered does not match the unidentified entry by name...
        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "Doe", "John", Dob));
        Assert.Equal([realJohnDoe], matches.Select(m => m.NameId));

        // ...an unidentified entry being entered matches nobody by name...
        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Doe", "John", Dob, IsUnidentified: true)));

        // ...but its fingerprint-backed number still finds it.
        var byFbi = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Okafor", "Daniel", FbiNumber: "123456AB9")));
        Assert.Equal(recordNumber, byFbi.RecordNumber);
    }

    [Fact]
    public async Task Rebuild_RecreatesEveryKindOfKey()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        await Send(new SaveNameAliasCommand(nameId, null, null, "Smith", "John", null));
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, new DateTime(1986, 1, 1)));
        await Send(new SaveNameIdentifierCommand(nameId, null, sid, "0123456", "TX"));
        var before = await KeySourcesAsync(nameId);

        await Send(new RebuildReadModelsCommand());

        Assert.Equal(before, await KeySourcesAsync(nameId));
        Assert.Equal(
            [NameMatchKeyReadModel.AliasKeySource, NameMatchKeyReadModel.AdditionalDateOfBirthKeySource,
             NameMatchKeyReadModel.PrimaryKeySource, NameMatchKeyReadModel.StateIdKeySource],
            before.Order());
        Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Smith", "John", Dob)));
    }

    [Fact]
    public async Task ReplayingADetailEvent_WritesNothingNew()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        var aliasId = await Send(new SaveNameAliasCommand(nameId, null, null, "Smith", "John", null));

        List<Guid> keyIds;
        await using (var db = CreateDb())
            keyIds = await db.NameMatchKeyReadModels.Where(k => k.NameId == nameId).Select(k => k.Id).OrderBy(i => i).ToListAsync();

        await Publish(new Modules.Records.Domain.DomainEvents.NameProfileItemAddedDomainEvent(
            nameId, NameProfileItemKinds.Alias, aliasId, null, null, UserA));

        await using var after = CreateDb();
        Assert.Equal(keyIds, await after.NameMatchKeyReadModels.Where(k => k.NameId == nameId).Select(k => k.Id).OrderBy(i => i).ToListAsync());
    }
}
