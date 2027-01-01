using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Databases seeded before the NCIC descriptor defaults hold the Test Data page's race, hair and
/// eye codes; the conversion moves names to the NCIC codes and retires the old items.
/// </summary>
public sealed class LegacyDescriptorCodeTests : MasterIndexHarness
{
    [Fact]
    public async Task LegacyCodes_AreReplaced_OnNamesReadModelsAndHistory_AndRetired()
    {
        var white = await Legacy(PicklistTypes.Race, "W", "White");
        var hispanic = await Legacy(PicklistTypes.Race, "H", "Hispanic or Latino");
        var unknownRace = await Legacy(PicklistTypes.Race, "U", "Unknown");
        var brownHair = await Legacy(PicklistTypes.HairColor, "BRN", "Brown");
        var blackHair = await Legacy(PicklistTypes.HairColor, "BLK", "Black");
        var unknownEyes = await Legacy(PicklistTypes.EyeColor, "UNK", "Unknown");
        var edited = await Legacy(PicklistTypes.EyeColor, "OTH", "Other (see notes)"); // not the legacy label

        var recordNumber = (await Send(new CreateNameCommand(NameTypes.Person, "Reyes", "Anthony", null, null, hispanic,
            null, null, null, 69, 175, brownHair, unknownEyes, null, null, null, null, null, false, null))).RecordNumber;
        await using (var db = CreateDb())
        {
            var id = await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
            await Send(new RecordNameDescriptorsCommand(id, DateTime.UtcNow.Date, null, 180, null, null, null));
        }
        var other = (await Send(new CreateNameCommand(NameTypes.Person, "Brooks", "Hannah", null, null, white,
            null, null, null, null, null, blackHair, null, null, null, null, null, null, false, null))).RecordNumber;
        Guid versionBefore, otherVersionBefore;
        await using (var db = CreateDb())
        {
            versionBefore = await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.ContentVersion).SingleAsync();
            otherVersionBefore = await db.Names.Where(n => n.RecordNumber == other).Select(n => n.ContentVersion).SingleAsync();
        }

        // Another's race was the legacy code once and is not now: only the history says it (roadmap 1.29).
        var once = (await Send(new CreateNameCommand(NameTypes.Person, "Ortega", "Luis", null, null, hispanic,
            null, null, null, null, null, null, null, null, null, null, null, null, false, null))).RecordNumber;
        await using (var db = CreateDb())
        {
            var was = await db.Names.SingleAsync(n => n.RecordNumber == once);
            db.Entry(was).Property(n => n.RaceId).CurrentValue = white;
            await db.SaveChangesAsync();
        }

        var changed = await Send(new ConvertLegacyDescriptorCodesCommand());

        Assert.Equal(1, changed);
        await using var check = CreateDb();
        var races = await check.IndexFacts.AsNoTracking().Where(f => f.Field == "race").OrderBy(f => f.Kind == IndexFactKinds.Changed).ToListAsync();
        Assert.Equal([(unknownRace.ToString(), "Hispanic or Latino"), (white.ToString(), "White")], races.Select(f => (f.Value!, f.Label!)));
        var items = await check.PicklistItems.AsNoTracking().ToListAsync();
        Guid Item(string type, string value) => items.Single(i => i.PicklistType == type && i.Value == value).Id;

        var name = await check.Names.AsNoTracking().Include(n => n.DescriptorHistory).SingleAsync(n => n.RecordNumber == recordNumber);
        Assert.Equal(unknownRace, name.RaceId);
        Assert.Equal(Item(PicklistTypes.Ethnicity, "H"), name.EthnicityId);
        Assert.Equal(Item(PicklistTypes.HairColor, "BRO"), name.HairColorId);
        Assert.Equal(Item(PicklistTypes.EyeColor, "XXX"), name.EyeColorId);
        Assert.All(name.DescriptorHistory, e => Assert.Equal(Item(PicklistTypes.HairColor, "BRO"), e.HairColorId));

        var readModel = await check.NameReadModels.AsNoTracking().SingleAsync(n => n.Id == name.Id);
        Assert.Equal((unknownRace, Item(PicklistTypes.HairColor, "BRO"), Item(PicklistTypes.EyeColor, "XXX"), name.EthnicityId),
            (readModel.RaceId, readModel.HairColorId, readModel.EyeColorId, readModel.EthnicityId));
        // The conversion is a new version of the name (a screen holding the legacy code cannot save it back), and the
        // row, which no projection writes for a bulk update, takes the same one with the same change.
        Assert.NotEqual(versionBefore, name.ContentVersion);
        Assert.Equal(name.ContentVersion, readModel.ContentVersion);

        // A shared code keeps its item and takes the NCIC label; names on it are untouched.
        var brooks = await check.Names.AsNoTracking().SingleAsync(n => n.RecordNumber == other);
        Assert.Equal((white, blackHair), (brooks.RaceId!.Value, brooks.HairColorId!.Value));
        Assert.Equal(otherVersionBefore, brooks.ContentVersion);
        Assert.Equal(otherVersionBefore, await check.NameReadModels.Where(n => n.Id == brooks.Id).Select(n => n.ContentVersion).SingleAsync());
        Assert.Equal("Black", items.Single(i => i.Id == Item(PicklistTypes.Race, "B")).Label);

        // The lists show each NCIC value once, and none of the retired ones.
        var hair = await Send(new GetPicklistItemsQuery(PicklistTypes.HairColor));
        Assert.DoesNotContain(hair, i => i.Value is "BRN" or "UNK");
        Assert.Single(hair, i => i.Label.StartsWith("Brown"));
        var race = await Send(new GetPicklistItemsQuery(PicklistTypes.Race));
        Assert.DoesNotContain(race, i => i.Value == "H");

        // An item an admin edited is left alone.
        Assert.True(items.Single(i => i.Id == edited).IsActive);

        Assert.Equal(0, await Send(new ConvertLegacyDescriptorCodesCommand()));
    }

    [Fact]
    public async Task DatabaseWithOnlyNcicCodes_IsLeftAlone()
    {
        await RoleAsync(PicklistTypes.HairColor, "BRO");
        Assert.Equal(0, await Send(new ConvertLegacyDescriptorCodesCommand()));
        await using var db = CreateDb();
        Assert.All(await db.PicklistItems.ToListAsync(), i => Assert.True(i.IsActive));
    }

    /// <summary>
    /// An item as such a database holds it: written directly, since the create command now seeds the list's NCIC defaults
    /// first (1.25 PR 14), as no database from before them had.
    /// </summary>
    private async Task<Guid> Legacy(string type, string value, string label)
    {
        await using var db = CreateDb();
        var item = new Modules.Records.Domain.Entities.PicklistItem(JurisdictionId, Acting.AgencyId, type, value, label, 1);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }
}
