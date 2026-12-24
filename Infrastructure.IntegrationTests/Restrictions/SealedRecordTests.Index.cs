using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_names_that_only_a_sealed_arrest_makes_alike_are_on_the_custodians_queue_alone(bool scheduled)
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

        // The scan's own count tells whoever pressed the button of the one pair they may see. The host's scan has nobody to ask for: it
        // matches everything, and what it found is shown to each reviewer by what they may see, the same.
        AsReader();
        if (scheduled)
            await RunNameDuplicateScanAsync();
        else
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

        // The queue is everybody's, so whoever is not shown the pair neither sets it aside nor puts it back by an id noted before.
        async Task NotFoundAsync(IRequest request) =>
            Assert.Equal("duplicate.not-found", (await Assert.ThrowsAsync<DomainException>(() => Send(request))).Code);
        await NotFoundAsync(new ReopenNameDuplicateCommand(pair.Id));
        AsCustodian();
        await Send(new ReopenNameDuplicateCommand(pair.Id));
        AsReader();
        await NotFoundAsync(new DismissNameDuplicateCommand(pair.Id));
        // The one they are shown is theirs to set aside, and put back it is matched on everything again.
        var shown = Assert.Single(await QueueAsync());
        await Send(new DismissNameDuplicateCommand(shown.Id));
        await Send(new ReopenNameDuplicateCommand(shown.Id));
        Assert.Equal(shown.Id, Assert.Single(await QueueAsync()).Id);
        AsCustodian();
        Assert.Equal(2, (await QueueAsync()).Count);

        // Merged, the reason they were thought one person is the custodian's too.
        await Send(new MergeNamesCommand(person, byAlias, [], "Same person", pair.Id));
        Assert.NotEmpty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
        AsReader();
        Assert.Empty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
        // Also once the details are off the name.
        AsCustodian();
        await TakeOffAliasesAndDatesOfBirthAsync(person);
        Assert.NotEmpty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
        AsReader();
        Assert.Empty(Assert.Single(await Send(new GetNameMergesQuery(person))).Evidence);
    }

    private async Task TakeOffAliasesAndDatesOfBirthAsync(Guid nameId)
    {
        await using var db = CreateDb();
        var name = await db.Names.Include(n => n.Aliases).Include(n => n.AdditionalDatesOfBirth).SingleAsync(n => n.Id == nameId);
        foreach (var item in name.Aliases.Cast<NameProfileItem>().Concat(name.AdditionalDatesOfBirth).Where(i => i.RemovedAtUtc is null))
            await Send(new RemoveNameProfileItemCommand(nameId, item.Kind, item.Id));
    }

    /// <summary>The queue has the pair until the next scan takes it off, and then among the closed ones: neither may tell what the detail was.</summary>
    [Fact]
    public async Task A_pair_that_only_a_sealed_arrest_made_stays_the_custodians_when_the_detail_is_taken_off_the_name()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(person);
        await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", "DEX", null, InvolvementOwnerTypes.Arrest, arrest.Id));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, YearsAgo(38), InvolvementOwnerTypes.Arrest, arrest.Id));
        var byAlias = await CreateNameAsync("QUILLFEATHER", "DEX", YearsAgo(38));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        await RunNameDuplicateScanAsync();
        var numbers = (First: await NumberOfNameAsync(person), Second: await NumberOfNameAsync(byAlias));
        async Task<int> PairsAsync(string status) => (await Send(new GetNameDuplicateCandidatesQuery(status))).TotalCount;
        async Task NothingToldAsync()
        {
            AsReader();
            foreach (var status in new[] { NameDuplicateStatuses.Open, NameDuplicateStatuses.Closed })
                Assert.Equal((status, 0), (status, await PairsAsync(status)));
            var seen = (await Send(new GetNameMergePreviewQuery(numbers.First, numbers.Second)))!;
            Assert.Null(seen.DuplicateCandidateId);
            Assert.Empty(seen.Evidence);
        }
        await NothingToldAsync();

        AsCustodian();
        var pair = Assert.Single((await Send(new GetNameDuplicateCandidatesQuery())).Items);
        await TakeOffAliasesAndDatesOfBirthAsync(person);
        await NothingToldAsync();
        Assert.Equal("duplicate.not-found", (await Assert.ThrowsAsync<DomainException>(() => Send(new DismissNameDuplicateCommand(pair.Id)))).Code);

        // Nor does the scan that takes the pair off tell whoever pressed the button.
        Assert.Equal(0, (await Send(new ScanNameDuplicatesCommand(FullScan: true))).PairsClosed);
        await NothingToldAsync();
        AsCustodian();
        Assert.Equal(1, await PairsAsync(NameDuplicateStatuses.Closed));
    }

    /// <summary>What only the custodian is shown of a merge: how much moved. Whoever made it still finds the pair among the merged ones.</summary>
    [Fact]
    public async Task A_merge_is_told_of_by_what_its_reviewer_sees()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var again = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(again);
        await Send(new SaveNameAliasCommand(again, null, null, "QUILLFEATHER", "DEX", null, InvolvementOwnerTypes.Arrest, arrest.Id));
        await Send(new SaveNameEmailCommand(again, null, "dex@example.test", InvolvementOwnerTypes.Arrest, arrest.Id));
        await Send(new SaveNameAliasCommand(again, null, null, "MARLOWE", "DEXTER", null));
        await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, again, "open.png", "image/png", Png));
        var booking = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrest.Id, "booking.png", "image/png", Png, MakePrimary: true));
        await using (var db = CreateDb())
        {
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, booking, MugshotOwnerTypes.Name, again, UserA, isPrimary: false, 1));
            await db.SaveChangesAsync();
        }
        var numbers = (First: await NumberOfNameAsync(person), Second: await NumberOfNameAsync(again));
        async Task<(int Details, int Photos)> CountedAsync()
        {
            var side = (await Send(new GetNameMergePreviewQuery(numbers.First, numbers.Second)))!.Second;
            return (side.DetailRows, side.Photos);
        }
        async Task<List<NameDuplicateCandidateDto>> MergedAsync() => [.. (await Send(new GetNameDuplicateCandidatesQuery(NameDuplicateStatuses.Merged))).Items];

        AsReader();
        Assert.Equal((3, 2), await CountedAsync());
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        Assert.Equal((1, 1), await CountedAsync());
        AsCustodian();
        Assert.Equal((3, 2), await CountedAsync());

        // The result says what the preview said, of the merge and of its undoing.
        AsReader();
        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        var merge = await Send(new MergeNamesCommand(person, again, [], "Same person"));
        Assert.Equal((1, 1), (merge.DetailRowsMoved, merge.PhotosMoved));
        var links = merge.ReportLinksMoved;

        // The pair is told by the two records as the reviewer sees them, and the detail that also spoke for it is the custodian's.
        var seen = Assert.Single(await MergedAsync());
        AsCustodian();
        Assert.Equal(seen.Id, Assert.Single(await MergedAsync()).Id);

        AsReader();
        var undone = await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Equal((links + 2, 0), (undone.ItemsMovedBack, undone.ItemsKept));
        AsCustodian();
        Assert.Equal((3, 2), await CountedAsync());
    }

    /// <summary>A merge made while the arrest was open gives the photograph back. No list shows it, until the seal is lifted.</summary>
    [Fact]
    public async Task Undoing_a_merge_does_not_show_a_photograph_sealed_since()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var again = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(again);
        await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, person, "open.png", "image/png", Png, MakePrimary: true));
        var booking = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrest.Id, "booking.png", "image/png", Png, MakePrimary: true));
        await using (var db = CreateDb())
        {
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, booking, MugshotOwnerTypes.Name, again, UserA, isPrimary: false, 1));
            await db.SaveChangesAsync();
        }
        await Send(new SetPrimaryMugshotCommand(booking, MugshotOwnerTypes.Name, again));
        var merge = await Send(new MergeNamesCommand(person, again, [], "Same person"));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));

        async Task<string?> ShownAsync() => (await Send(new GetNamesPageQuery(PageSize: 100))).Items.Single(n => n.Id == again).PrimaryMugshotUrl;
        Assert.Null(await ShownAsync());
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id, sealedNow: false);
        Assert.Contains(booking.ToString("N"), (await ShownAsync())!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An id noted before the seal changes nothing: it is answered as one that is on no name.</summary>
    [Fact]
    public async Task A_row_of_detail_a_sealed_arrest_told_of_cannot_be_changed_by_its_id()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(person);
        const string from = InvolvementOwnerTypes.Arrest;
        var place = await CreateLocationAsync("Sealed St");
        var stateId = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var shop = await OrganizationAsync("Northside Pawn");
        Dictionary<string, (Guid Name, Guid Id, Func<Guid, IBaseRequest> Save)> rows = new()
        {
            [NameProfileItemKinds.Alias] = (person,
                await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", "DEX", null, from, arrest.Id)),
                id => new SaveNameAliasCommand(person, id, null, "QUILL", "DEX", null)),
            [NameProfileItemKinds.AdditionalDateOfBirth] = (person,
                await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, YearsAgo(38), from, arrest.Id)),
                id => new SaveNameAdditionalDateOfBirthCommand(person, id, YearsAgo(37))),
            [NameProfileItemKinds.Identifier] = (person,
                await Send(new SaveNameIdentifierCommand(person, null, stateId, "TX04427193", "TX", from, arrest.Id)),
                id => new SaveNameIdentifierCommand(person, id, stateId, "TX04427194", "TX")),
            [NameProfileItemKinds.ScarMarkTattoo] = (person,
                await Send(new SaveNameScarMarkTattooCommand(person, null, null, null, "Anchor, left forearm", from, arrest.Id)),
                id => new SaveNameScarMarkTattooCommand(person, id, null, null, "Anchor")),
            [NameProfileItemKinds.Address] = (person,
                await Send(new SaveNameAddressCommand(person, null, place, null, null, null, from, arrest.Id)),
                id => new SaveNameAddressCommand(person, id, place, null, YearsAgo(2), null)),
            [NameProfileItemKinds.Email] = (person,
                await Send(new SaveNameEmailCommand(person, null, "dex@example.test", from, arrest.Id)),
                id => new SaveNameEmailCommand(person, id, "dexter@example.test")),
            [NameProfileItemKinds.Employer] = (person,
                await Send(new SaveNameEmployerCommand(person, null, "Example Freight", null, "Driver", null, null, from, arrest.Id)),
                id => new SaveNameEmployerCommand(person, id, "Example Freight", null, "Clerk", null, null)),
            [NameProfileItemKinds.OrganizationContact] = (shop,
                await Send(new SaveNameOrganizationContactCommand(shop, null, person, OrganizationContactRoles.KeyHolder, null, null, null, from, arrest.Id)),
                id => new SaveNameOrganizationContactCommand(shop, id, person, OrganizationContactRoles.KeyHolder, null, null, "555-0142")),
        };
        Assert.Equal(NameProfileItemKinds.All.Order(), rows.Keys.Order());
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        async Task<string> RefusedAsync(IBaseRequest request)
        {
            var refused = await Record.ExceptionAsync(() => SendAnyAsync(request));
            Assert.NotNull(refused);
            return $"{refused.GetType().Name}: {refused.Message}";
        }
        foreach (var become in new Action[] { AsReader, AsAnotherAgencysCustodian })
            foreach (var (kind, row) in rows)
            {
                become();
                var none = Guid.NewGuid();
                Assert.Equal(await RefusedAsync(row.Save(none)), await RefusedAsync(row.Save(row.Id)));
                Assert.Equal(await RefusedAsync(new RemoveNameProfileItemCommand(row.Name, kind, none)),
                    await RefusedAsync(new RemoveNameProfileItemCommand(row.Name, kind, row.Id)));
            }
        AsReader();
        Assert.Equal(await RefusedAsync(new ReviewOrganizationContactCommand(shop, Guid.NewGuid())),
            await RefusedAsync(new ReviewOrganizationContactCommand(shop, rows[NameProfileItemKinds.OrganizationContact].Id)));

        AsCustodian();
        foreach (var (kind, row) in rows)
        {
            await SendAnyAsync(row.Save(row.Id));
            await Send(new RemoveNameProfileItemCommand(row.Name, kind, row.Id));
        }
    }

    private Task SendAnyAsync(IBaseRequest request) => request switch
    {
        IRequest<Guid> save => Send(save),
        IRequest remove => Send(remove),
        _ => throw new ArgumentOutOfRangeException(nameof(request)),
    };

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
