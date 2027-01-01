using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What a court order does to the past values of name records (roadmap 1.29, D15): none outlives its record, its detail row or the report that gave it,
/// and carrying the order out writes none. That every pointer of the store is followed is in <see cref="CourtOrderExecutorWalkTests"/>.
/// </summary>
public sealed class CourtOrderIndexFactTests : CourtOrderPersonForgottenHarness
{
    private const string WasPhone = "806-555-0142", WasEmail = "quill@example.test";

    private async Task SetPhoneAsync(Guid nameId, string? phone)
    {
        await using var db = CreateDb();
        db.Entry(await db.Names.SingleAsync(n => n.Id == nameId)).Property(n => n.PrimaryPhone).CurrentValue = phone;
        await db.SaveChangesAsync();
    }

    private async Task<List<IndexFact>> FactsAsync()
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().OrderBy(f => f.RecordedAtUtc).ToListAsync();
    }

    [Fact]
    public async Task A_removed_person_leaves_no_past_value_whichever_agency_typed_over_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await SetPhoneAsync(r.NameId, WasPhone);
        // Another agency's correction of the shared record makes the value that it ended nothing of theirs.
        ActAs(UserB, AgencyB);
        await SetPhoneAsync(r.NameId, null);
        ActAs(UserA, AgencyA);
        Assert.Contains(await FactsAsync(), f => f.RecordedByAgencyId == AgencyB);
        // Their line of "My recent work" is theirs, and refuses the order before this store and after it alike (CheckOwnersAsync). It is not what is asked here.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Set<UserRecordChange>().IgnoreQueryFilters().Where(c => c.AgencyId == AgencyB).ExecuteDeleteAsync());

        await CarryOutAsync(await ConfirmedAsync(
            (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId)));

        Assert.Empty(await FactsAsync());
        Assert.Empty(await TracesAsync([WasPhone]));
    }

    [Fact]
    public async Task What_only_a_removed_report_gave_goes_with_it_from_a_detail_that_another_report_gave_since()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var witness = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        var later = await CreateIncidentAsync();
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameEmailCommand(witness, email, "odette@example.test", InvolvementOwnerTypes.Incident, later));
        Assert.Equal([(Guid?)r.ArrestId, later], (await FactsAsync()).Select(f => f.SourceOwnerId));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var left = Assert.Single(await FactsAsync());
        Assert.Equal(((Guid?)later, "odette@example.test", (Guid?)email), (left.SourceOwnerId, left.Value, left.ItemId));
        Assert.Empty(await TracesAsync([WasEmail]));
    }

    [Fact]
    public async Task A_detail_that_goes_with_its_report_takes_its_past_values_along_and_nothing_says_that_it_went()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var witness = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        await SetPhoneAsync(witness, WasPhone); // theirs to keep: no report gave it
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail));
        await Send(new SaveNameEmailCommand(witness, email, "other@example.test", InvolvementOwnerTypes.Arrest, r.ArrestId));
        Assert.Equal(3, (await FactsAsync()).Count);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal("primary-phone", Assert.Single(await FactsAsync()).Field);
        Assert.Empty(await TracesAsync([WasEmail, "other@example.test"]));
    }

    /// <summary>The detail names somebody else by now, and the record it is on is neither the person's nor on the order: only what the detail said before leads to them.</summary>
    [Fact]
    public async Task A_person_taken_out_of_a_report_is_not_left_in_what_a_contact_of_a_business_was_before()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        var (bakery, now) = (await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business), await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3)));
        var contact = await Send(new SaveNameOrganizationContactCommand(
            bakery, null, r.NameId, OrganizationContactRoles.KeyHolder, null, null, WasPhone, InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new SaveNameOrganizationContactCommand(
            bakery, contact, now, OrganizationContactRoles.KeyHolder, null, null, "806-555-0177", InvolvementOwnerTypes.Incident, await CreateIncidentAsync()));
        await DeliverOutboxAsync();
        Assert.Equal([(Guid?)r.NameId, now], (await FactsAsync()).Select(f => f.RefersToNameId));

        await CarryOutAsync(await TakingOutAsync(r.IncidentId, r.NameId, r.ArrestId));

        Assert.Equal(now, Assert.Single(await FactsAsync()).RefersToNameId);
        Assert.Empty(await TracesAsync([WasPhone]));
    }

    /// <summary>An order takes every update the agency proposed for the person, as none says which report it is from: what the history has from one goes along.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("12")] // typed beside the number that was proposed
    public async Task A_past_value_taken_from_a_proposal_goes_with_it_and_does_not_stop_the_order(string? extension)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await using (var db = CreateDb())
        {
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, r.NameId, AgencyA, UserA, [nameof(Name.PrimaryPhone)],
                new NameProposedValues { PrimaryPhone = WasPhone }, DateTime.UtcNow));
            await db.SaveChangesAsync();
            var name = await db.Names.SingleAsync(n => n.Id == r.NameId);
            db.Entry(name).Property(n => n.PrimaryPhone).CurrentValue = WasPhone;
            db.Entry(name).Property(n => n.PrimaryPhoneExtension).CurrentValue = extension;
            await NameProposalOrigins.SayAsync(db, name, CancellationToken.None);
            (await db.NameProposedUpdates.SingleAsync()).MarkApplied(UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
            db.Entry(name).Property(n => n.PrimaryPhone).CurrentValue = "806-555-0177";
            await db.SaveChangesAsync();
        }
        await DeliverOutboxAsync();
        Assert.Equal([IndexFactOrigins.Proposal, IndexFactOrigins.Edit], (await FactsAsync()).Select(f => f.Origin));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Contains("806-555-0177", Assert.Single(await FactsAsync()).Value, StringComparison.Ordinal);
        Assert.Empty(await TracesAsync([WasPhone]));
    }

    /// <summary>The same where the extension was typed another day: the later value repeats the number, and no proposal was waiting any more.</summary>
    [Fact]
    public async Task A_past_value_that_repeats_a_proposed_part_goes_with_the_proposal()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await using (var db = CreateDb())
        {
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, r.NameId, AgencyA, UserA, [nameof(Name.PrimaryPhone)],
                new NameProposedValues { PrimaryPhone = WasPhone }, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await SetPhoneAsync(r.NameId, WasPhone);
        await using (var db = CreateDb())
        {
            (await db.NameProposedUpdates.SingleAsync()).MarkApplied(UserA, DateTime.UtcNow);
            db.Entry(await db.Names.SingleAsync(n => n.Id == r.NameId)).Property(n => n.PrimaryPhoneExtension).CurrentValue = "12";
            await db.SaveChangesAsync();
        }
        await SetPhoneAsync(r.NameId, "806-555-0177");
        await DeliverOutboxAsync();
        Assert.Equal(2, (await FactsAsync()).Count(f => f.ProposalId is not null));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Contains("806-555-0177", Assert.Single(await FactsAsync()).Value, StringComparison.Ordinal);
        Assert.Empty(await TracesAsync([WasPhone]));
    }

    /// <summary>
    /// Two records were taken for one person, and were not: the number came through a second record, an extension was typed beside it, and both merges were
    /// undone. Then the person it belongs to is expunged.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_person_who_was_merged_by_mistake_is_not_left_in_what_the_other_records_said(bool throughAnother)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await SetPhoneAsync(r.NameId, WasPhone);
        var other = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        await SetPhoneAsync(other, "806-555-0177");
        var merges = new List<Guid> { await MergeAsync(other, r.NameId) };
        var last = other;
        if (throughAnother)
            merges.Add(await MergeAsync(last = await CreateNameAsync("Harbor", "Odette", new DateTime(1971, 2, 3)), other));
        await using (var db = CreateDb())
        {
            db.Entry(await db.Names.SingleAsync(n => n.Id == last)).Property(n => n.PrimaryPhoneExtension).CurrentValue = "12";
            await db.SaveChangesAsync();
        }
        foreach (var merge in merges.AsEnumerable().Reverse())
            await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await DeliverOutboxAsync();

        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId));
        // The second merge stays, being of two other people: the number is among the texts of it that a clerk reads and marks.
        await ReadTextsAsync(orderId, WasPhone);
        await CarryOutAsync(orderId);

        Assert.DoesNotContain(await FactsAsync(), f => f.Value?.Contains(WasPhone, StringComparison.Ordinal) == true);
        await using var check = CreateDb();
        Assert.Equal("806-555-0177", (await check.Names.SingleAsync(n => n.Id == other)).PrimaryPhone);

        async Task<Guid> MergeAsync(Guid survivor, Guid retired) =>
            (await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.PrimaryPhone], "Same person: fingerprints match"))).MergeId;
    }

    /// <summary>
    /// The same person's name and birth date, which the merge kept on the other record as an alias and a further birth date. Undoing it took both off and left the rows; and where
    /// the other record went by that name when it was merged into a third, the third has a row of its own that says it.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_person_who_was_merged_by_mistake_is_not_left_as_an_alias_of_the_other_records(bool throughAnother, bool tookTheName)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (other, third) = (await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3)), await CreateNameAsync("Harbor", "Odile", new DateTime(1972, 2, 3)));
        // An alias of hers that no merge gave her.
        var own = await Send(new SaveNameAliasCommand(other, null, null, "Harwood", "Odette", null));
        var merges = new List<Guid> { await MergeAsync(other, r.NameId, tookTheName ? [NameMergeFields.LastOrBusinessName, NameMergeFields.DateOfBirth] : []) };
        if (throughAnother)
            merges.Add(await MergeAsync(third, other));
        foreach (var merge in merges.AsEnumerable().Reverse())
            await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await DeliverOutboxAsync();
        Assert.Equal(["NameAdditionalDatesOfBirth.DateOfBirth", "NameAliases.LastOrBusinessName"], await LeftAsync());

        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId);

        Assert.Empty(await LeftAsync());
        await using var db = CreateDb();
        Assert.Contains(own, await db.Names.Where(n => n.Id == other).SelectMany(n => n.Aliases).Where(a => a.RemovedAtUtc == null).Select(a => a.Id).ToListAsync());
        // What the later merge kept of hers alone stays, as that merge does.
        Assert.Equal(throughAnother && !tookTheName, await db.Names.Where(n => n.Id == third).SelectMany(n => n.Aliases).AnyAsync(a => a.LastOrBusinessName == "Harbour"));

        async Task<List<string>> LeftAsync() =>
            [.. (await TracesAsync(["Quillfeather", "1990-04-12"])).Where(t => t.StartsWith("NameAliases", StringComparison.Ordinal) || t.StartsWith("NameAdditional", StringComparison.Ordinal))];

        async Task<Guid> MergeAsync(Guid survivor, Guid retired, params string[] fields) =>
            (await Send(new MergeNamesCommand(survivor, retired, fields, "Same person: fingerprints match"))).MergeId;
    }

    /// <summary>Another merge, which stays, kept the wrong name as an alias when the record got its next one. That alias is there for everybody, and what the other merge kept of its own two stays.</summary>
    [Fact]
    public async Task A_person_who_was_merged_by_mistake_is_not_left_as_the_name_before_a_later_merge()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (other, twin) = (await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3)), await CreateNameAsync("Quillfeather", "Odile", new DateTime(1971, 2, 4)));
        var mistake = (await Send(new MergeNamesCommand(other, r.NameId, [NameMergeFields.LastOrBusinessName], "Same person: fingerprints match"))).MergeId;
        await using (var db = CreateDb())
        {
            db.Entry(await db.Names.SingleAsync(n => n.Id == twin)).Property(n => n.MiddleName).CurrentValue = "Ann";
            await db.SaveChangesAsync();
        }
        await Send(new MergeNamesCommand(other, twin, [NameMergeFields.MiddleName], "Same person: fingerprints match"));
        await Send(new UnmergeNameCommand(mistake, "Different people after all"));
        await DeliverOutboxAsync();
        Assert.Equal(["Odette", "Odile"], await AliasesAsync());

        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId));
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        // The twin's own name, though it is the same last name.
        Assert.Equal(["Odile"], await AliasesAsync());

        async Task<List<string?>> AliasesAsync()
        {
            await using var db = CreateDb();
            return await db.Names.Where(n => n.Id == other).SelectMany(n => n.Aliases).Where(a => a.RemovedAtUtc == null && a.LastOrBusinessName == "Quillfeather")
                .Select(a => a.FirstName).Order().ToListAsync();
        }
    }

    /// <summary>A merge of two businesses kept one of two contacts, which has the start that the other's report gave.</summary>
    [Fact]
    public async Task A_person_taken_out_of_a_report_is_not_left_in_a_contact_that_a_merge_gave_the_start_it_told()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        var (bakery, twin) = (await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business), await CreateNameAsync("Larkspur Bakery Inc", null, nameType: NameTypes.Business));
        await Send(new SaveNameOrganizationContactCommand(bakery, null, r.NameId, OrganizationContactRoles.KeyHolder,
            new DateTime(2024, 1, 5), null, null, InvolvementOwnerTypes.Incident, await CreateIncidentAsync()));
        await Send(new SaveNameOrganizationContactCommand(twin, null, r.NameId, OrganizationContactRoles.KeyHolder,
            new DateTime(2019, 6, 1), null, null, InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new MergeNamesCommand(bakery, twin, [], "Same business"));
        await DeliverOutboxAsync();
        Assert.Contains(await FactsAsync(), f => f.AlsoSourceOwnerId == r.IncidentId);

        var orderId = await TakingOutAsync(r.IncidentId, r.NameId, r.ArrestId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.DoesNotContain(await FactsAsync(), f => f.AlsoSourceOwnerId == r.IncidentId || f.SourceOwnerId == r.IncidentId);
    }

    /// <summary>Under whoever was arrested it is a row of its own, and what it said on the other record is not theirs to have.</summary>
    [Fact]
    public async Task A_detail_that_goes_to_whoever_was_arrested_leaves_what_it_said_before_nowhere()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        var alias = await AliasAsync(third, r.ArrestId, "Wexcombe", "Marlowe");
        await Send(new SaveNameAliasCommand(third, alias, null, "Quillby", "Marlowe", null));
        await DeliverOutboxAsync();
        Assert.Equal(2, (await FactsAsync()).Count(f => f.ItemId == alias));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await DecideAsync(orderId, lineId, [.. (await RowsAsync(orderId, lineId)).Rows.Select(d => (d.RowId, CourtOrders.MoveRow))]);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        await using (var db = CreateDb())
            Assert.Equal("Quillby", Assert.Single((await db.Names.Include(n => n.Aliases).SingleAsync(n => n.Id == real)).Aliases).LastOrBusinessName);
        Assert.Empty(await FactsAsync());
        Assert.Empty(await TracesAsync(["Wexcombe"]));
    }

    /// <summary>The words kept with a past address are the location's own, which can name who is protected there: they are read as the location's page shows them.</summary>
    [Fact]
    public async Task A_past_address_on_a_report_that_stays_is_read_by_whoever_reads_places_and_may_see_who_lives_there()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        var home = await CreateLocationAsync();
        await using (var db = CreateDb())
        {
            db.Entry(await db.Locations.SingleAsync(l => l.Id == home)).Property(l => l.Address).CurrentValue = "Harbinger residence, 100 Main St, Austin";
            await db.SaveChangesAsync();
        }
        // Protected on a report that has nothing to do with the order, and the place is their home.
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new SaveNameAddressCommand(victim, null, home, null, null, null));
        await Send(new RecordVictimPseudonymCommand(
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))),
            "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        // Somebody else's record learned the address from the report the person is taken out of, and has another one since.
        var lodger = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var address = await Send(new SaveNameAddressCommand(lodger, null, home, null, null, null, InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new SaveNameAddressCommand(
            lodger, address, await CreateLocationAsync("Larkspur Ln"), null, null, null, InvolvementOwnerTypes.Incident, await CreateIncidentAsync()));
        await DeliverOutboxAsync();
        var orderId = await TakingOutAsync(r.IncidentId, r.NameId, r.ArrestId);

        var said = Assert.Single((await TextsAsync(orderId)).Texts, t => t.Store == "IndexFacts");
        Assert.Equal(nameof(IndexFact.Label), said.Field);
        Assert.Contains("Harbinger residence", said.Text, StringComparison.Ordinal);

        foreach (var without in new[] { Permissions.RecordsPseudonym, Permissions.LocationRead, Permissions.NameRead })
        {
            ActWith(Clerk.Except([without]).ToHashSet());
            var review = await TextsAsync(orderId);
            Assert.DoesNotContain(review.Texts, t => t.Store == "IndexFacts");
            Assert.Equal(1, review.HiddenUnread);
        }
    }
}
