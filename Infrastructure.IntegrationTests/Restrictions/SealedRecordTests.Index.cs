using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>What was learned from a sealed record, where the index brings names together (3.3 D18): possible duplicates and a place's organizations.</summary>
public sealed partial class SealedRecordTests
{
    private async Task<long> NumberOfNameAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    [Fact]
    public async Task Two_names_that_only_a_sealed_arrest_makes_alike_are_on_the_custodians_queue_alone()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(person);
        await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", "DEX", null, InvolvementOwnerTypes.Arrest, arrest.Id));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, YearsAgo(38), InvolvementOwnerTypes.Arrest, arrest.Id));
        var byAlias = await CreateNameAsync("QUILLFEATHER", "DEX", YearsAgo(38));
        var byName = await CreateNameAsync("MARLOW", "DEXTER", YearsAgo(40));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        async Task<List<NameDuplicateCandidateDto>> QueueAsync(string status = NameDuplicateStatuses.Open)
        {
            var page = await Send(new GetNameDuplicateCandidatesQuery(status));
            Assert.Equal(page.Items.Count, page.TotalCount);
            Assert.Equal((await Send(new GetNameDuplicateCandidatesQuery())).Items.Count, page.OpenCount);
            return [.. page.Items];
        }
        static bool Is(NameDuplicateCandidateDto pair, Guid other) => pair.First.NameId == other || pair.Second.NameId == other;

        // The scan's own count tells whoever pressed the button of the one pair they may see.
        AsReader();
        Assert.Equal(1, (await Send(new ScanNameDuplicatesCommand(FullScan: true))).PairsFound);
        Assert.True(Is(Assert.Single(await QueueAsync()), byName));
        Assert.Equal(0, (await Send(new GetNameDuplicateCandidatesQuery())).LastPairsFound);

        AsCustodian();
        var both = await QueueAsync();
        Assert.Equal(2, both.Count);
        Assert.Equal(2, (await Send(new GetNameDuplicateCandidatesQuery())).LastPairsFound);
        var pair = both.Single(p => Is(p, byAlias));

        // Side by side, and set aside: the same.
        var numbers = (First: await NumberOfNameAsync(person), Second: await NumberOfNameAsync(byAlias));
        var whole = (await Send(new GetNameMergePreviewQuery(numbers.First, numbers.Second)))!;
        Assert.Equal((pair.Id, pair.Score), (whole.DuplicateCandidateId, whole.Score));
        Assert.NotEmpty(whole.Evidence);
        await Send(new DismissNameDuplicateCommand(pair.Id));
        Assert.Single(await QueueAsync(NameDuplicateStatuses.Dismissed));
        AsReader();
        Assert.Empty(await QueueAsync(NameDuplicateStatuses.Dismissed));
        var seen = (await Send(new GetNameMergePreviewQuery(numbers.First, numbers.Second)))!;
        Assert.Null(seen.DuplicateCandidateId);
        Assert.DoesNotContain(seen.Evidence, e => whole.Evidence.Any(w => w.Code == e.Code));

        // The queue is everybody's: put back by somebody who does not see why, the pair stays on it.
        await Send(new ReopenNameDuplicateCommand(pair.Id));
        Assert.Single(await QueueAsync());
        AsCustodian();
        Assert.Equal(2, (await QueueAsync()).Count);

        // Merged, the reason they were thought one person is the custodian's too.
        await Send(new MergeNamesCommand(person, byAlias, [], "Same person", pair.Id));
        Assert.NotEmpty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
        AsReader();
        Assert.Empty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
    }

    [Fact]
    public async Task A_place_does_not_list_an_organization_or_a_contact_a_sealed_arrest_told_of()
    {
        AsAuthor();
        var arrest = await ArrestOfAsync(await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "HUGH", "Witness"));
        var place = await CreateLocationAsync("Sealed St");
        var shop = await OrganizationAsync("Northside Pawn", place);
        var garage = await OrganizationAsync("Harbor Garage");
        await SendPastDuplicateCheckAsync(
            new SaveNameAddressCommand(garage, null, place, await RoleAsync(PicklistTypes.NameAddressType, NameAddressTypes.Premises), null, null,
                InvolvementOwnerTypes.Arrest, arrest.Id),
            (c, ids, reason) => c with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
        var keyHolder = await CreateNameAsync("YBARRA", "MARISOL", YearsAgo(40));
        await Send(new SaveNameOrganizationContactCommand(
            shop, null, keyHolder, OrganizationContactRoles.KeyHolder, null, null, null, InvolvementOwnerTypes.Arrest, arrest.Id));

        async Task<(bool Garage, bool KeyHolder)> ListedAsync()
        {
            var here = (await Send(new GetLocationOrganizationsQuery(place)))!.Page.Items;
            return (here.Any(o => o.NameId == garage), here.Single(o => o.NameId == shop).Contacts.Any(c => c.NameId == keyHolder));
        }
        AsReader();
        Assert.Equal((true, true), await ListedAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        foreach (var become in new Action[] { AsReader, AsAuthor, AsAnotherAgencysCustodian })
        {
            become();
            Assert.Equal((false, false), await ListedAsync());
        }
        AsCustodian();
        Assert.Equal((true, true), await ListedAsync());
    }

    private async Task<Guid> OrganizationAsync(string name, Guid? premises = null)
    {
        var number = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            NameTypes.Business, name, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, OrganizationType: OrganizationTypes.Business, PremisesLocationId: premises))).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }
}
