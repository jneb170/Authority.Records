using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.History;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The past values of two names that are merged, and of the two again once that is undone (roadmap 1.29, D13): what the merge took keeps the date and the
/// reports it had, every fact that holds it names the merge, and the undoing marks them all and shows the newest value that is open.
/// </summary>
public sealed class IndexFactMergeTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1988, 4, 12);
    private const string Own = "512-555-0100", Theirs = "512-555-0199";

    private async Task<List<IndexFact>> FactsAsync(string field = "primary-phone", Guid? of = null)
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().Where(f => f.Field == field && (of == null || f.SubjectId == of))
            .OrderBy(f => f.RecordedAtUtc).ThenByDescending(f => f.Kind == IndexFactKinds.First).ToListAsync();
    }

    private async Task<(string? Number, string? Extension)> PhoneAsync(Guid nameId)
    {
        await using var db = CreateDb();
        var name = await db.Names.AsNoTracking().SingleAsync(n => n.Id == nameId);
        return (name.PrimaryPhone, name.PrimaryPhoneExtension);
    }

    private async Task SetAsync(Guid nameId, params (string Property, object? Value)[] values)
    {
        await using var db = CreateDb();
        var name = db.Entry(await db.Names.SingleAsync(n => n.Id == nameId));
        foreach (var (property, value) in values)
            name.Property(property).CurrentValue = value;
        await db.SaveChangesAsync();
    }

    /// <summary>As if the record had been made on that day, at noon in every zone of the country.</summary>
    private async Task MadeOnAsync(Guid nameId, DateOnly day)
    {
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, day.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc)));
    }

    private async Task<Guid> MergeAsync(Guid survivor, Guid retired, params string[] fields) =>
        (await Send(new MergeNamesCommand(survivor, retired, fields, "Same person: fingerprints match"))).MergeId;

    private Task UndoAsync(Guid mergeId) => Send(new UnmergeNameCommand(mergeId, "Different people after all"));

    private static string Phone(string? number, string? extension = null) =>
        IndexFactCatalog.Find(MasterIndexTypes.Name, "primary-phone")!.ValueOf(p => p == nameof(Name.PrimaryPhone) ? number : extension).Value!;

    [Fact]
    public async Task What_a_merge_takes_has_the_date_it_had_and_what_an_undone_one_gives_back_has_its_own()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs, ssn: "234-56-7891");
        var (made, theirs) = (new DateOnly(2021, 3, 4), new DateOnly(2016, 5, 9));
        await MadeOnAsync(survivor, made);
        await MadeOnAsync(retired, theirs);

        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone, NameMergeFields.SocialSecurityNumber);

        var taken = (await FactsAsync())[^1];
        Assert.Equal((IndexFactKinds.Merged, (DateOnly?)theirs, (DateOnly?)theirs, IndexFactDateBases.Recorded), (taken.Kind, taken.EarliestOn, taken.LatestOn, taken.DateBasis));
        Assert.Equal((DateOnly?)theirs, Assert.Single(await FactsAsync("ssn")).EarliestOn);
        // It was recorded here, and shown, on the day of the merge.
        Assert.Equal((DateTime.UtcNow, (DateTime?)taken.RecordedAtUtc), (taken.RecordedAtUtc, taken.ShownFromUtc), (x, y) => (x.Item1 - y.Item1).Duration() < TimeSpan.FromMinutes(5) && x.Item2 == y.Item2);

        await UndoAsync(merge);

        var facts = await FactsAsync();
        Assert.Equal([(IndexFactKinds.First, false), (IndexFactKinds.Merged, true), (IndexFactKinds.Unmerged, false)], facts.Select(f => (f.Kind, f.UndoneAtUtc is not null)));
        Assert.Equal((Phone(Own), (DateOnly?)made), (facts[^1].Value, facts[^1].EarliestOn));
        // Nothing was there before: that it was taken off again is of today, and the number is not hers.
        Assert.Equal([(IndexFactKinds.Merged, true), (IndexFactKinds.Emptied, false)], (await FactsAsync("ssn")).Select(f => (f.Kind, f.UndoneAtUtc is not null)));
        Assert.All(await FactsAsync(), f => Assert.Equal(survivor, f.SubjectId));
    }

    [Fact]
    public async Task What_the_retired_record_was_changed_to_keeps_the_day_of_that_change()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: "512-555-0123");
        await MadeOnAsync(retired, new DateOnly(2016, 5, 9));
        await SetAsync(retired, (nameof(Name.PrimaryPhone), Theirs));
        var changed = (await FactsAsync(of: retired))[^1];

        await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);

        Assert.Equal(changed.EarliestOn, (await FactsAsync(of: survivor))[^1].EarliestOn);
        Assert.Equal(2, (await FactsAsync(of: retired)).Count); // a merge moves no fact
    }

    [Fact]
    public async Task An_edit_beside_a_merged_part_names_the_merge_and_is_undone_with_it()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);

        await SetAsync(survivor, (nameof(Name.PrimaryPhoneExtension), "7"));
        var edit = (await FactsAsync())[^1];
        Assert.Equal((IndexFactKinds.Changed, IndexFactOrigins.Edit, (Guid?)merge, Phone(Theirs, "7")), (edit.Kind, edit.Origin, edit.MergeId, edit.Value));

        await UndoAsync(merge);

        Assert.Equal((Own, "7"), await PhoneAsync(survivor));
        var facts = await FactsAsync();
        Assert.Equal([false, true, true, false], facts.Select(f => f.UndoneAtUtc is not null));
        Assert.Equal((IndexFactKinds.Unmerged, Phone(Own, "7"), edit.EarliestOn), (facts[^1].Kind, facts[^1].Value, facts[^1].EarliestOn));
    }

    /// <summary>Only the part that the merge gave is the merge's: a number typed since has nothing of it, though the extension beside it was there all along.</summary>
    [Fact]
    public async Task An_edit_that_holds_nothing_of_the_merge_does_not_name_it_and_stays()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        await SetAsync(survivor, (nameof(Name.PrimaryPhoneExtension), "3"));
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        Assert.Equal(Phone(Theirs, "3"), (await FactsAsync())[^1].Value);

        await SetAsync(survivor, (nameof(Name.PrimaryPhone), "512-555-0147"));
        await UndoAsync(merge);

        Assert.Equal(("512-555-0147", "3"), await PhoneAsync(survivor));
        var last = (await FactsAsync())[^1];
        Assert.Equal((Phone("512-555-0147", "3"), (Guid?)null, (DateTime?)null), (last.Value, last.MergeId, last.UndoneAtUtc));
    }

    [Fact]
    public async Task An_undone_merge_does_not_put_back_a_value_that_was_closed_since()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own, ssn: "234-56-7891");
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs, ssn: "345-67-8912");
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone, NameMergeFields.SocialSecurityNumber);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IndexFacts.Where(f => f.Field == "ssn" && f.Kind == IndexFactKinds.First)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.ClosedByOrderLineId, Guid.NewGuid())));

        await UndoAsync(merge);

        await using var check = CreateDb();
        var name = await check.Names.AsNoTracking().SingleAsync(n => n.Id == survivor);
        Assert.Equal((Own, (string?)null), (name.PrimaryPhone, name.SocialSecurityNumber));
        Assert.Equal(IndexFactKinds.Emptied, (await FactsAsync("ssn"))[^1].Kind);
    }

    /// <summary>Whoever undoes it, and whichever agency's report it is: a record shows nobody what a sealed report gave it.</summary>
    [Fact]
    public async Task An_undone_merge_does_not_put_back_a_value_whose_report_was_sealed_since()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own, ssn: "234-56-7891");
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs, ssn: "345-67-8912");
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone, NameMergeFields.SocialSecurityNumber);
        var (report, other) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = CreateDb())
        {
            Assert.Equal(1, await db.IndexFacts.Where(f => f.Field == "ssn" && f.Kind == IndexFactKinds.First).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Arrest).SetProperty(f => f.SourceOwnerId, report)));
            Assert.Equal(1, await db.IndexFacts.Where(f => f.Field == "primary-phone" && f.Kind == IndexFactKinds.First).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Arrest).SetProperty(f => f.SourceOwnerId, other)));
            db.AddRange(
                RestrictedRecord.NameStillClosed(report, JurisdictionId, Guid.NewGuid(), RecordRestrictions.Sealed, DateTime.UtcNow),
                RestrictedRecord.NameStillClosed(other, JurisdictionId, Guid.NewGuid(), RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        await UndoAsync(merge);

        await using var check = CreateDb();
        var name = await check.Names.AsNoTracking().SingleAsync(n => n.Id == survivor);
        Assert.Equal((Own, (string?)null), (name.PrimaryPhone, name.SocialSecurityNumber));
    }

    [Fact]
    public async Task A_value_that_came_through_two_merges_names_the_record_it_was_first_on()
    {
        var first = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        var second = await CreateNameAsync("Carter", "Marc", Dob);
        var last = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        await MadeOnAsync(first, new DateOnly(2016, 5, 9));
        var (one, two) = (await MergeAsync(second, first, NameMergeFields.PrimaryPhone), await MergeAsync(last, second, NameMergeFields.PrimaryPhone));

        var fact = (await FactsAsync(of: last))[^1];
        Assert.Equal(((Guid?)two, (Guid?)first, (DateOnly?)new DateOnly(2016, 5, 9)), (fact.MergeId, fact.RefersToNameId, fact.EarliestOn));
        // One merge says by itself whose it was.
        Assert.Equal(((Guid?)one, (Guid?)null), (await FactsAsync(of: second)).Select(f => (f.MergeId, f.RefersToNameId)).Single());

        await UndoAsync(two);
        Assert.Equal((Own, (string?)null), await PhoneAsync(last));
        await UndoAsync(one);
        Assert.Null((await PhoneAsync(second)).Number);
        Assert.All((await FactsAsync()).Where(f => f.Value?.Contains(Theirs, StringComparison.Ordinal) == true), f => Assert.NotNull(f.UndoneAtUtc));
    }

    /// <summary>Two records gave a part each. Undone in either order, each takes its own part back and leaves the other's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_merges_that_gave_a_part_each_are_undone_apart(bool numberFirst)
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        await SetAsync(survivor, (nameof(Name.PrimaryPhoneExtension), "3"));
        var (a, b) = (await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs), await CreateNameAsync("Carter", "Mark", Dob, phone: "512-555-0155"));
        await SetAsync(b, (nameof(Name.PrimaryPhoneExtension), "88"));
        var (number, extension) = (await MergeAsync(survivor, a, NameMergeFields.PrimaryPhone), await MergeAsync(survivor, b, NameMergeFields.PrimaryPhoneExtension));
        var both = (await FactsAsync(of: survivor))[^1];
        Assert.Equal((Phone(Theirs, "88"), (Guid?)extension, (Guid?)a), (both.Value, both.MergeId, both.RefersToNameId));

        await UndoAsync(numberFirst ? number : extension);

        Assert.Equal(numberFirst ? (Own, "88") : (Theirs, "3"), await PhoneAsync(survivor));
        var between = (await FactsAsync(of: survivor))[^1];
        Assert.Equal((IndexFactKinds.Unmerged, (Guid?)(numberFirst ? b : a)), (between.Kind, between.RefersToNameId));

        await UndoAsync(numberFirst ? extension : number);

        Assert.Equal((Own, "3"), await PhoneAsync(survivor));
        var open = (await FactsAsync(of: survivor)).Where(f => f.UndoneAtUtc is null).ToList();
        Assert.All(open, f => Assert.DoesNotContain(Theirs, f.Value, StringComparison.Ordinal));
        Assert.All(open, f => Assert.DoesNotContain("88", f.Value, StringComparison.Ordinal));
        Assert.Equal(Phone(Own, "3"), open[^1].Value);
    }

    [Fact]
    public async Task Merged_undone_and_merged_again_each_time_says_its_own_merge()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        var one = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        await UndoAsync(one);

        var two = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);

        var facts = await FactsAsync();
        Assert.Equal([null, one, one, two], facts.Select(f => f.MergeId));
        Assert.Equal([false, true, false, false], facts.Select(f => f.UndoneAtUtc is not null));
        await UndoAsync(two);
        Assert.Equal((Own, (string?)null), await PhoneAsync(survivor));
    }

    /// <summary>The store began after the merge, so only the merge knows what it gave, and what was there before it.</summary>
    [Fact]
    public async Task A_merge_older_than_the_store_is_named_by_what_repeats_it_and_is_undone_as_it_was_noted_down()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        await using (var db = CreateDb())
            await db.IndexFacts.ExecuteDeleteAsync();
        await PlantAsync("IndexFactState", ("Id", IndexFactState.OnlyId), ("BeganAtUtc", DateTime.UtcNow));

        await SetAsync(survivor, (nameof(Name.PrimaryPhoneExtension), "7"));
        Assert.Equal([(IndexFactKinds.First, (Guid?)merge), (IndexFactKinds.Changed, merge)], (await FactsAsync()).Select(f => (f.Kind, f.MergeId)));

        await UndoAsync(merge);

        Assert.Equal((Own, "7"), await PhoneAsync(survivor));
        Assert.Equal([true, true, false], (await FactsAsync()).Select(f => f.UndoneAtUtc is not null));
    }

    [Fact]
    public async Task A_merge_older_than_the_store_leaves_no_open_value_of_the_other_record_when_it_is_undone()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var merge = await MergeAsync(survivor, await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs), NameMergeFields.PrimaryPhone);
        await using (var db = CreateDb())
            await db.IndexFacts.ExecuteDeleteAsync();
        await PlantAsync("IndexFactState", ("Id", IndexFactState.OnlyId), ("BeganAtUtc", DateTime.UtcNow));

        await UndoAsync(merge);

        var facts = await FactsAsync();
        Assert.Equal([(IndexFactKinds.First, (Guid?)merge, true), (IndexFactKinds.Unmerged, merge, false)], facts.Select(f => (f.Kind, f.MergeId, f.UndoneAtUtc is not null)));
        Assert.Equal(((DateOnly?)null, Phone(Own)), (facts[1].EarliestOn, facts[1].Value)); // it said so on the first day of the store or before
    }

    /// <summary>The database refuses the save that undoes the merge, and takes it the second time.</summary>
    [Fact]
    public async Task An_undoing_that_fails_and_is_tried_again_marks_and_writes_once()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs);
        var mergeId = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        var taken = await CreateLocationAsync();
        await using (var db = CreateDb())
        {
            var names = await db.Names.WithAllDetail().Where(n => n.Id == survivor || n.Id == retired).ToDictionaryAsync(n => n.Id);
            var merge = await db.NameMerges.Include(m => m.Entries).SingleAsync(m => m.Id == mergeId);
            names[survivor].Unmerge(names[retired], merge, "Different people after all", new AgencyCalendar(DateTime.UtcNow, TimeZoneInfo.Utc),
                new UserModificationContext(UserA), TimeSpan.FromMinutes(15));
            var twin = new LocationFactory().Create(JurisdictionId, "Elm St", "Plano", streetNumber: "100");
            db.Entry(twin).Property(l => l.Id).CurrentValue = taken;
            db.Add(twin);
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(2, (await FactsAsync()).Count(f => f.UndoneAtUtc is null));

            db.Entry(twin).State = EntityState.Detached;
            foreach (var left in db.ChangeTracker.Entries<UserRecordChange>().ToList())
                left.State = EntityState.Detached;
            await db.SaveChangesAsync();
        }

        Assert.Equal([(IndexFactKinds.First, false), (IndexFactKinds.Merged, true), (IndexFactKinds.Unmerged, false)],
            (await FactsAsync()).Select(f => (f.Kind, f.UndoneAtUtc is not null)));
    }

    [Fact]
    public async Task A_contact_kept_once_names_both_reports_and_gets_its_own_dates_back()
    {
        var (shop, twin) = (await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business), await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business));
        var keeper = await CreateNameAsync("Carter", "Marcus", Dob);
        var (mine, theirs) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        await Send(new SaveNameOrganizationContactCommand(
            shop, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2024, 1, 5), null, Own, InvolvementOwnerTypes.Incident, mine));
        await Send(new SaveNameOrganizationContactCommand(
            twin, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2019, 6, 1), null, null, InvolvementOwnerTypes.Incident, theirs));

        var merge = await MergeAsync(shop, twin);

        var facts = await FactsAsync("contact");
        Assert.Equal([(IndexFactKinds.First, (Guid?)mine, (Guid?)null), (IndexFactKinds.Merged, mine, theirs)], facts.Select(f => (f.Kind, f.SourceOwnerId, f.AlsoSourceOwnerId)));
        Assert.Contains("2019-06-01", facts[1].Value, StringComparison.Ordinal);

        await UndoAsync(merge);

        facts = await FactsAsync("contact");
        Assert.Equal([false, true, false], facts.Select(f => f.UndoneAtUtc is not null));
        Assert.Equal((facts[0].Value, (Guid?)mine, (Guid?)null), (facts[2].Value, facts[2].SourceOwnerId, facts[2].AlsoSourceOwnerId));
    }

    /// <summary>An agency whose day is the one before typed over what a merge brought: theirs is the newer, and the value from before the second merge.</summary>
    [Fact]
    public async Task What_was_typed_after_a_merge_is_newer_than_it_wherever_the_two_were_made()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati"));
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: Own);
        await MadeOnAsync(survivor, new DateOnly(2021, 3, 4));
        var (a, b) = (await CreateNameAsync("Karter", "Marcus", Dob, phone: Theirs), await CreateNameAsync("Carter", "Mark", Dob, phone: "512-555-0155"));
        await MadeOnAsync(a, new DateOnly(2016, 5, 9));
        await MergeAsync(survivor, a, NameMergeFields.PrimaryPhone);

        ActAs(UserB, AgencyB);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Pago_Pago"));
        await SetAsync(survivor, (nameof(Name.PrimaryPhone), "512-555-0147"));
        var merge = await MergeAsync(survivor, b, NameMergeFields.PrimaryPhone);

        await UndoAsync(merge);

        Assert.Equal("512-555-0147", (await PhoneAsync(survivor)).Number);
    }
}
