using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The people on field contacts when their name records are merged, unmerged and relinked (roadmap 1.17, D23): the line moves
/// and what was recorded of the person stays, in every agency and on contacts the reviewer cannot see, and whether the contact
/// is Juvenile is worked out again each time.
/// </summary>
public sealed class FieldContactNameMergeFlowTests : FieldContactHarness
{
    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    private async Task<Guid> PersonLineAsync(Guid contactId, Guid nameId) =>
        (await PersonsAsync(contactId)).Single(p => p.NameId == nameId).Id;

    private Task<MergeNamesResult> MergeAsync(Guid survivor, Guid retired)
    {
        As(Supervisor);
        return Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
    }

    [Fact]
    public async Task A_merge_moves_the_person_an_unmerge_moves_them_back_and_what_was_recorded_stays()
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        var contact = await CreateAsync(Named(retired), Described());
        var (line, version) = (await PersonLineAsync(contact.Id, retired), contact.Version);

        var merged = await MergeAsync(survivor, retired);
        var moved = (await PersonsAsync(contact.Id));
        Assert.Equal((line, survivor, "Retired"), (moved[0].Id, moved[0].NameId!.Value, moved[0].Snapshot!.FirstName));
        Assert.Null(moved[1].NameId);
        Assert.NotEqual(version, (await StoredAsync(contact.Id)).ContentVersion);
        // The reviewer's counts say nothing of a contact, which may not be theirs to see.
        Assert.Equal((0, 0, 0), (merged.ReportLinksMoved, merged.InvolvementsLeft, merged.ContactsLeft));

        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Equal((line, retired), ((await PersonsAsync(contact.Id))[0].Id, (await PersonsAsync(contact.Id))[0].NameId!.Value));

        var rows = (await ChangeRowsAsync(contact.Id)).Where(r => r.EventType.Contains("Person")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Contains(merged.MergeId.ToString(), r.Payload);
            foreach (var told in new[] { retired.ToString(), survivor.ToString(), "Retired", "Survivor" })
                Assert.DoesNotContain(told, AuditLogValues.WithoutValues(r.Payload) + r.Message);
        });
    }

    [Fact]
    public async Task A_person_of_unknown_age_merged_into_a_childs_name_makes_the_contact_juvenile_and_an_unmerge_opens_it_again()
    {
        var unknown = await CreateNameAsync("Young", "Sam");
        var child = await CreateNameAsync("Young", "Samuel", dob: YearsAgo(15));
        var contact = await CreateAsync(Named(unknown) with { EstimatedAgeLow = null });
        Assert.Equal(RecordRestrictions.None, await FlagsAsync(contact.Id));

        var merged = await MergeAsync(child, unknown);
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
        As(Colleague);
        Assert.Null(await Send(new Modules.Records.Application.FieldContacts.Queries.GetFieldContactLockQuery(contact.Id)));

        As(Supervisor);
        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Equal(RecordRestrictions.None, await FlagsAsync(contact.Id));
    }

    [Fact]
    public async Task Contacts_the_reviewer_cannot_see_move_too_and_one_that_names_both_is_left()
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        var both = await CreateAsync(Named(retired), Named(survivor));
        var deleted = await CreateAsync(Named(retired));
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(deleted.Id, "Entered twice"));
        var theirs = await OtherAgencysAsync(retired);

        var merged = await MergeAsync(survivor, retired);
        Assert.Equal(survivor, (await PersonsAsync(deleted.Id))[0].NameId);
        Assert.Equal(survivor, (await PersonsAsync(theirs))[0].NameId);
        Assert.Equal([retired, survivor], (await PersonsAsync(both.Id)).Select(p => p.NameId!.Value));
        // Moving a person on a contact they could not see gives the reviewer no sight of it.
        await using (var db = CreateDb())
            Assert.False(await db.RecordAccessGrants.IgnoreQueryFilters().AnyAsync(g => g.RecordId == theirs && g.UserId == Supervisor));

        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Equal(retired, (await PersonsAsync(deleted.Id))[0].NameId);
        Assert.Equal(retired, (await PersonsAsync(theirs))[0].NameId);
        Assert.Equal([retired, survivor], (await PersonsAsync(both.Id)).Select(p => p.NameId!.Value));
    }

    private async Task<Guid> OtherAgencysAsync(Guid nameId)
    {
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Admin);
        var reason = (await Send(new Modules.Records.Application.FieldContacts.Queries.GetFieldContactOptionsQuery())).Reasons[0].Id;
        return (await CreateAsync(await EntryAsync(persons: Named(nameId)) with { ReasonId = reason })).Id;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_contact_another_user_has_open_stops_the_merge_and_is_not_named(bool namesBoth)
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        var contact = namesBoth ? await CreateAsync(Named(retired), Named(survivor)) : await CreateAsync(Named(retired));
        await Send(new AcquireFieldContactLockCommand(contact.Id));

        var refused = await Assert.ThrowsAsync<DomainException>(() => MergeAsync(survivor, retired));
        foreach (var told in new[] { "contact", contact.RecordNumber.ToString(), "Oscar", "Officer" })
            Assert.DoesNotContain(told, refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(retired, (await PersonsAsync(contact.Id)).Select(p => p.NameId!.Value));

        As(Officer);
        await Send(new ReleaseFieldContactLockCommand(contact.Id));
        var merged = await MergeAsync(survivor, retired);

        // Nor is it undone over someone's open contact.
        As(Officer);
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        As(Supervisor);
        if (namesBoth)
            await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person")); // nothing of it had moved
        else
            await Assert.ThrowsAsync<DomainException>(() => Send(new UnmergeNameCommand(merged.MergeId, "Not the same person")));
    }

    [Fact]
    public async Task An_unmerge_leaves_a_line_that_was_corrected_since()
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        var other = await CreateNameAsync("Other", "Person");
        var corrected = await CreateAsync(Named(retired));
        var removed = await CreateAsync(Named(retired), Described());
        var merged = await MergeAsync(survivor, retired);

        As(Officer);
        await SaveAsync(corrected.Id, await AsItIsAsync(corrected.Id) with { Persons = [Named(other)] });
        var entry = await AsItIsAsync(removed.Id);
        await SaveAsync(removed.Id, entry with { Persons = [entry.Persons[1]] });

        As(Supervisor);
        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Equal(other, Assert.Single((await PersonsAsync(corrected.Id))).NameId);
        Assert.Null(Assert.Single((await PersonsAsync(removed.Id))).NameId);
    }

    [Fact]
    public async Task A_name_merged_since_it_was_picked_is_put_on_the_contact_as_its_survivor()
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        await MergeAsync(survivor, retired);
        As(Officer);

        var contact = await CreateAsync(Named(retired));
        Assert.Equal(survivor, Assert.Single((await PersonsAsync(contact.Id))).NameId);
        // Picked beside the record it became, it is the same person twice.
        await RefusedAsync("field-contact.invalid", () => CreateAsync(Named(retired), Named(survivor)));
        await RefusedAsync("field-contact.invalid",
            async () => await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Persons = [(await AsItIsAsync(contact.Id)).Persons[0], Named(retired)] }));
    }

    [Fact]
    public async Task A_reviewer_relinks_a_person_linked_to_the_wrong_record()
    {
        var (wrong, right) = (await CreateNameAsync("Sample", "Wrong"), await CreateNameAsync("Sample", "Right"));
        var there = await CreateNameAsync("Sample", "There");
        var business = await CreateNameAsync("Corner Store", null, nameType: NameTypes.Business);
        var contact = await CreateAsync(Named(wrong), Named(there));
        var line = await PersonLineAsync(contact.Id, wrong);
        Task<RelinkNameRecordResult> RelinkAsync(Guid to) =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.FieldContactPerson, line, wrong, to, "Wrong person linked"));

        // It takes the merge permission and the contact's own.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RelinkAsync(right));
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Supervisor).Except([Permissions.FieldContactWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RelinkAsync(right));
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Supervisor).Except([Permissions.FieldContactRead])));
        await Assert.ThrowsAnyAsync<Exception>(() => RelinkAsync(right));

        As(Supervisor);
        await RefusedAsync("name.link.target", () => RelinkAsync(business));
        await RefusedAsync("name.link.duplicate", () => RelinkAsync(there));
        As(Officer);
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        As(Supervisor);
        await RefusedAsync("record.locked", () => RelinkAsync(right));
        As(Officer);
        await Send(new ReleaseFieldContactLockCommand(contact.Id));

        As(Supervisor);
        await RelinkAsync(right);
        var moved = (await PersonsAsync(contact.Id)).Single(p => p.Id == line);
        Assert.Equal((right, "Wrong"), (moved.NameId!.Value, moved.Snapshot!.FirstName));
        var row = Assert.Single(await ChangeRowsAsync(contact.Id), r => r.EventType.Contains("Person"));
        Assert.Contains("Wrong person linked", row.Payload);
        Assert.DoesNotContain(right.ToString(), AuditLogValues.WithoutValues(row.Payload));
        // The record they were linked to and the one they are linked to now are among its values, for who may open the contact.
        Assert.Contains($"\"Field\":\"NameId\",\"Old\":\"{wrong}\",\"New\":\"{right}\"", row.Payload);
        // Asked again, the person is no longer who the reviewer thought.
        await Assert.ThrowsAnyAsync<Exception>(() => RelinkAsync(there));
    }

    [Fact]
    public async Task A_relink_to_a_child_makes_the_contact_juvenile_and_one_the_reviewer_cannot_see_is_not_found()
    {
        var (adult, child) = (await CreateNameAsync("Sample", "Adult", dob: YearsAgo(30)), await CreateNameAsync("Young", "Sam", dob: YearsAgo(15)));
        var contact = await CreateAsync(Named(adult));
        var line = await PersonLineAsync(contact.Id, adult);

        As(Supervisor);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.FieldContactPerson, line, adult, child, "Wrong person linked"));
        // The copy of the adult is what the officer recorded; the record it is linked to is a child's.
        var flags = await FlagsAsync(contact.Id);
        ActAs(SecondSupervisor, AgencyA);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Supervisor).Except([Permissions.RestrictedJuvenile])));
        var gone = await Assert.ThrowsAnyAsync<Exception>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.FieldContactPerson, Guid.NewGuid(), child, adult, "Back")));
        if (flags == RecordRestrictions.Juvenile)
            Assert.Equal(gone.Message, (await Assert.ThrowsAnyAsync<Exception>(() =>
                Send(new RelinkNameRecordCommand(NameLinkRecordTypes.FieldContactPerson, line, child, adult, "Back")))).Message);
        Assert.Equal(RecordRestrictions.Juvenile, flags);
    }
}
