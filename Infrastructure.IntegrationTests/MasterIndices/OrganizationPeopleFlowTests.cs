using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// An organization's contacts and the people view (roadmap 1.13 PR 4, D11 to D16, A3, A9) through the real pipeline: rows by
/// role then employees; every name through the name index's filter (a juvenile-only contact hidden from a reader who does not
/// qualify, and in none of their responses), a merged-away contact shown as the survivor, the merge moving and its undoing
/// restoring the rows; each row's source report screened by the row's own person; who recorded a row only to its agency;
/// "due for review" by the reading agency's setting; the location's organizations; and every name shown named in the audit row.
/// </summary>
public sealed class OrganizationPeopleFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Everything = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> NoPseudonym = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly DateTime Adult = new(1980, 6, 1);

    private readonly CapturingAuditWriter _audit = new();

    public OrganizationPeopleFlowTests() => ActWith(Everything);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private async Task<Guid> OrganizationAsync(string name, string? type = OrganizationTypes.Business, Guid? premises = null)
    {
        var recordNumber = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            NameTypes.Business, name, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, OrganizationType: type, PremisesLocationId: premises))).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    private Task<Guid> ContactAsync(
        Guid organization, Guid person, string role, DateTime? from = null, DateTime? to = null, string? phone = null,
        string? sourceType = null, Guid? sourceId = null) =>
        Send(new SaveNameOrganizationContactCommand(organization, null, person, role, from, to, phone, sourceType, sourceId));

    /// <summary>A premises address row, past the duplicate check another organization at the same place starts.</summary>
    private Task PremisesAsync(Guid organization, Guid location, Guid premisesType, DateTime? from, DateTime? to) =>
        SendPastDuplicateCheckAsync(new SaveNameAddressCommand(organization, null, location, premisesType, from, to),
            (c, ids, reason) => c with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });

    private async Task<long> NumberOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task BackdateAsync(Guid contactId, DateTime recordedAtUtc)
    {
        await using var db = CreateDb();
        await db.Set<NameOrganizationContact>().Where(c => c.Id == contactId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.RecordedAtUtc, recordedAtUtc));
    }

    private async Task<IReadOnlyList<OrganizationPersonDto>> PeopleAsync(Guid organization) =>
        (await Send(new GetOrganizationPeopleQuery(organization)))!.Items;

    private AuditAccessEntry LastRow(string requestName) => _audit.Entries.Last(e => e.RequestName == requestName);

    private static bool Names(AuditAccessEntry row, Guid nameId) => row.Subjects.Contains(AuditSubject.ById(AuditSubjects.Name, nameId));

    // ── The people view (D15) ───────────────────────────────────────────────

    [Fact]
    public async Task The_people_view_lists_contacts_by_role_then_employees_and_names_each_one_in_its_audit_row()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var keyHolder = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var manager = await CreateNameAsync("Hutchins", "Glen", Adult);
        var formerOwner = await CreateNameAsync("Pruett", "Lyle", Adult);
        var pharmacist = await CreateNameAsync("Nakamura", "Ren", Adult);
        await ContactAsync(pharmacy, keyHolder, OrganizationContactRoles.KeyHolder, new DateTime(2021, 3, 1), phone: "972-555-0191");
        await ContactAsync(pharmacy, manager, OrganizationContactRoles.Manager);
        await ContactAsync(pharmacy, formerOwner, OrganizationContactRoles.Owner, new DateTime(2001, 1, 1), new DateTime(2012, 4, 1));
        await Send(new SaveNameEmployerCommand(pharmacist, null, "Walgreens", pharmacy, "Pharmacist", null, null));

        var people = await PeopleAsync(pharmacy);

        Assert.Equal(
            [(OrganizationPersonKinds.Contact, formerOwner, OrganizationContactRoles.Owner, false),
             (OrganizationPersonKinds.Contact, manager, OrganizationContactRoles.Manager, true),
             (OrganizationPersonKinds.Contact, keyHolder, OrganizationContactRoles.KeyHolder, true),
             (OrganizationPersonKinds.Employee, pharmacist, (string?)null, true)],
            people.Select(p => (p.Kind, p.NameId, p.Role, p.IsCurrent)).ToList());
        var key = people.Single(p => p.NameId == keyHolder);
        Assert.Equal(("Key holder", "972-555-0191", UserA), (key.RoleLabel, key.Phone, key.Provenance.RecordedByUserId));
        Assert.Equal("Pharmacist", people.Single(p => p.NameId == pharmacist).Occupation);

        var row = LastRow(nameof(GetOrganizationPeopleQuery));
        Assert.Equal(AuditKind.List.ToString(), row.ActionType);
        Assert.All(new[] { pharmacy, keyHolder, manager, formerOwner, pharmacist }, id => Assert.True(Names(row, id)));
        Assert.Equal(4, row.ResultCount);

        // The organization's profile lists none of its contacts (A3); the key holder's lists their part.
        var profile = (await Send(new GetNameProfileQuery(pharmacy)))!;
        Assert.Empty(profile.Organizations);
        var part = Assert.Single((await Send(new GetNameProfileQuery(keyHolder)))!.Organizations);
        Assert.Equal((pharmacy, "Walgreens", OrganizationContactRoles.KeyHolder, true, UserA),
            (part.OrganizationNameId, part.OrganizationName, part.Role, part.IsCurrent, part.Provenance.RecordedByUserId));
    }

    [Theory]
    [InlineData(OrganizationTypes.Religious)]
    [InlineData(OrganizationTypes.School)]
    [InlineData(OrganizationTypes.Nonprofit)]
    [InlineData(null)]
    public async Task A_church_school_club_or_unclassified_organization_lists_no_employees(string? type)
    {
        var church = await OrganizationAsync("Grace Fellowship", type);
        var keyHolder = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var member = await CreateNameAsync("Hutchins", "Glen", Adult);
        await ContactAsync(church, keyHolder, OrganizationContactRoles.KeyHolder);
        // The person's own employer row may name it, on their own record.
        await Send(new SaveNameEmployerCommand(member, null, "Grace Fellowship", church, "Volunteer", null, null));

        var person = Assert.Single(await PeopleAsync(church));
        Assert.Equal(keyHolder, person.NameId);
        await Assert.ThrowsAsync<DomainException>(() => ContactAsync(church, member, OrganizationContactRoles.Manager));
    }

    [Fact]
    public async Task A_person_has_no_people_and_takes_no_contact()
    {
        var person = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var other = await CreateNameAsync("Hutchins", "Glen", Adult);

        Assert.Empty((await Send(new GetOrganizationPeopleQuery(person)))!.Items);
        var ex = await Assert.ThrowsAsync<DomainException>(() => ContactAsync(person, other, OrganizationContactRoles.KeyHolder));
        Assert.Equal("name.profile.organization-only", ex.Code);
        Assert.Null(await Send(new GetOrganizationPeopleQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task A_contact_must_be_a_name_in_the_index_the_writer_may_read()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var person = await CreateNameAsync("Ybarra", "Marisol", Adult);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ContactAsync(pharmacy, Guid.NewGuid(), OrganizationContactRoles.KeyHolder));
        Assert.Contains("name index", missing.Message);

        ActWith(Everything.Where(p => p != Permissions.NameRead).ToHashSet());
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => ContactAsync(pharmacy, person, OrganizationContactRoles.KeyHolder));
        Assert.Equal(NameProfileRules.ContactNotInIndexMessage, unread.Message);
    }

    // ── Who is shown (D15, A3) ──────────────────────────────────────────────

    [Fact]
    public async Task A_contact_who_is_only_a_juvenile_subject_is_hidden_from_a_reader_who_does_not_qualify_and_is_in_none_of_their_answers()
    {
        // UserA's report names a fourteen-year-old suspect, who becomes a juvenile-only name for everyone else.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var juvenile = await CreateNameAsync("Young", "Kid", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var adult = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var club = await OrganizationAsync("Plano Youth Club", OrganizationTypes.Nonprofit);
        var otherClub = await OrganizationAsync("Plano Youth Club North", OrganizationTypes.Nonprofit);
        await ContactAsync(club, juvenile, OrganizationContactRoles.EmergencyContact);
        await ContactAsync(club, adult, OrganizationContactRoles.KeyHolder);
        Assert.Equal(2, (await PeopleAsync(club)).Count);

        ActAs(Outsider, AgencyA);
        ActWith(Officer.Append(Permissions.NameMerge).ToHashSet());
        _audit.Clear();
        var people = await PeopleAsync(club);

        Assert.Equal(adult, Assert.Single(people).NameId);
        Assert.False(Names(LastRow(nameof(GetOrganizationPeopleQuery)), juvenile));
        var juvenileText = juvenile.ToString();
        // The profile, a contact save's own answer (the profile read back) and the merge preview carry none of the contacts.
        await ContactAsync(club, await CreateNameAsync("Hutchins", "Glen", Adult), OrganizationContactRoles.RegisteredAgent);
        Assert.DoesNotContain(juvenileText, JsonSerializer.Serialize(await Send(new GetNameProfileQuery(club))));
        var preview = await Send(new GetNameMergePreviewQuery(await NumberOfAsync(club), await NumberOfAsync(otherClub)));
        Assert.NotNull(preview);
        Assert.DoesNotContain(juvenileText, JsonSerializer.Serialize(preview));
        // Nor does it count the juvenile's row among the club's detail rows: three rows, two the reviewer may see.
        Assert.Equal(2, preview.First.DetailRows);
        Assert.Empty((await Send(new GetNameProfileQuery(adult)))!.Organizations.Where(o => o.OrganizationNameId != club));

        // The author still sees the juvenile, and the merge preview counts the row.
        ActAs(UserA, AgencyA);
        ActWith(Officer.Append(Permissions.NameMerge).ToHashSet());
        Assert.Contains(await PeopleAsync(club), p => p.NameId == juvenile);
        Assert.Equal(3, (await Send(new GetNameMergePreviewQuery(await NumberOfAsync(club), await NumberOfAsync(otherClub))))!.First.DetailRows);
    }

    [Fact]
    public async Task A_merged_away_contact_shows_as_the_survivor_and_the_merge_moves_the_row_which_its_undoing_restores()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var store = await OrganizationAsync("7-Eleven");
        var survivor = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var retired = await CreateNameAsync("Ybarra", "Marisol E", Adult);
        var moved = await ContactAsync(pharmacy, retired, OrganizationContactRoles.KeyHolder);
        // The store lists both records in one role: its row naming the retired record stays, and shows as the survivor once.
        await ContactAsync(store, survivor, OrganizationContactRoles.Manager);
        var left = await ContactAsync(store, retired, OrganizationContactRoles.Manager);

        var result = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: same licence"));

        Assert.Equal(1, result.ContactsLeft);
        await using (var db = CreateDb())
        {
            var rows = await db.Set<NameOrganizationContact>().AsNoTracking().Where(c => c.Id == moved || c.Id == left).ToListAsync();
            Assert.Equal(survivor, rows.Single(c => c.Id == moved).ContactNameId);
            Assert.Equal(retired, rows.Single(c => c.Id == left).ContactNameId);
            var merge = await db.NameMerges.AsNoTracking().Include(m => m.Entries).SingleAsync(m => m.Id == result.MergeId);
            Assert.Contains(merge.Entries,
                e => e.Kind == NameMergeEntryKinds.OrganizationContactReference && e.ItemId == moved && e.Detail == pharmacy.ToString("D"));
        }
        Assert.Equal(survivor, Assert.Single(await PeopleAsync(pharmacy)).NameId);
        Assert.Equal(survivor, Assert.Single(await PeopleAsync(store)).NameId);

        await Send(new UnmergeNameCommand(result.MergeId, "Different people"));

        await using (var db = CreateDb())
            Assert.Equal(retired, await db.Set<NameOrganizationContact>().Where(c => c.Id == moved).Select(c => c.ContactNameId).SingleAsync());
        Assert.Equal(retired, Assert.Single(await PeopleAsync(pharmacy)).NameId);
        Assert.Equal(2, (await PeopleAsync(store)).Count);
    }

    [Fact]
    public async Task After_a_person_merge_the_part_held_today_shows_with_its_phone_in_the_people_view_and_on_the_profile()
    {
        var store = await OrganizationAsync("7-Eleven");
        var kept = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var merged = await CreateNameAsync("Ybarra", "Marisol E", Adult);
        await ContactAsync(store, kept, OrganizationContactRoles.KeyHolder, new DateTime(2015, 1, 1), new DateTime(2019, 1, 1));
        var current = await ContactAsync(store, merged, OrganizationContactRoles.KeyHolder, new DateTime(2020, 1, 1), phone: "972-555-0191");

        var result = await Send(new MergeNamesCommand(kept, merged, [], "Same person: same licence"));

        // The row naming the merged record stays (the store already lists the kept record as key holder), and it is the
        // part held today, so it is the one shown, as the kept record's.
        Assert.Equal(1, result.ContactsLeft);
        var shown = Assert.Single(await PeopleAsync(store));
        Assert.Equal((kept, (Guid?)current, true, "972-555-0191"), (shown.NameId, shown.ContactItemId, shown.IsCurrent, shown.Phone));
        var part = Assert.Single((await Send(new GetNameProfileQuery(kept)))!.Organizations);
        Assert.Equal((current, store, true), (part.Id, part.OrganizationNameId, part.IsCurrent));

        // Correcting that row as shown, with the kept record as its contact, keeps the row's contact and its review.
        await Send(new SaveNameOrganizationContactCommand(store, current, kept, OrganizationContactRoles.KeyHolder,
            new DateTime(2020, 1, 1), null, "972-555-0199"));
        await using var db = CreateDb();
        var row = await db.Set<NameOrganizationContact>().AsNoTracking().SingleAsync(c => c.Id == current);
        Assert.Equal((merged, "972-555-0199", (DateOnly?)null), (row.ContactNameId, row.Phone, row.ReviewedOn));
    }

    [Fact]
    public async Task A_merge_and_its_undoing_count_a_contact_row_only_where_the_reviewer_may_see_the_contact()
    {
        // UserA's report names a fourteen-year-old suspect, who becomes a juvenile-only name for everyone else.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var juvenile = await CreateNameAsync("Young", "Kid", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var adult = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var club = await OrganizationAsync("Plano Youth Club", OrganizationTypes.Nonprofit);
        var otherClub = await OrganizationAsync("Plano Youth Club North", OrganizationTypes.Nonprofit);
        await ContactAsync(club, juvenile, OrganizationContactRoles.EmergencyContact);
        await ContactAsync(club, adult, OrganizationContactRoles.KeyHolder);

        ActAs(Outsider, AgencyA);
        ActWith(Officer.Append(Permissions.NameMerge).ToHashSet());
        var merged = await Send(new MergeNamesCommand(otherClub, club, [], "Same club"));
        var undone = await Send(new UnmergeNameCommand(merged.MergeId, "Two clubs"));

        Assert.Equal(1, merged.DetailRowsMoved);
        Assert.Equal((1, 0), (undone.ItemsMovedBack, undone.ItemsKept));
        // Both rows moved and came back all the same.
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        Assert.Equal(2, (await PeopleAsync(club)).Count);
    }

    [Fact]
    public async Task Merging_two_organizations_takes_the_contacts_and_the_survivors_type_must_allow_them()
    {
        var church = await OrganizationAsync("Grace Fellowship", OrganizationTypes.Religious);
        var bookstore = await OrganizationAsync("Grace Fellowship Books", OrganizationTypes.Business);
        var manager = await CreateNameAsync("Hutchins", "Glen", Adult);
        var keyHolder = await CreateNameAsync("Ybarra", "Marisol", Adult);
        await ContactAsync(bookstore, manager, OrganizationContactRoles.Manager);
        await ContactAsync(bookstore, keyHolder, OrganizationContactRoles.KeyHolder);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new MergeNamesCommand(church, bookstore, [], "Same organization")));
        Assert.Equal("name.merge.contact-role", refused.Code);

        var result = await Send(new MergeNamesCommand(church, bookstore, [NameMergeFields.OrganizationTypeCode], "Same organization"));

        Assert.Equal(2, (await PeopleAsync(church)).Count);
        await Send(new UnmergeNameCommand(result.MergeId, "Two organizations"));
        Assert.Empty(await PeopleAsync(church));
        Assert.Equal(2, (await PeopleAsync(bookstore)).Count);
    }

    [Fact]
    public async Task Undoing_an_organization_merge_is_refused_while_the_type_it_restores_cannot_hold_a_role_added_since()
    {
        var church = await OrganizationAsync("Grace Fellowship", OrganizationTypes.Religious);
        var bookstore = await OrganizationAsync("Grace Fellowship Books", OrganizationTypes.Business);
        var result = await Send(new MergeNamesCommand(church, bookstore, [NameMergeFields.OrganizationTypeCode], "Same organization"));
        // Now a business, the church took an owner, which a religious organization does not hold.
        await ContactAsync(church, await CreateNameAsync("Hutchins", "Glen", Adult), OrganizationContactRoles.Owner);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UnmergeNameCommand(result.MergeId, "Two organizations")));

        Assert.Equal("name.merge.contact-role", refused.Code);
        await using var db = CreateDb();
        Assert.Equal(church, await db.Names.IgnoreQueryFilters().Where(n => n.Id == bookstore).Select(n => n.MergedIntoNameId).SingleAsync());
    }

    [Fact]
    public async Task Contacts_left_by_a_merge_are_counted_only_for_organizations_the_reviewer_may_see()
    {
        var survivor = await CreateNameAsync("Ybarra", "Marisol", Adult);
        var retired = await CreateNameAsync("Ybarra", "Marisol E", Adult);
        var seen = await OrganizationAsync("7-Eleven");
        var deleted = await OrganizationAsync("Old Video");
        foreach (var organization in new[] { seen, deleted })
        {
            await ContactAsync(organization, survivor, OrganizationContactRoles.Manager);
            await ContactAsync(organization, retired, OrganizationContactRoles.Manager);
        }
        await Send(new SoftDeleteNameCommand(deleted));

        var result = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: same licence"));

        // Both rows naming the retired record stay; only the one the reviewer may see is counted.
        Assert.Equal(1, result.ContactsLeft);
        await using var db = CreateDb();
        Assert.Equal(2, await db.Set<NameOrganizationContact>().CountAsync(c => c.ContactNameId == retired && c.RemovedAtUtc == null));
    }

    // ── Paging and dates ────────────────────────────────────────────────────

    [Fact]
    public async Task The_people_view_pages_without_repeating_a_row_and_a_part_not_yet_started_is_not_current()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var people = new List<Guid>();
        foreach (var given in new[] { "Ana", "Ben", "Cruz" })
        {
            var person = await CreateNameAsync("Ybarra", given, Adult);
            people.Add(person);
            await ContactAsync(pharmacy, person, OrganizationContactRoles.KeyHolder);
        }
        var starting = await ContactAsync(pharmacy, people[0], OrganizationContactRoles.EmergencyContact);
        // A start after the agency's today (a row typed in late, or one whose start a merge kept) is not held yet.
        await using (var db = CreateDb())
            await db.Set<NameOrganizationContact>().Where(c => c.Id == starting)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.FromDate, DateTime.UtcNow.Date.AddDays(10)));

        var pageOne = (await Send(new GetOrganizationPeopleQuery(pharmacy, 1, 2)))!;
        var pageTwo = (await Send(new GetOrganizationPeopleQuery(pharmacy, 2, 2)))!;

        Assert.Equal(4, pageOne.TotalCount);
        var rows = pageOne.Items.Concat(pageTwo.Items).ToList();
        Assert.Equal(4, rows.Select(r => r.ContactItemId).Distinct().Count());
        Assert.False(rows.Single(r => r.ContactItemId == starting).IsCurrent);
        Assert.All(rows.Where(r => r.ContactItemId != starting), r => Assert.True(r.IsCurrent));
    }

    // ── Sources and recorders (D15) ─────────────────────────────────────────

    [Fact]
    public async Task Another_agencys_source_shows_its_type_only_and_its_recorder_only_to_that_agency()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        ActAs(UserB, AgencyB);
        var incidentB = await CreateIncidentAsync();
        var person = await CreateNameAsync("Ybarra", "Marisol", Adult);
        await ContactAsync(pharmacy, person, OrganizationContactRoles.KeyHolder,
            sourceType: InvolvementOwnerTypes.Incident, sourceId: incidentB);

        var own = Assert.Single(await PeopleAsync(pharmacy)).Provenance;
        Assert.Equal((UserB, InvolvementOwnerTypes.Incident, (Guid?)incidentB), (own.RecordedByUserId, own.SourceOwnerType, own.SourceOwnerId));
        Assert.NotNull(own.SourceRecordNumber);

        ActAs(UserA, AgencyA);
        var other = Assert.Single(await PeopleAsync(pharmacy)).Provenance;
        Assert.Equal(((Guid?)null, InvolvementOwnerTypes.Incident, (Guid?)null, (long?)null),
            (other.RecordedByUserId, other.SourceOwnerType, other.SourceOwnerId, other.SourceRecordNumber));
        var part = Assert.Single((await Send(new GetNameProfileQuery(person)))!.Organizations).Provenance;
        Assert.Equal(((Guid?)null, (Guid?)null), (part.RecordedByUserId, part.SourceOwnerId));
    }

    /// <param name="byDuplicate">The contact is a second name record of the victim, one nobody has merged into theirs.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_source_where_the_contact_is_a_victim_with_a_pseudonym_is_not_named_to_a_reader_who_may_not_see_the_true_name(bool byDuplicate)
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-ORG"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var contact = byDuplicate ? await CreateNameAsync("Pseudovictim", "Alma", Adult) : victim;
        await ContactAsync(pharmacy, contact, OrganizationContactRoles.EmergencyContact,
            sourceType: InvolvementOwnerTypes.Incident, sourceId: incidentId);

        Assert.Equal(incidentId, Assert.Single(await PeopleAsync(pharmacy)).Provenance.SourceOwnerId);

        ActWith(NoPseudonym);
        var hidden = Assert.Single(await PeopleAsync(pharmacy)).Provenance;
        Assert.Equal(((string?)null, (Guid?)null), (hidden.SourceOwnerType, hidden.SourceOwnerId));
        var part = Assert.Single((await Send(new GetNameProfileQuery(contact)))!.Organizations).Provenance;
        Assert.Equal(((string?)null, (Guid?)null), (part.SourceOwnerType, part.SourceOwnerId));
    }

    // ── Review (D13, A9) ────────────────────────────────────────────────────

    [Fact]
    public async Task Due_for_review_follows_the_reading_agencys_setting_and_a_review_clears_it()
    {
        var pharmacy = await OrganizationAsync("Walgreens");
        var person = await CreateNameAsync("Hutchins", "Glen", Adult);
        var contact = await ContactAsync(pharmacy, person, OrganizationContactRoles.EmergencyContact);
        // Recorded at 03:30 UTC, still the evening before in the agency's zone: the review counts from that evening's date.
        var recorded = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddMonths(-14).AddHours(3).AddMinutes(30), DateTimeKind.Utc);
        await BackdateAsync(contact, recorded);
        DateOnly AgencyDateOf(DateTime utc)
        {
            using var scope = Provider.CreateScope();
            var zone = scope.ServiceProvider.GetRequiredService<IAgencyWallClock>().EntryZone(null);
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        }

        // Agency A never asks for a review; agency B keeps the default twelve months.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationContactReviewMonths, "0"));
        Assert.Null(Assert.Single(await PeopleAsync(pharmacy)).DueForReviewSince);
        ActAs(UserB, AgencyB);
        Assert.Equal(AgencyDateOf(recorded).AddMonths(12), Assert.Single(await PeopleAsync(pharmacy)).DueForReviewSince);
        Assert.NotNull(Assert.Single((await Send(new GetNameProfileQuery(person)))!.Organizations).DueForReviewSince);

        await Send(new ReviewOrganizationContactCommand(pharmacy, contact));

        var reviewed = Assert.Single(await PeopleAsync(pharmacy));
        Assert.Equal((false, true), (reviewed.DueForReviewSince is not null, reviewed.ReviewedOn is not null));
    }

    // ── Organizations at a location (D16) ───────────────────────────────────

    [Fact]
    public async Task Organizations_here_are_the_open_ones_whose_premises_is_the_location_today_with_their_current_after_hours_contacts()
    {
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var premisesType = await RoleAsync(PicklistTypes.NameAddressType, NameAddressTypes.Premises);
        var pharmacy = await OrganizationAsync("Walgreens", premises: store);
        var clinic = await OrganizationAsync("MinuteClinic", OrganizationTypes.HealthCare);
        await PremisesAsync(clinic, store, premisesType, new DateTime(2020, 1, 1), null);
        var movedAway = await OrganizationAsync("Old Video", OrganizationTypes.Business);
        await PremisesAsync(movedAway, store, premisesType, new DateTime(2010, 1, 1), new DateTime(2015, 1, 1));
        var closed = await OrganizationAsync("Closed Cleaners", OrganizationTypes.Business);
        await PremisesAsync(closed, store, premisesType, null, null);
        await Send(Versioned(new SaveOrganizationDetailsCommand(closed, OrganizationTypes.Business, new DateOnly(2024, 6, 30), null)));
        await OrganizationAsync("Elsewhere Inc", premises: await CreateLocationAsync("Elm St", "Plano"));

        var keyHolder = await CreateNameAsync("Ybarra", "Marisol", Adult, phone: "972-555-0190");
        var emergency = await CreateNameAsync("Hutchins", "Glen", Adult);
        var formerKeyHolder = await CreateNameAsync("Pruett", "Lyle", Adult);
        var manager = await CreateNameAsync("Nakamura", "Ren", Adult);
        await ContactAsync(pharmacy, keyHolder, OrganizationContactRoles.KeyHolder, phone: "972-555-0191");
        await ContactAsync(pharmacy, emergency, OrganizationContactRoles.EmergencyContact);
        await ContactAsync(pharmacy, formerKeyHolder, OrganizationContactRoles.KeyHolder, new DateTime(2015, 1, 1), new DateTime(2019, 1, 1));
        await ContactAsync(pharmacy, manager, OrganizationContactRoles.Manager);

        var page = (await Send(new GetLocationOrganizationsQuery(store)))!.Page;

        Assert.Equal([clinic, pharmacy], page.Items.Select(o => o.NameId).ToList());
        var listed = page.Items.Single(o => o.NameId == pharmacy);
        Assert.Equal([(keyHolder, OrganizationContactRoles.KeyHolder), (emergency, OrganizationContactRoles.EmergencyContact)],
            listed.Contacts.Select(c => (c.NameId, c.Role)).ToList());
        var key = listed.Contacts[0];
        Assert.Equal(("972-555-0191", "972-555-0190"), (key.Phone, key.NamePhone));

        var row = LastRow(nameof(GetLocationOrganizationsQuery));
        Assert.Equal(AuditKind.List.ToString(), row.ActionType);
        Assert.All(new[] { pharmacy, clinic, keyHolder, emergency }, id => Assert.True(Names(row, id)));
        Assert.False(Names(row, formerKeyHolder));
        Assert.False(Names(row, manager));

        // A juvenile-only contact (UserA's report names the fourteen-year-old) is left out for a reader who does not qualify,
        // and out of their audit row.
        var juvenile = await CreateNameAsync("Young", "Kid", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        ActWith(Officer);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        ActWith(Everything);
        await ContactAsync(clinic, juvenile, OrganizationContactRoles.KeyHolder);
        Assert.Contains((await Send(new GetLocationOrganizationsQuery(store)))!.Page.Items.Single(o => o.NameId == clinic).Contacts,
            c => c.NameId == juvenile);
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Empty((await Send(new GetLocationOrganizationsQuery(store)))!.Page.Items.Single(o => o.NameId == clinic).Contacts);
        Assert.False(Names(LastRow(nameof(GetLocationOrganizationsQuery)), juvenile));
        ActAs(UserA, AgencyA);
        ActWith(Everything);

        // An organization whose secondary location is the store is there; one merged into another record is not, nor the
        // record it was merged into, which kept its own premises (the merge chose no field).
        var annex = await OrganizationAsync("Walgreens Annex", OrganizationTypes.Business);
        await using (var db = CreateDb())
        {
            await db.Names.Where(n => n.Id == annex).ExecuteUpdateAsync(u => u.SetProperty(n => n.SecondaryLocationId, (Guid?)store));
            await db.NameReadModels.Where(n => n.Id == annex).ExecuteUpdateAsync(u => u.SetProperty(n => n.SecondaryLocationId, (Guid?)store));
        }
        var survivor = await OrganizationAsync("Walgreens Pharmacy", premises: await CreateLocationAsync("Elm St", "Plano"));
        var merged = await OrganizationAsync("Walgreens #4412", premises: store);
        await Send(new MergeNamesCommand(survivor, merged, [], "Same store"));
        var ids = (await Send(new GetLocationOrganizationsQuery(store)))!.Page.Items.Select(o => o.NameId).ToHashSet();
        Assert.Equal(new HashSet<Guid> { annex, clinic, pharmacy }, ids);

        // A reader who may not read names gets an empty page, and a location that is not there is null.
        ActWith(Everything.Where(p => p != Permissions.NameRead).ToHashSet());
        Assert.Empty((await Send(new GetLocationOrganizationsQuery(store)))!.Page.Items);
        Assert.Null(await Send(new GetLocationOrganizationsQuery(Guid.NewGuid())));
    }
}
