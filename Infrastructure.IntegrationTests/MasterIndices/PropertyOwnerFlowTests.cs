using Modules.Records.Application.PropertyItems;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyCrossReferences;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The owner a report records for a property item (roadmap 1.10, D11) and the stolen notice (D10),
/// through the real pipeline: the owner as a name link that merge, unmerge and relink move, search
/// by owner within the agency, and what another agency learns when the reporting agency allows it.
/// </summary>
public sealed class PropertyOwnerFlowTests : MasterIndexHarness
{
    private static PropertyItemDetailsInput Laptop(string serial = "C02XK1234") => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Apple",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = serial
    };

    private Task<Guid> Role(string value) => RoleAsync(PicklistTypes.PropertyInvolvementRole, value);

    private async Task<Guid> ItemAsync(PropertyItemDetailsInput details) => (await Send(new CreatePropertyItemCommand(details))).Id;

    private async Task<Guid> StolenAsync(Guid incident, Guid item, Guid? owner = null) =>
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, await Role("7"), null,
            new ReportPropertyFactsInput { OwnerNameId = owner }));

    private async Task SetNoticeAsync(Guid agencyId, string value, Guid? jurisdictionId = null)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId ?? JurisdictionId, agencyId, ConfigurationKeys.PropertyStolenNotice, value));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task TheOwner_IsWhatTheReportRecords_AndSearchByOwnerStaysInTheAgency()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Reyes", "Ana");
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        await ItemAsync(Laptop("ZZZZ9999"));
        await StolenAsync(incident, laptop, owner);

        Assert.Equal(owner, Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).OwnerNameId);
        var owned = await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner));
        Assert.Equal(laptop, Assert.Single(owned.Items).Id);
        Assert.Contains(await Send(new GetNameLinksQuery(owner)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);

        // Another agency's search by the same owner finds nothing: the owner is A's report fact.
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner))).Items);
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(owner)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);
    }

    [Fact]
    public async Task AMergedAwayOwner_IsRefusedWithTheRecordToChoose()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        var incident = await CreateIncidentAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await StolenAsync(incident, await ItemAsync(Laptop("NOSUCH01")), Guid.NewGuid()));
        var merged = await Assert.ThrowsAsync<InvalidOperationException>(async () => await StolenAsync(incident, await ItemAsync(Laptop()), retired));
        Assert.Contains(merge.SurvivorRecordNumber.ToString(), merged.Message);
    }

    [Fact]
    public async Task AMerge_MovesTheOwner_AnUnmergeMovesItBack_AndARelinkMovesIt()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var incident = await CreateIncidentAsync();
        var stolen = await StolenAsync(incident, await ItemAsync(Laptop()), retired);

        // Another agency's report naming the same owner moves too: a merge follows every link.
        ActAs(UserB, AgencyB);
        var incidentOfB = await CreateIncidentAsync();
        var stolenOfB = await StolenAsync(incidentOfB, await ItemAsync(Laptop("ZZZZ9999")), retired);

        ActAs(UserA, AgencyA);
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        Assert.Equal(survivor, await OwnerOfAsync(stolen));
        Assert.Equal(survivor, await OwnerOfAsync(stolenOfB));
        // Counted for the reviewer only where they can see it (roadmap 1.3, D35): agency B's owner moves, uncounted.
        Assert.Equal(1, merge.ReportLinksMoved);

        var undone = await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Equal(retired, await OwnerOfAsync(stolen));
        Assert.Equal(retired, await OwnerOfAsync(stolenOfB));
        Assert.Equal(1, undone.ItemsMovedBack);

        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.PropertyOwner, stolen, retired, other, "The owner was the neighbour"));
        Assert.Equal(other, await OwnerOfAsync(stolen));

        // A reviewer relinks only their own agency's records.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.PropertyOwner, stolenOfB, retired, other, "Not ours")));
        Assert.Equal(retired, await OwnerOfAsync(stolenOfB));
    }

    [Fact]
    public async Task ASaveThatLeavesTheOwner_KeepsIt_AndOneThatClearsIt_ClearsIt()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Reyes", "Ana");
        var incident = await CreateIncidentAsync();
        var stolen = await StolenAsync(incident, await ItemAsync(Laptop()), owner);

        await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { OwnerNameId = owner, Value = 900 }));
        Assert.Equal(owner, await OwnerOfAsync(stolen));
        await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Value = 900 }));
        Assert.Null(await OwnerOfAsync(stolen));
    }

    [Fact]
    public async Task TheStolenNotice_NamesTheAgencyOnlyWhenItAllows_AndOnlyUntilItRecordsTheRecovery()
    {
        ActAs(UserA, AgencyA);
        var laptop = await ItemAsync(Laptop());
        var incident = await CreateIncidentAsync();
        await StolenAsync(incident, laptop);

        // Off by default: agency B learns nothing. A choice stored in another jurisdiction does not switch it on here.
        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName, jurisdictionId: Guid.NewGuid());
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);

        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName);
        Assert.Single((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);
        var twin = (await Send(new CreatePropertyItemCommand(Laptop(), ReviewedMatchItemIds: [laptop]))).Id;
        var match = (await Send(new GetPropertyCrossReferencesQuery(twin)))!.Single(c => c.PropertyItemId == laptop);
        Assert.Single(match.ReportedStolenBy!);

        // The reporting agency never sees a notice about itself.
        ActAs(UserA, AgencyA);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);

        // Once A records the recovery, the notice goes.
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"),
            DateTime.UtcNow.Date.AddDays(-1)));
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);
    }

    [Fact]
    public async Task TheStolenNotice_IgnoresAVoidedReport_AndARecoveryEnteredBeforeTheTheft()
    {
        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName);
        ActAs(UserA, AgencyA);
        var bike = await ItemAsync(Laptop() with { PropertyDescriptionCode = "04", Make = "Trek", SerialNumber = "WTU123456" });
        var laptop = await ItemAsync(Laptop());

        // Found and recovered first, reported stolen (with the earlier theft date) the next day.
        var found = await CreateIncidentAsync();
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, found, bike, await Role("5"), DateTime.UtcNow.Date.AddDays(-1)));
        var theft = await CreateIncidentAsync();
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, theft, bike, await Role("7"), DateTime.UtcNow.Date.AddDays(-3)));

        // A theft on a report later voided as entered in error.
        var voided = await CreateIncidentAsync();
        await StolenAsync(voided, laptop);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == voided)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Voided));

        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(bike)))!.ReportedStolenBy!);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);
    }

    [Fact]
    public async Task TheStolenNotice_IsOnTheCandidatesThatStopACreate()
    {
        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName);
        ActAs(UserA, AgencyA);
        var laptop = await ItemAsync(Laptop());
        await StolenAsync(await CreateIncidentAsync(), laptop);

        ActAs(UserB, AgencyB);
        var stop = await Assert.ThrowsAsync<PossibleDuplicatePropertyException>(() => Send(new CreatePropertyItemCommand(Laptop())));
        Assert.Single(stop.Matches.Single(m => m.PropertyItemId == laptop).ReportedStolenBy!);
    }

    [Fact]
    public async Task AnArchivedReportsOwner_CanBeRelinkedAsAPersonCan_AndSearchByOwnerFindsCash()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Reyes", "Ana");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var incident = await CreateIncidentAsync();
        var cash = await ItemAsync(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "20", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None
        });
        var stolen = await StolenAsync(incident, cash, owner);

        Assert.Equal(cash, Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner))).Items).Id);

        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Archived));
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.PropertyOwner, stolen, owner, other, "Wrong owner"));
        Assert.Equal(other, await OwnerOfAsync(stolen));

        // A voided incident refuses it, as any change to its involvements.
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Voided));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.PropertyOwner, stolen, other, owner, "Back again")));
        Assert.Equal(other, await OwnerOfAsync(stolen));
    }

    [Fact]
    public async Task AReviewerInAnotherAgency_LearnsNothingOfTheOwnerLinksFromTheMerge()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var stolen = await StolenAsync(await CreateIncidentAsync(), await ItemAsync(Laptop()), retired);

        ActAs(UserB, AgencyB);
        await using (var db = CreateDb())
        {
            var numbers = await db.Names.Where(n => n.Id == survivor || n.Id == retired)
                .ToDictionaryAsync(n => n.Id, n => n.RecordNumber);
            var preview = (await Send(new GetNameMergePreviewQuery(numbers[survivor], numbers[retired])))!;
            Assert.Equal(0, preview.First.Involvements + preview.Second.Involvements);
        }
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(retired)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);

        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        Assert.Equal(0, merge.ReportLinksMoved);
        Assert.Equal(survivor, await OwnerOfAsync(stolen));
    }

    [Fact]
    public async Task AnUnmerge_LeavesAnOwnerRelinkedSinceTheMerge()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var stolen = await StolenAsync(await CreateIncidentAsync(), await ItemAsync(Laptop()), retired);
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        Assert.Contains(await Send(new GetNameLinksQuery(survivor)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);

        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.PropertyOwner, stolen, survivor, other, "The owner was the neighbour"));
        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));

        Assert.Equal(other, await OwnerOfAsync(stolen));
    }

    [Fact]
    public async Task TheStolenNotice_StaysOnForAReportThatBecameJuvenile_WhoeverReadsTheItem()
    {
        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName);
        ActAs(UserA, AgencyA);
        var laptop = await ItemAsync(Laptop());
        var incident = await CreateIncidentAsync();
        await StolenAsync(incident, laptop);

        // A juvenile suspect restricts agency A's report (roadmap 1.3 PR 4b).
        var juvenile = await CreateNameAsync("YOUNG", "RILEY", DateTime.UtcNow.Date.AddYears(-15).AddDays(-10));
        await Send(new Modules.Records.Application.Involvements.Commands.LinkNameInvolvement.LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, juvenile, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await using (var db = CreateDb())
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == incident && r.Restrictions != 0));

        // An officer of agency B holds no restricted access. The notice is a protective yes or no that names only the
        // agency, so it does not go quiet because the report is one this reader could not open (D36).
        ActAs(UserB, AgencyB);
        ActWith(Modules.Records.Application.Abstractions.RolePermissions.For(Modules.Records.Application.Abstractions.RoleNames.Officer));
        Assert.Single((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);
        ActWith(null);
    }

    [Fact]
    public async Task TheStolenNotice_IgnoresADeletedReport()
    {
        await SetNoticeAsync(AgencyA, PropertyStolenNoticeModes.AgencyName);
        ActAs(UserA, AgencyA);
        var laptop = await ItemAsync(Laptop());
        var incident = await CreateIncidentAsync();
        await StolenAsync(incident, laptop);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.IsDeleted, true));

        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!);
    }

    [Fact]
    public async Task WithoutPropertyRead_OwnerLinksAreNeitherListedNorMoved()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Reyes", "Ana");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var stolen = await StolenAsync(await CreateIncidentAsync(), await ItemAsync(Laptop()), owner);

        ActWith(Modules.Records.Application.Abstractions.Permissions.All
            .Where(p => p != Modules.Records.Application.Abstractions.Permissions.PropertyRead).ToHashSet());
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(owner)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.PropertyOwner, stolen, owner, other, "Wrong owner")));

        ActWith(null);
        Assert.Equal(owner, await OwnerOfAsync(stolen));
        Assert.Contains(await Send(new GetNameLinksQuery(owner)), l => l.RecordType == NameLinkRecordTypes.PropertyOwner);
    }

    [Fact]
    public async Task OwnersOnAReportTypeTheUserCannotRead_AreNeitherSearchedNorCounted()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Reyes", "Ana");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var laptop = await ItemAsync(Laptop());
        await StolenAsync(await CreateIncidentAsync(), laptop, owner);
        long ownerNumber, otherNumber;
        await using (var db = CreateDb())
        {
            ownerNumber = await db.Names.Where(n => n.Id == owner).Select(n => n.RecordNumber).SingleAsync();
            otherNumber = await db.Names.Where(n => n.Id == other).Select(n => n.RecordNumber).SingleAsync();
        }

        // Property read, but no incident read: the incident's owner fact is not theirs to see.
        ActWith(Modules.Records.Application.Abstractions.Permissions.All
            .Where(p => p != Modules.Records.Application.Abstractions.Permissions.IncidentRead).ToHashSet());
        Assert.Empty((await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner))).Items);
        var preview = (await Send(new GetNameMergePreviewQuery(ownerNumber, otherNumber)))!;
        Assert.Equal(0, preview.First.Involvements + preview.Second.Involvements);

        // Nor without name read: the owner is a name record.
        ActWith(Modules.Records.Application.Abstractions.Permissions.All
            .Where(p => p != Modules.Records.Application.Abstractions.Permissions.NameRead).ToHashSet());
        Assert.Empty((await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner))).Items);

        ActWith(null);
        Assert.Equal(laptop, Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner))).Items).Id);
    }

    private async Task<Guid?> OwnerOfAsync(Guid involvementId)
    {
        await using var db = CreateDb();
        return await db.PropertyInvolvements.IgnoreQueryFilters()
            .Where(x => x.Id == involvementId).Select(x => x.OwnerNameId).SingleAsync();
    }
}
