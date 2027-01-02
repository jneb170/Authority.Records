using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Audit.Values;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// What the save keeps of a name's earlier values (roadmap 1.29, D2 to D6 and D13), through the real commands: no command asks for it, so none can
/// forget it.
/// </summary>
public sealed class IndexFactCaptureTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1988, 4, 12);

    private async Task<List<IndexFact>> FactsAsync(Guid? of = null)
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().Where(f => of == null || f.SubjectId == of)
            .OrderBy(f => f.RecordedAtUtc).ThenByDescending(f => f.Kind == IndexFactKinds.First).ToListAsync();
    }

    /// <summary>The page's edit: every field as the record holds it, but for what <paramref name="change"/> says.</summary>
    private async Task EditAsync(Guid nameId, Func<UpdateNameDetailsCommand, UpdateNameDetailsCommand> change)
    {
        Name n;
        await using (var db = CreateDb())
            n = await db.Names.AsNoTracking().SingleAsync(x => x.Id == nameId);
        await Send(new AcquireNameLockCommand(nameId));
        await SendPastDuplicateCheckAsync(Versioned(change(new UpdateNameDetailsCommand(
                nameId, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.SexId, n.RaceId, n.DateOfBirth, n.DriversLicenseNumber,
                n.DriversLicenseStateId, n.HeightInches, n.WeightLbs, n.HairColorId, n.EyeColorId, n.SuffixId, n.PlaceOfBirth, n.FbiNumber, n.LocalNumber,
                n.SocialSecurityNumber, n.IsCitizen, n.DeceasedDate, PrimaryPhone: n.PrimaryPhone, PrimaryPhoneExtension: n.PrimaryPhoneExtension,
                PrimaryLocationId: n.PrimaryLocationId, SecondaryLocationId: n.SecondaryLocationId, ModusOperandi: n.ModusOperandi))),
            (cmd, ids, reason) => cmd with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
    }

    [Fact]
    public async Task A_new_record_keeps_nothing_and_its_first_change_keeps_both_values()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        Assert.Empty(await FactsAsync());

        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199", PrimaryPhoneExtension = "7" });

        var facts = await FactsAsync();
        Assert.Equal(2, facts.Count);
        var (first, now) = (facts[0], facts[1]);
        Assert.Equal((IndexFactKinds.First, "primary-phone", """{"number":"512-555-0100"}"""), (first.Kind, first.Field, first.Value));
        Assert.Equal((IndexFactKinds.Changed, "primary-phone", """{"number":"512-555-0199","extension":"7"}"""), (now.Kind, now.Field, now.Value));
        Assert.All(facts, f => Assert.Equal(
            (JurisdictionId, MasterIndexTypes.Name, name, (Guid?)null, (Guid?)UserA, (Guid?)AgencyA, IndexFactOrigins.Edit, IndexFactDateBases.Recorded, IndexFactSaidBy.Default),
            (f.JurisdictionId, f.SubjectType, f.SubjectId, f.ItemId, f.RecordedByUserId, f.RecordedByAgencyId, f.Origin, f.DateBasis, f.KindSaidBy)));
        await using (var db = CreateDb())
            Assert.Equal((await db.Names.AsNoTracking().SingleAsync()).CreatedAt, first.RecordedAtUtc);

        // The value before is there already, as the one the last change wrote.
        await EditAsync(name, c => c with { PrimaryPhone = null, PrimaryPhoneExtension = null });
        var emptied = Assert.Single((await FactsAsync()).Skip(2));
        Assert.Equal((IndexFactKinds.Emptied, (string?)null), (emptied.Kind, emptied.Value));
    }

    [Fact]
    public async Task A_blank_that_is_filled_keeps_one_fact_and_what_did_not_change_keeps_none()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob);

        await EditAsync(name, c => c with { SocialSecurityNumber = "234-56-7891", ModusOperandi = "Enters through \"rear\" windows" });

        var facts = (await FactsAsync()).OrderBy(f => f.Field).ToList();
        Assert.Equal(["modus-operandi", "ssn"], facts.Select(f => f.Field));
        Assert.All(facts, f => Assert.Equal(IndexFactKinds.Filled, f.Kind));
        // Prose is kept apart from values, so that a clerk reads it before an order is carried out.
        Assert.Equal((null, "Enters through \"rear\" windows"), (facts[0].Value, facts[0].Text));
        Assert.Equal(("234-56-7891", null), (facts[1].Value, facts[1].Text));

        await EditAsync(name, c => c);
        Assert.Equal(2, (await FactsAsync()).Count);
    }

    [Fact]
    public async Task A_name_and_a_birth_date_say_that_nobody_said_whether_they_changed_or_were_wrong()
    {
        var name = await CreateNameAsync("Peña", "Marcus", Dob);

        await EditAsync(name, c => c with { LastOrBusinessName = "Carter", DateOfBirth = new DateTime(1989, 4, 12) });

        var facts = await FactsAsync();
        Assert.Equal(4, facts.Count);
        Assert.Equal(["1988-04-12", "1989-04-12"], facts.Where(f => f.Field == "birth-date").Select(f => f.Value));
        Assert.Equal(["""{"last":"Peña","first":"Marcus"}""", """{"last":"Carter","first":"Marcus"}"""], facts.Where(f => f.Field == "name").Select(f => f.Value));
        Assert.All(facts.Where(f => f.Kind == IndexFactKinds.Changed), f => Assert.Equal(IndexFactSaidBy.Nobody, f.KindSaidBy));
    }

    /// <summary>The past of the five descriptors was kept before the store began: what a name says of one stands since it was made.</summary>
    [Fact]
    public async Task An_edited_description_is_kept_value_by_value_and_dated_from_the_day_the_record_was_made()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob);
        await EditAsync(name, c => c with { HeightInches = 70, WeightLbs = 180 });
        await PlantAsync("IndexFactState", ("Id", IndexFactState.OnlyId), ("BeganAtUtc", DateTime.UtcNow));

        await EditAsync(name, c => c with { WeightLbs = 190 });
        await EditAsync(name, c => c with { WeightLbs = null });

        var facts = await FactsAsync();
        Assert.Equal(["70"], facts.Where(f => f.Field == "height").Select(f => f.Value));
        Assert.Equal(
            [("180", IndexFactKinds.Filled), ("190", IndexFactKinds.Changed), (null, IndexFactKinds.Emptied)],
            facts.Where(f => f.Field == "weight").OrderBy(f => f.RecordedAtUtc).Select(f => (f.Value, f.Kind)));
        await using var db = CreateDb();
        Assert.Equal(0, await db.Names.SelectMany(n => n.DescriptorHistory).CountAsync());
    }

    [Fact]
    public async Task What_a_record_older_than_the_store_said_is_dated_on_or_before_its_first_day_and_by_nobody()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        var began = DateTime.UtcNow;
        await PlantAsync("IndexFactState", ("Id", IndexFactState.OnlyId), ("BeganAtUtc", began));

        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199" });

        var facts = await FactsAsync();
        Assert.Equal((IndexFactKinds.First, (DateOnly?)null, (Guid?)null, (Guid?)null), (facts[0].Kind, facts[0].EarliestOn, facts[0].RecordedByUserId, facts[0].RecordedByAgencyId));
        Assert.NotNull(facts[0].LatestOn);
        Assert.Equal(began, facts[0].RecordedAtUtc, TimeSpan.FromMilliseconds(1));
        Assert.Equal((facts[1].LatestOn, (Guid?)UserA), (facts[1].EarliestOn, facts[1].RecordedByUserId));
    }

    [Theory]
    [InlineData("Pacific/Kiritimati", 14)]
    [InlineData("Pacific/Pago_Pago", -11)]
    public async Task A_change_is_dated_by_the_agencys_day(string zone, int hours)
    {
        // Whatever the time is, one of the two is on another day than UTC.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, zone));
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");

        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199" });

        Assert.All(await FactsAsync(), f =>
        {
            var day = DateOnly.FromDateTime(f.RecordedAtUtc.AddHours(hours));
            Assert.Equal((day, day), (f.EarliestOn, f.LatestOn));
        });
    }

    /// <summary>The day the later change was made on is the day before the earlier one's, wherever the two were typed: 25 hours are between their clocks.</summary>
    [Fact]
    public async Task A_change_by_an_agency_in_an_earlier_zone_is_not_dated_before_what_it_replaces()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati"));
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        var email = await Send(new SaveNameEmailCommand(name, null, "marcus@example.test"));
        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199" });
        await Send(new SaveNameEmailCommand(name, email, "m.carter@example.test"));
        await Send(new ReleaseNameLockCommand(name));

        ActAs(UserB, AgencyB);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Pago_Pago"));
        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0147", PlaceOfBirth = "Lubbock" });
        await Send(new SaveNameEmailCommand(name, email, "carter@example.test"));

        foreach (var facts in (await FactsAsync()).Where(f => f.Field != "place-of-birth").GroupBy(f => f.Field))
        {
            Assert.Equal([(Guid?)AgencyA, AgencyB], facts.Skip(1).Select(f => f.RecordedByAgencyId));
            Assert.Equal(facts.ElementAt(1).EarliestOn, facts.ElementAt(2).EarliestOn);
        }
        // What replaces nothing is dated by their own day.
        var first = (await FactsAsync()).Single(f => f.Field == "place-of-birth");
        Assert.Equal(DateOnly.FromDateTime(first.RecordedAtUtc.AddHours(-11)), first.EarliestOn);
    }

    [Fact]
    public async Task Codes_and_addresses_keep_their_words_of_the_time()
    {
        var jr = await Send(new CreatePicklistItemCommand(PicklistTypes.Suffix, "JR", "Junior", 1));
        var sr = await Send(new CreatePicklistItemCommand(PicklistTypes.Suffix, "SR", "Senior", 2));
        var (elm, oak) = (await CreateLocationAsync("Elm St", "Plano"), await CreateLocationAsync("Oak Ave", "Plano"));
        var name = await CreateNameAsync("Carter", "Marcus", Dob);
        await EditAsync(name, c => c with { SuffixId = jr, PrimaryLocationId = elm });
        await EditAsync(name, c => c with { SuffixId = sr, PrimaryLocationId = oak });

        var facts = await FactsAsync();
        var addresses = facts.Where(f => f.Field == "primary-address").ToList();
        Assert.Equal([elm.ToString(), oak.ToString()], addresses.Select(f => f.Value));
        Assert.Contains("Elm St", addresses[0].Label);
        Assert.Contains("Oak Ave", addresses[1].Label);
        var named = facts.Where(f => f.Field == "name").ToList();
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed, IndexFactKinds.Changed], named.Select(f => f.Kind));
        Assert.Null(named[0].Label);
        Assert.Equal("""{"suffix":"Junior"}""", named[1].Label);
        Assert.Contains(jr.ToString(), named[1].Value);
    }

    /// <summary>The first value of a contact is the day whoever recorded it typed it, not the day of the agency that owns the organization.</summary>
    [Fact]
    public async Task The_first_value_of_another_agencys_contact_is_dated_by_that_agencys_day()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati"));
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        var person = await CreateNameAsync("Harbour", "Odette", Dob);

        // 25 hours between the two clocks, so the day differs whatever the time is.
        ActAs(UserB, AgencyB);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Pago_Pago"));
        var contact = await Send(new SaveNameOrganizationContactCommand(
            bakery, null, person, OrganizationContactRoles.KeyHolder, null, null, "806-555-0142"));
        await Send(new SaveNameOrganizationContactCommand(
            bakery, contact, person, OrganizationContactRoles.KeyHolder, null, null, "806-555-0177"));

        var facts = await FactsAsync();
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed], facts.Select(f => f.Kind));
        Assert.All(facts, f =>
        {
            var day = DateOnly.FromDateTime(f.RecordedAtUtc.AddHours(-11));
            Assert.Equal(((Guid?)AgencyB, day, day), (f.RecordedByAgencyId, f.EarliestOn, f.LatestOn));
        });
    }

    [Fact]
    public async Task A_detail_row_keeps_its_earlier_values_and_says_which_row_and_which_report()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob);
        var incident = await CreateIncidentAsync();
        var email = await Send(new SaveNameEmailCommand(name, null, "old@example.test", InvolvementOwnerTypes.Incident, incident));
        Assert.Empty(await FactsAsync());

        await Send(new SaveNameEmailCommand(name, email, "new@example.test"));

        var facts = await FactsAsync();
        Assert.Equal([(IndexFactKinds.First, "old@example.test"), (IndexFactKinds.Changed, "new@example.test")], facts.Select(f => (f.Kind, f.Value)));
        Assert.All(facts, f => Assert.Equal((name, (Guid?)email, "email"), (f.SubjectId, f.ItemId, f.Field)));
        Assert.Equal((InvolvementOwnerTypes.Incident, (Guid?)incident, IndexFactOrigins.Report), (facts[0].SourceOwnerType, facts[0].SourceOwnerId, facts[0].Origin));

        // That it was taken off is said by the row itself.
        await Send(new RemoveNameProfileItemCommand(name, NameProfileItemKinds.Email, email));
        Assert.Equal(2, (await FactsAsync()).Count);
    }

    [Fact]
    public async Task A_merge_and_its_undoing_say_so_of_every_field_they_set()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        var retired = await CreateNameAsync("Karter", "Marcus", Dob, phone: "512-555-0199", ssn: "234-56-7891");

        var merged = await Send(new MergeNamesCommand(
            survivor, retired, [NameMergeFields.PrimaryPhone, NameMergeFields.SocialSecurityNumber], "Same person: fingerprints match"));

        var facts = await FactsAsync();
        Assert.All(facts, f => Assert.Equal(survivor, f.SubjectId));
        Assert.Equal([("primary-phone", IndexFactKinds.First), ("primary-phone", IndexFactKinds.Merged), ("ssn", IndexFactKinds.Merged)],
            facts.Select(f => (f.Field, f.Kind)).Order());
        Assert.All(facts.Where(f => f.Kind == IndexFactKinds.Merged), f => Assert.Equal((IndexFactOrigins.Merge, (Guid?)merged.MergeId), (f.Origin, f.MergeId)));

        await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        var undone = (await FactsAsync()).Skip(facts.Count).OrderBy(f => f.Field).ToList();
        Assert.Equal([("primary-phone", IndexFactKinds.Unmerged, """{"number":"512-555-0100"}"""), ("ssn", IndexFactKinds.Emptied, null)],
            undone.Select(f => (f.Field, f.Kind, f.Value)));
        Assert.All(undone, f => Assert.Equal((Guid?)merged.MergeId, f.MergeId));
    }

    [Fact]
    public async Task A_merge_of_two_organizations_leaves_no_change_on_who_works_there_or_is_their_contact()
    {
        var survivor = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var retired = await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business);
        var other = await CreateNameAsync("Elm Tower", null, nameType: NameTypes.Business);
        var employee = await CreateNameAsync("Carter", "Marcus", Dob);
        var job = await Send(new SaveNameEmployerCommand(employee, null, "Acme Supply Co", retired, "Driver", null, null));
        await Send(new SaveNameOrganizationContactCommand(other, null, retired, OrganizationContactRoles.KeyHolder, null, null, null));

        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same business"));
        await using (var db = CreateDb())
            Assert.Equal(survivor, (await db.Names.Where(n => n.Id == employee).SelectMany(n => n.Employers).SingleAsync()).EmployerNameId);
        await Send(new UnmergeNameCommand(merged.MergeId, "Different businesses"));
        Assert.Empty(await FactsAsync());

        // Another job is a change, and names both employers.
        await Send(new SaveNameEmployerCommand(employee, job, "Elm Tower", other, "Driver", null, null));
        Assert.Equal([retired, other], (await FactsAsync()).Select(f => f.RefersToNameId));
    }

    /// <summary>What a record said of a change is dropped with the save that wrote it, though only the detail row was changed.</summary>
    [Fact]
    public async Task What_was_said_of_a_detail_row_is_not_said_of_it_again_at_the_next_save_of_one_context()
    {
        var survivor = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var retired = await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business);
        var employee = await CreateNameAsync("Carter", "Marcus", Dob);
        var job = await Send(new SaveNameEmployerCommand(employee, null, "Acme", retired, "Driver", null, null));
        await using var db = CreateDb();
        var owner = await db.Names.Include(n => n.Employers).SingleAsync(n => n.Id == employee);
        owner.MoveEmployerLink(job, retired, survivor, mergeId: null, UserA);
        await db.SaveChangesAsync();
        Assert.Empty(await FactsAsync());

        // A link that somebody changes is a change, where one that a merge moved is none.
        owner.UpdateEmployer(job, "Acme", retired, "Driver", null, null, source: null, new Modules.Records.Domain.Common.AgencyCalendar(DateTime.UtcNow, TimeZoneInfo.Utc), new UserModificationContext(UserA));
        await db.SaveChangesAsync();

        Assert.Equal([survivor, retired], (await FactsAsync()).Select(f => f.RefersToNameId));
    }

    [Fact]
    public async Task An_edit_that_takes_a_proposed_value_says_which_proposal_it_was()
    {
        CreateNameCommand Entry(string phone, string? ssn = null) => new(
            NameTypes.Person, "Garza", "Luis", null, null, null, null, null, null, null, null, null, null, null, null, "123456AB7", null, ssn, false, null, PrimaryPhone: phone);
        await Send(Entry("512-555-0100"));
        await SetNameLinkingAsync(on: true);
        await Send(Entry("512-555-0199", "123-45-6789"));
        Guid name;
        await using (var db = CreateDb())
            name = await db.Names.Select(n => n.Id).SingleAsync();
        var proposal = Assert.Single(await Send(new GetNameProposedUpdatesQuery(name)));

        // The form copies what was proposed into the edit; the extension and the birthplace are the editor's own.
        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199", PrimaryPhoneExtension = "7", SocialSecurityNumber = "123-45-6789", PlaceOfBirth = "Lubbock" });

        var facts = (await FactsAsync()).Where(f => f.Kind != IndexFactKinds.First).ToDictionary(f => f.Field);
        Assert.Equal((IndexFactOrigins.Proposal, (Guid?)proposal.Id), (facts["primary-phone"].Origin, facts["primary-phone"].ProposalId));
        Assert.Equal((IndexFactOrigins.Proposal, (Guid?)proposal.Id), (facts["ssn"].Origin, facts["ssn"].ProposalId));
        Assert.Equal((IndexFactOrigins.Edit, (Guid?)null), (facts["place-of-birth"].Origin, facts["place-of-birth"].ProposalId));
    }

    [Fact]
    public async Task Another_agencys_edit_is_kept_with_that_agency_and_the_history_is_the_jurisdictions()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");

        ActAs(UserB, AgencyB);
        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199" });

        var facts = await FactsAsync();
        Assert.Equal([((Guid?)UserA, (Guid?)AgencyA), (UserB, AgencyB)], facts.Select(f => (f.RecordedByUserId, f.RecordedByAgencyId)));
    }

    [Fact]
    public async Task A_save_of_a_court_order_keeps_nothing()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");

        await using (var db = CreateDb())
        {
            db.KeepsNoValues = true;
            var tracked = await db.Names.SingleAsync();
            db.Entry(tracked).Property(n => n.PrimaryPhone).CurrentValue = null;
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
            using (RecordValueCapture.Suppress())
            {
                var tracked = await db.Names.SingleAsync();
                db.Entry(tracked).Property(n => n.PrimaryPhone).CurrentValue = "512-555-0100";
                await db.SaveChangesAsync();
            }

        Assert.Empty(await FactsAsync());
    }

    [Fact]
    public async Task A_save_that_fails_and_is_tried_again_writes_its_facts_once_and_as_it_ended()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        var taken = await CreateLocationAsync();
        await using (var db = CreateDb())
        {
            var tracked = await db.Names.SingleAsync(n => n.Id == name);
            db.Entry(tracked).Property(n => n.PrimaryPhone).CurrentValue = "512-555-0199";
            // The database refuses the other row of this save: its id is taken.
            var twin = new LocationFactory().Create(JurisdictionId, "Elm St", "Plano", streetNumber: "100");
            db.Entry(twin).Property(l => l.Id).CurrentValue = taken;
            db.Add(twin);
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());

            db.Entry(twin).State = EntityState.Detached;
            // The line of "My recent work" that the first try left would be added twice (UserRecordChanges), which is not what is asked here.
            foreach (var left in db.ChangeTracker.Entries<UserRecordChange>().ToList())
                left.State = EntityState.Detached;
            db.Entry(tracked).Property(n => n.PrimaryPhone).CurrentValue = "512-555-0177";
            await db.SaveChangesAsync();
        }

        Assert.Equal(["""{"number":"512-555-0100"}""", """{"number":"512-555-0177"}"""], (await FactsAsync()).Select(f => f.Value));
    }

    [Fact]
    public async Task A_fact_is_never_changed_or_deleted_by_a_save_but_for_its_marks()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob, phone: "512-555-0100");
        await EditAsync(name, c => c with { PrimaryPhone = "512-555-0199" });

        async Task<InvalidOperationException> RefusedAsync(Action<Shared.Infrastructure.Persistence.AppDbContext, IndexFact> act)
        {
            await using var db = CreateDb();
            act(db, await db.IndexFacts.FirstAsync());
            return await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        Assert.Contains("Value", (await RefusedAsync((db, f) => db.Entry(f).Property(x => x.Value).CurrentValue = "X")).Message);
        Assert.Contains("SourceOwnerId", (await RefusedAsync((db, f) => db.Entry(f).Property(x => x.SourceOwnerId).CurrentValue = Guid.NewGuid())).Message);
        Assert.Contains("never deleted", (await RefusedAsync((db, f) => db.Remove(f))).Message);
        await using (var db = CreateDb())
        {
            await PlantAsync("IndexFactState", ("Id", IndexFactState.OnlyId), ("BeganAtUtc", DateTime.UtcNow));
            var state = await db.IndexFactStates.SingleAsync();
            db.Entry(state).Property(x => x.BeganAtUtc).CurrentValue = DateTime.UtcNow;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = CreateDb())
        {
            var fact = await db.IndexFacts.FirstAsync();
            db.Entry(fact).Property(x => x.InErrorAtUtc).CurrentValue = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        Assert.Single(await FactsAsync(), f => f.InErrorAtUtc is not null);
    }

    [Fact]
    public async Task An_address_row_and_an_alias_keep_their_parts_together()
    {
        var name = await CreateNameAsync("Carter", "Marcus", Dob);
        var (elm, oak) = (await CreateLocationAsync("Elm St", "Plano"), await CreateLocationAsync("Oak Ave", "Plano"));
        var home = await RoleAsync(PicklistTypes.NameAddressType, "Home");
        var address = await Send(new SaveNameAddressCommand(name, null, elm, home, new DateTime(2020, 1, 1), null));
        var alias = await Send(new SaveNameAliasCommand(name, null, null, "Karter", "Mark", null));

        await Send(new SaveNameAddressCommand(name, address, oak, home, new DateTime(2020, 1, 1), null));
        await Send(new SaveNameAliasCommand(name, alias, null, "Karter", "Marko", null));

        var facts = await FactsAsync();
        var addresses = facts.Where(f => f.ItemId == address).ToList();
        Assert.Equal([$$"""{"place":"{{elm}}","type":"{{home}}","from":"2020-01-01"}""", $$"""{"place":"{{oak}}","type":"{{home}}","from":"2020-01-01"}"""], addresses.Select(f => f.Value));
        Assert.Contains("Elm St", addresses[0].Label);
        Assert.Contains("Home", addresses[0].Label);
        Assert.Equal(["""{"last":"Karter","first":"Mark"}""", """{"last":"Karter","first":"Marko"}"""], facts.Where(f => f.ItemId == alias).Select(f => f.Value));
    }
}
