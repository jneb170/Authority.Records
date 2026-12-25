using System.Globalization;
using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// How long a field contact is kept (roadmap 1.17, PR 6a; D17 and D19), through the real pipeline on SQLite: an expired one is on no list,
/// search, section, export or count for anyone and only the retention queue has it; a report, a hold and a court order each keep it; the
/// agency's periods act at once; and nothing is removed. The clock is the harness's (<see cref="MasterIndexHarness.ContactsJudgedAtUtc"/>):
/// the contacts are of 14 July 2026, so their 36 months end on 14 July 2029 and a juvenile's 12 on 14 July 2027.
/// </summary>
public sealed class FieldContactRetentionTests : FieldContactHarness
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateOnly LastDay = new(2029, 7, 14);
    private static readonly DateOnly JuvenileLastDay = new(2027, 7, 14);
    private readonly CapturingAuditWriter _audit = new();

    public FieldContactRetentionTests()
    {
        UserNames[Clerk] = "Rita Records";
        UserAgencies[Clerk] = AgencyA;
        UserRoles[Clerk] = RoleNames.Records;
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    /// <summary>Makes it noon on <paramref name="day"/> in the agency's time zone.</summary>
    private void ItIs(DateOnly day) => ContactsJudgedAtUtc = day.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc);

    private Task<FieldContactDto?> ViewAsync(Guid id) => Send(new GetFieldContactByIdQuery(id));

    private async Task<FieldContactRetentionQueueDto> QueueAsync(FieldContactRetentionView view = FieldContactRetentionView.Expired, int page = 1, int size = 25) =>
        await Send(new GetFieldContactRetentionQueueQuery(view, page, size));

    private async Task<List<Guid>> QueuedAsync(FieldContactRetentionView view = FieldContactRetentionView.Expired) =>
        (await QueueAsync(view)).Contacts.Items.Select(r => r.Contact.Id).ToList();

    private Task<FieldContactHoldSavedDto> HoldAsync(Guid contactId, DateOnly reviewOn, string reason = "Named in an open appeal") =>
        Send(new PlaceFieldContactHoldCommand(contactId, reason, reviewOn));

    private async Task<bool> IsShownAsync(Guid id) => await ViewAsync(id) is not null;

    private async Task SetPeriodAsync(string key, int months)
    {
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(key, months.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>A detention of a named person with a vehicle, submitted and not reviewed, and another of the same person that stays.</summary>
    private async Task<(FieldContactSavedDto Contact, Guid Person, Guid Namesake, Guid Vehicle, Guid Place)> ContactAsync()
    {
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var namesake = await CreateNameAsync("Sample", "Jordana", dob: new DateTime(1991, 3, 3));
        var vehicle = await VehicleAsync();
        var entry = await EntryAsync(FieldContactKind.Detention, Basis, Named(person)) with { Vehicles = [new() { VehicleId = vehicle }] };
        return (await SubmittedAsync(entry), person, namesake, vehicle, entry.LocationId!.Value);
    }

    /// <summary>Where the contact is found by the user acting, by the name of each surface that has it; the ones they may not ask are left out.</summary>
    private async Task<List<string>> SurfacesAsync(FieldContactSavedDto contact, Guid person, Guid namesake, Guid vehicle, Guid place)
    {
        var found = new List<string>();
        async Task Ask(string surface, Func<Task<bool>> has)
        {
            try
            {
                if (await has())
                    found.Add(surface);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        long first, second;
        await using (var db = CreateDb())
            (first, second) = ((await db.Names.SingleAsync(n => n.Id == person)).RecordNumber, (await db.Names.SingleAsync(n => n.Id == namesake)).RecordNumber);

        await Ask("view", () => IsShownAsync(contact.Id));
        await Ask("by number", async () => await Send(new GetFieldContactByRecordNumberQuery(contact.RecordNumber)) is not null);
        await Ask("lock", async () => await Send(new GetFieldContactLockQuery(contact.Id)) is not null);
        await Ask("list", async () => (await Send(new GetFieldContactsPageQuery())).TotalCount > 0);
        await Ask("review queue", async () => (await Send(new GetFieldContactReviewQueueQuery())).TotalCount > 0);
        await Ask("export", async () => Encoding.UTF8.GetString(
            (await Send(new ExportFieldContactListCommand(new GetFieldContactsPageQuery()))).Content).Contains("Sample", StringComparison.Ordinal));
        foreach (var (surface, query) in new (string, SearchFieldContactsQuery)[]
                 {
                     ("search by person", new(NameId: person)), ("search by name", new(Name: "Sample")), ("search by plate", new(PlatePattern: "ABC1234")),
                     ("search by vehicle", new(VehicleId: vehicle)), ("search by place", new(LocationId: place)), ("search by address", new(AddressContains: "Main")),
                     ("search by name and day", new(Name: "Sample", From: new DateOnly(2026, 7, 14), To: new DateOnly(2026, 7, 14))),
                 })
            await Ask(surface, async () => (await Send(query)).TotalCount > 0);
        await Ask("name's section", async () => (await Send(new GetFieldContactsForNameQuery(person))) is { } s && (s.Contacts.TotalCount > 0 || s.Withheld));
        await Ask("vehicle's section", async () => (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!.TotalCount > 0);
        await Ask("place's section", async () => (await Send(new GetFieldContactsForLocationQuery(place)))!.TotalCount > 0);
        await Ask("search box", async () => (await Send(new SearchAllQuery(contact.RecordNumber.ToString(CultureInfo.InvariantCulture))))
            .Groups.Any(g => g.Kind == SearchKinds.FieldContact));
        await Ask("name's links", async () => (await Send(new GetNameLinksQuery(person))).Any(l => l.RecordType == NameLinkRecordTypes.FieldContactPerson));
        await Ask("merge preview", async () => (await Send(new GetNameMergePreviewQuery(first, second)))!.First.FieldContacts is > 0);
        return found;
    }

    // ---- Expired: nowhere but the retention queue ----

    [Fact]
    public async Task An_expired_contact_is_on_no_surface_for_anyone_and_nothing_of_it_is_removed()
    {
        var (contact, person, namesake, vehicle, place) = await ContactAsync();
        // Everybody who reads contacts, with what the surfaces ask besides.
        var readers = new (string Who, Action Act)[]
        {
            ("its author", () => { As(Officer); ActWith(With(RoleNames.Officer, Permissions.NameMerge)); }),
            ("a reviewer", () => { As(Supervisor); ActWith(With(RoleNames.Supervisor, Permissions.NameMerge)); }),
            ("who manages retention", () => { As(Clerk); ActWith(With(RoleNames.Records, Permissions.NameMerge, Permissions.FieldContactReview, Permissions.FieldContactDelete)); }),
            ("an analyst", () => { As(Analyst); ActWith(With(RoleNames.Analyst, Permissions.NameMerge)); }),
        };

        ItIs(LastDay);
        foreach (var (who, act) in readers)
        {
            act();
            var shown = await SurfacesAsync(contact, person, namesake, vehicle, place);
            Assert.True(shown.Count >= 17, $"{who} finds it only on: {string.Join(", ", shown)}");
        }
        As(Clerk);
        Assert.Empty(await QueuedAsync());

        ItIs(LastDay.AddDays(1));
        foreach (var (who, act) in readers)
        {
            act();
            var shown = await SurfacesAsync(contact, person, namesake, vehicle, place);
            Assert.True(shown.Count == 0, $"{who} still finds it on: {string.Join(", ", shown)}");
        }
        As(Clerk);
        Assert.Equal([contact.Id], await QueuedAsync());

        var stored = await StoredAsync(contact.Id);
        Assert.False(stored.IsDeleted);
        Assert.Equal(person, Assert.Single(stored.Persons).NameId);
    }

    [Fact]
    public async Task Nothing_is_done_to_an_expired_contact_but_to_hold_it()
    {
        var contact = (await ContactAsync()).Contact;
        ItIs(LastDay.AddDays(1));
        As(Officer);
        await NotFoundAsync(() => Send(new AcquireFieldContactLockCommand(contact.Id)));
        await NotFoundAsync(async () => await Send(new UpdateFieldContactCommand(contact.Id, await AsItIsAsync(contact.Id), "Late")));
        await NotFoundAsync(() => Send(new LinkFieldContactCommand(contact.Id, InvolvementOwnerTypes.Incident, Guid.NewGuid(), "Late")));
        As(Supervisor);
        await NotFoundAsync(() => Send(new ReviewFieldContactCommand(contact.Id)));
        await NotFoundAsync(() => Send(new SoftDeleteFieldContactCommand(contact.Id, "Late")));
        await NotFoundAsync(() => Send(new RestoreFieldContactCommand(contact.Id)));
    }

    /// <summary>A refusal by scope says that the record is there, so one who may write only their own contacts is told "not found" as well.</summary>
    [Fact]
    public async Task Who_writes_only_their_own_contacts_is_not_told_that_an_expired_one_exists()
    {
        As(Officer);
        var stop = await StoredAsync(await DraftStopAsync());
        As(Colleague);
        var citation = await CitationAsync();
        ActWith(With(RoleNames.Officer), new Dictionary<string, PermissionScope> { [Permissions.FieldContactWrite] = PermissionScope.Own });
        Task ById(Guid id) => Send(new AcquireFieldContactLockCommand(id));
        Task ByNumber(long number) => Send(new LinkStopContactCommand(InvolvementOwnerTypes.Citation, citation, number));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ById(stop.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ByNumber(stop.RecordNumber));

        ItIs(LastDay.AddDays(1));
        async Task<string> RefusalAsync(Func<Task> act) => (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message;
        Assert.Equal(await RefusalAsync(() => ById(Guid.NewGuid())), await RefusalAsync(() => ById(stop.Id)));
        Assert.Equal(await RefusalAsync(() => ByNumber(987_654)), await RefusalAsync(() => ByNumber(stop.RecordNumber)));
    }

    [Fact]
    public async Task The_queue_lists_the_oldest_first_with_when_each_period_ended_deleted_ones_among_them()
    {
        As(Officer);
        var later = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(10) });
        var first = await CreateAsync();
        var kept = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(40) });
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(first.Id, "Entered twice"));

        As(Clerk);
        ItIs(LastDay.AddDays(20));
        var queue = await QueueAsync();
        Assert.Equal([(first.Id, LastDay), (later.Id, LastDay.AddDays(10))], queue.Contacts.Items.Select(r => (r.Contact.Id, r.PeriodEndsOn)));
        Assert.Equal((2, 0), (queue.Contacts.TotalCount, queue.RestrictedCount));
        Assert.All(queue.Contacts.Items, r => Assert.Null(r.Hold));
        Assert.Equal([later.Id], (await QueueAsync(page: 2, size: 1)).Contacts.Items.Select(r => r.Contact.Id));
        Assert.Equal([first.Id, later.Id], _audit.Entries.Last(e => e.RequestName == nameof(GetFieldContactRetentionQueueQuery) && e.Subjects.Count == 2)
            .Subjects.Select(s => s.RecordId!.Value));

        // The queue opens the ones on it, with nothing to do to them, and no other.
        var view = (await Send(new GetFieldContactForRetentionQuery(first.Id)))!;
        Assert.Equal((true, true, true, LastDay), (view.IsDeleted, view.Retention!.IsExpired, view.Retention.PeriodIsPast, view.Retention.PeriodEndsOn));
        Assert.Equal(new FieldContactStepsDto(), view.Steps);
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(kept.Id)));
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task Only_who_manages_retention_opens_the_queue_or_places_a_hold()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        foreach (var user in new[] { Officer, Supervisor, Analyst })
        {
            As(user);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => QueueAsync());
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactForRetentionQuery(contact.Id)));
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => HoldAsync(contact.Id, LastDay.AddDays(30)));
        }

        // Another agency's has a queue of its own.
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        Assert.Empty(await QueuedAsync());
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(contact.Id)));
        await NotFoundAsync(() => HoldAsync(contact.Id, LastDay.AddDays(30)));
    }

    [Fact]
    public async Task An_expired_contact_restricted_from_the_reader_is_counted_and_not_shown()
    {
        var plain = await CreateAsync();
        var sensitive = await CreateAsync();
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedSensitive));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, sensitive.Id, RestrictionCategories.Sensitive, "Informant."));
        ItIs(LastDay.AddDays(1));

        As(Clerk);
        ActWith(Without(RoleNames.Records, Permissions.RestrictedSensitive));
        var queue = await QueueAsync();
        Assert.Equal([plain.Id], queue.Contacts.Items.Select(r => r.Contact.Id));
        Assert.Equal((1, 1), (queue.Contacts.TotalCount, queue.RestrictedCount));
        Assert.DoesNotContain(sensitive.Id.ToString(), JsonSerializer.Serialize(queue), StringComparison.OrdinalIgnoreCase);
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(sensitive.Id)));
        await NotFoundAsync(() => HoldAsync(sensitive.Id, LastDay.AddDays(30)));

        ActWith(With(RoleNames.Records, Permissions.RestrictedSensitive));
        queue = await QueueAsync();
        Assert.Equal((2, 0), (queue.Contacts.TotalCount, queue.RestrictedCount));
    }

    // ---- What keeps one ----

    [Fact]
    public async Task A_contact_tied_to_a_report_is_kept_until_the_report_is_deleted_and_again_when_it_is_restored()
    {
        As(Supervisor);
        var incident = await CreateIncidentAsync(open: false);
        As(Officer);
        var contact = await CreateAsync();
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);
        ItIs(LastDay.AddYears(4));

        As(Clerk);
        var retention = (await ViewAsync(contact.Id))!.Retention!;
        Assert.Equal((true, false, true), (retention.PeriodIsPast, retention.IsExpired, retention.KeptOtherwise));
        Assert.Empty(await QueuedAsync());

        ActInRole(RoleNames.Admin);
        await Send(new SoftDeleteIncidentCommand(incident));
        Assert.False(await IsShownAsync(contact.Id));
        Assert.Equal([contact.Id], await QueuedAsync());

        await Send(new RestoreIncidentCommand(incident));
        Assert.True(await IsShownAsync(contact.Id));
        Assert.Empty(await QueuedAsync());
    }

    /// <summary>A mark that closes the contact to whoever has it open takes the lock from them; one they still see it past, as a report keeps it, does not.</summary>
    [Fact]
    public async Task A_mark_on_a_kept_contact_leaves_the_lock_with_a_holder_who_still_sees_it()
    {
        As(Officer);
        var contact = await CreateAsync();
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, await CreateIncidentAsync());
        ItIs(LastDay.AddDays(1));
        As(SecondSupervisor);
        await Send(new AcquireFieldContactLockCommand(contact.Id));

        As(Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, "Informant."));

        Assert.Equal(SecondSupervisor, (await StoredAsync(contact.Id)).LockedByUserId);
        Assert.DoesNotContain(await ChangeRowsAsync(contact.Id), r => r.EventType == "RecordLockReleased");
        As(SecondSupervisor);
        Assert.True(await IsShownAsync(contact.Id));
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Citation)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    public async Task A_contact_tied_to_a_citation_or_an_arrest_is_kept_whether_or_not_the_reader_sees_that(string type)
    {
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var contact = await CreateAsync(Named(person));
        var record = type == InvolvementOwnerTypes.Citation ? await CitationAsync() : await ArrestAsync(person);
        await LinkAsync(contact.Id, type, record);
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedSensitive));
        await Send(new RestrictRecordCommand(type, record, RestrictionCategories.Sensitive, "Informant."));

        ItIs(LastDay.AddYears(4));
        As(Officer);
        Assert.True(await IsShownAsync(contact.Id));
        As(Clerk);
        ActWith(Without(RoleNames.Records, Permissions.RestrictedSensitive));
        Assert.True((await ViewAsync(contact.Id))!.Retention!.KeptOtherwise);

        // Taken off it, the contact goes with its period, open as it is.
        As(Officer);
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        await Send(new UnlinkFieldContactCommand(contact.Id, type, record, "Wrong contact"));
        Assert.False(await IsShownAsync(contact.Id));
    }

    [Fact]
    public async Task A_hold_brings_an_expired_contact_back_until_its_review_date_is_past()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        var reviewOn = LastDay.AddDays(61);
        As(Clerk);
        var saved = await HoldAsync(contact.Id, reviewOn);
        Assert.False(saved.IsExpired);

        var retention = (await ViewAsync(contact.Id))!.Retention!;
        Assert.Equal((true, false, false), (retention.PeriodIsPast, retention.IsExpired, retention.KeptOtherwise));
        var hold = Assert.Single(retention.Holds);
        Assert.Equal((saved.HoldId, reviewOn, true, "Named in an open appeal", "Rita Records"), (hold.Id, hold.ReviewOn, hold.IsInForce, hold.Reason, hold.PlacedBy));
        Assert.Empty(await QueuedAsync());
        Assert.Equal([contact.Id], await QueuedAsync(FieldContactRetentionView.Held));
        // Its officer has it again, and is told nothing of its retention.
        As(Officer);
        Assert.Null((await ViewAsync(contact.Id))!.Retention);

        ItIs(reviewOn);
        Assert.True(await IsShownAsync(contact.Id));
        ItIs(reviewOn.AddDays(1));
        Assert.False(await IsShownAsync(contact.Id));

        // The queue shows the hold that ran out, so that somebody decides whether it needs another.
        As(Clerk);
        var row = Assert.Single((await QueueAsync()).Contacts.Items);
        Assert.Equal((contact.Id, saved.HoldId, false), (row.Contact.Id, row.Hold!.Id, row.Hold.IsInForce));
        Assert.Empty(await QueuedAsync(FieldContactRetentionView.Held));
    }

    [Fact]
    public async Task Held_contacts_are_listed_by_the_review_date_of_the_hold_that_lasts_longest()
    {
        var soon = await CreateAsync();
        var late = await CreateAsync();
        var lapsed = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(100) });
        await CreateAsync(); // never held
        As(Clerk);
        ItIs(LastDay);
        await HoldAsync(late.Id, LastDay.AddDays(5));
        var decides = await HoldAsync(late.Id, LastDay.AddDays(200), "Pending audit");
        await HoldAsync(soon.Id, LastDay.AddDays(60));
        await HoldAsync(lapsed.Id, LastDay.AddDays(10));

        ItIs(LastDay.AddDays(30));
        var held = (await QueueAsync(FieldContactRetentionView.Held)).Contacts.Items;
        // The one whose hold is over but whose period is not leads: it wants a decision.
        Assert.Equal([(lapsed.Id, false), (soon.Id, true), (late.Id, true)], held.Select(r => (r.Contact.Id, r.Hold!.IsInForce)));
        Assert.Equal((decides.HoldId, "Pending audit"), (held[2].Hold!.Id, held[2].Hold!.Reason));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_court_order_covers_does_not_expire(bool isSealed)
    {
        var contact = await CreateAsync();
        if (isSealed)
            await SealAsync(RestrictableRecordTypes.FieldContact, contact.Id);
        else
            await HoldForCourtOrderAsync(RestrictableRecordTypes.FieldContact, contact.Id);
        ItIs(LastDay.AddYears(4));

        // Neither on the queue nor counted as one that is hidden, whatever the reader holds.
        As(Clerk);
        ActWith(new HashSet<string>(Permissions.All));
        var queue = await QueueAsync();
        Assert.Equal((0, 0), (queue.Contacts.TotalCount, queue.RestrictedCount));
        // Nor is a correction of its time refused as one that would expire it.
        As(Officer);
        ActWith(new HashSet<string>(Permissions.All));
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { ContactedAt = ContactedAt.AddMinutes(5) });
        As(Clerk);
        queue = await QueueAsync();
        Assert.Equal((0, 0), (queue.Contacts.TotalCount, queue.RestrictedCount));
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(contact.Id)));
    }

    // ---- The agency's periods ----

    [Fact]
    public async Task A_changed_period_acts_at_once_on_the_contacts_already_there()
    {
        var contact = await CreateAsync();
        ItIs(new DateOnly(2027, 12, 1));
        Assert.True(await IsShownAsync(contact.Id));

        await SetPeriodAsync(ConfigurationKeys.FieldContactRetentionMonths, 12);
        As(Officer);
        Assert.False(await IsShownAsync(contact.Id));
        As(Clerk);
        Assert.Equal(new DateOnly(2027, 7, 14), Assert.Single((await QueueAsync()).Contacts.Items).PeriodEndsOn);

        await SetPeriodAsync(ConfigurationKeys.FieldContactRetentionMonths, 60);
        ItIs(new DateOnly(2031, 7, 14));
        As(Officer);
        Assert.True(await IsShownAsync(contact.Id));
    }

    [Fact]
    public async Task A_juveniles_contact_expires_after_the_shorter_period()
    {
        As(Officer);
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 3, 3));
        var contact = await CreateAsync(Named(child));
        var adult = await CreateAsync();
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));

        ItIs(JuvenileLastDay);
        Assert.True(await IsShownAsync(contact.Id));
        As(Clerk);
        Assert.Equal(JuvenileLastDay, (await ViewAsync(contact.Id))!.Retention!.PeriodEndsOn);

        ItIs(JuvenileLastDay.AddDays(1));
        As(Officer);
        Assert.False(await IsShownAsync(contact.Id));
        Assert.True(await IsShownAsync(adult.Id));
        As(Clerk);
        var row = Assert.Single((await QueueAsync()).Contacts.Items);
        Assert.Equal((contact.Id, JuvenileLastDay), (row.Contact.Id, row.PeriodEndsOn));
        // Who may not open a juvenile's is told that there is one.
        ActWith(Without(RoleNames.Records, Permissions.RestrictedJuvenile));
        var queue = await QueueAsync();
        Assert.Equal((0, 1), (queue.Contacts.TotalCount, queue.RestrictedCount));
    }

    /// <summary>Who took over the lock on a contact and why is told to whoever lost it while the contact is on their screens, not after.</summary>
    [Fact]
    public async Task Who_took_the_lock_over_is_not_told_of_an_expired_contact()
    {
        As(Officer);
        var contact = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        As(Supervisor);
        ActInRole(RoleNames.Supervisor);
        await Send(new TakeOverFieldContactLockCommand(contact.Id, "Shift change"));
        As(Officer);
        ItIs(LastDay);
        Assert.Equal("Shift change", (await Send(new GetLockTakeoverNoticeQuery(contact.Id)))?.Reason);
        ItIs(LastDay.AddDays(1));
        Assert.Null(await Send(new GetLockTakeoverNoticeQuery(contact.Id)));
    }

    // ---- The names on them (1.3 D15) ----

    /// <summary>What the user acting finds of a name: by its id, in the index, and the contacts on its page.</summary>
    private async Task<(bool ById, bool Listed, bool Contacts)> NameSeenAsync(Guid nameId) =>
        (await Send(new GetNameByIdQuery(nameId)) is not null,
         (await Send(new GetNamesPageQuery(PageSize: 200))).Items.Any(n => n.Id == nameId),
         await Send(new GetFieldContactsForNameQuery(nameId)) is not null);

    /// <summary>
    /// A child whose only record is a contact is shown to whoever may see that contact. Expired, it is shown to nobody, and so opens the name
    /// no more than a deleted one does, or its author would keep the child's name for good and learn from it that there was a contact.
    /// </summary>
    [Fact]
    public async Task A_childs_name_closes_with_the_contact_that_opened_it()
    {
        As(Officer);
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 3, 3));
        var contact = await CreateAsync(Named(child));
        void AsAuthor()
        {
            As(Officer);
            ActWith(Without(RoleNames.Officer, Permissions.RestrictedJuvenile));
        }
        AsAuthor();
        ItIs(JuvenileLastDay);
        Assert.Equal((true, true, true), await NameSeenAsync(child));
        ItIs(JuvenileLastDay.AddDays(1));
        Assert.Equal((false, false, false), await NameSeenAsync(child));

        // Whoever sees every juvenile's records still finds the name; and the hold that brings the contact back brings it to its author.
        As(Clerk);
        Assert.Equal((true, true, true), await NameSeenAsync(child));
        var hold = await HoldAsync(contact.Id, JuvenileLastDay.AddDays(31));
        AsAuthor();
        Assert.Equal((true, true, true), await NameSeenAsync(child));
        ItIs(JuvenileLastDay.AddDays(32));
        Assert.Equal((false, false, false), await NameSeenAsync(child));

        // The author who also manages retention is shown the contact in the queue, and so who is on it.
        ActWith(With(RoleNames.Officer, Permissions.FieldContactManage));
        Assert.Equal([contact.Id], await QueuedAsync());
        Assert.Equal((true, true, true), await NameSeenAsync(child));

        As(Clerk);
        await Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, "Over"));
        AsAuthor();
        Assert.Equal((false, false, false), await NameSeenAsync(child));
    }

    /// <summary>
    /// A name on a report closed to the reader and on a contact that is not: open to them by the contact, until it expires. And a name on an
    /// expired contact alone, which no mark closes to them, stays as open as one on a deleted contact.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expired_contact_opens_a_name_no_more_than_a_deleted_one(bool deleted)
    {
        As(Supervisor);
        var restricting = With(RoleNames.Supervisor, Permissions.RestrictedSensitive, Permissions.RestrictedInternal);
        ActWith(restricting);
        var (both, alone) = (await CreateNameAsync("Marlow", "Dexter", dob: new DateTime(1980, 1, 1)), await CreateNameAsync("Marlow", "Desmond", dob: new DateTime(1981, 1, 1)));
        var incident = await CreateIncidentAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, both, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident, RestrictionCategories.Sensitive, "Informant."));
        foreach (var name in new[] { both, alone })
        {
            var contact = await CreateAsync(Named(name));
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Internal, "Complaint."));
            if (deleted)
                await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));
        }

        void AsColleague() // who may open what is Internal, and nothing Sensitive
        {
            As(Colleague);
            ActWith(With(RoleNames.Officer, Permissions.RestrictedInternal));
        }
        AsColleague();
        Assert.Equal(!deleted, (await NameSeenAsync(both)).Listed);
        ItIs(LastDay.AddDays(1));
        Assert.Equal((false, false, false), await NameSeenAsync(both));
        Assert.Equal((true, true, true), await NameSeenAsync(alone));
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedInternal, Permissions.RestrictedSensitive));
        Assert.Equal((false, false, false), await NameSeenAsync(alone));
    }

    [Fact]
    public async Task A_contact_dated_before_the_period_is_refused_when_it_is_entered_or_its_time_is_changed()
    {
        ItIs(new DateOnly(2026, 12, 1)); // 36 months back is 1 December 2023
        var day = new DateTimeOffset(2023, 12, 1, 0, 0, 0, TimeSpan.FromHours(-6));
        var early = await EntryAsync() with { ContactedAt = day.AddMinutes(-1) };
        const string refusal = "The contact's date is before the time the agency keeps field contacts for. Check the year.";
        Assert.Equal(refusal, (await Assert.ThrowsAsync<DomainException>(() => CreateAsync(early))).Message);
        var contact = await CreateAsync(early with { ContactedAt = day });
        Assert.True(await IsShownAsync(contact.Id));
        Assert.Equal(refusal, (await Assert.ThrowsAsync<DomainException>(() => SaveAsync(contact.Id, early))).Message);
    }

    // ---- Holds ----

    [Fact]
    public async Task A_released_hold_lets_an_expired_contact_go_and_both_are_told_in_its_trail_without_the_reasons_words()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        var before = (await StoredAsync(contact.Id)).Version;
        var hold = await HoldAsync(contact.Id, LastDay.AddDays(90), "Named in an open appeal");
        var placed = (await StoredAsync(contact.Id)).Version;
        Assert.NotEqual(before, placed); // so a hold and a disposal made at once are not both saved

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ReleaseFieldContactHoldCommand(contact.Id, Guid.NewGuid(), "Dismissed")));
        var released = await Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, "The appeal was dismissed"));
        Assert.True(released.IsExpired);
        Assert.NotEqual(placed, (await StoredAsync(contact.Id)).Version);
        await RefusedAsync(FieldContact.HoldCode, () => Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, "Again")));

        var view = (await Send(new GetFieldContactForRetentionQuery(contact.Id)))!;
        var shown = Assert.Single(view.Retention!.Holds);
        Assert.Equal((false, "The appeal was dismissed", "Rita Records"), (shown.IsInForce, shown.ReleaseReason, shown.ReleasedBy));

        var rows = (await ChangeRowsAsync(contact.Id)).TakeLast(2).ToList();
        Assert.Equal(["Field contact put on hold until 2029-10-12.", "Hold on a field contact released."], rows.Select(r => r.Message));
        Assert.All(_audit.Entries.Where(e => e.RequestName is nameof(PlaceFieldContactHoldCommand) or nameof(ReleaseFieldContactHoldCommand)),
            e => Assert.DoesNotContain("appeal", JsonSerializer.Serialize(e), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_hold_asks_for_a_reason_and_a_review_date_within_twelve_months()
    {
        var contact = await CreateAsync();
        As(Clerk);
        ItIs(LastDay);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => HoldAsync(contact.Id, LastDay.AddDays(1), " "));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => HoldAsync(contact.Id, default));
        await RefusedAsync(FieldContact.HoldCode, () => HoldAsync(contact.Id, LastDay.AddDays(-1)));
        await RefusedAsync(FieldContact.HoldCode, () => HoldAsync(contact.Id, LastDay.AddMonths(12).AddDays(1)));
        var hold = await HoldAsync(contact.Id, LastDay.AddMonths(12));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, "")));
    }

    [Fact]
    public async Task A_hold_is_placed_while_somebody_has_the_contact_open_and_on_a_deleted_one()
    {
        var open = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(open.Id));
        var deleted = await CreateAsync();
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(deleted.Id, "Entered twice"));

        As(Clerk);
        await HoldAsync(open.Id, new DateOnly(2027, 1, 15));
        ItIs(LastDay.AddDays(1));
        await HoldAsync(deleted.Id, LastDay.AddDays(30));
        Assert.DoesNotContain(deleted.Id, await QueuedAsync());
    }

    /// <summary>
    /// Who manages retention may not see deleted contacts, nor all of the agency's: the queue has their holds all the same, or one placed by
    /// mistake could not be released until its review date.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_contact_on_hold_that_the_holder_sees_nowhere_else_is_opened_from_the_queue_and_let_go(bool outOfScope)
    {
        void AsHolder()
        {
            As(Clerk);
            Assert.DoesNotContain(Permissions.FieldContactDelete, RolePermissions.For(RoleNames.Records));
            if (outOfScope)
                ActWith(With(RoleNames.Records), new Dictionary<string, PermissionScope> { [Permissions.FieldContactRead] = PermissionScope.Own });
        }
        var contact = await CreateAsync();
        var recent = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(100) });
        As(Clerk);
        await HoldAsync(recent.Id, new DateOnly(2027, 1, 15));
        if (!outOfScope)
        {
            As(Supervisor);
            await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));
            await Send(new SoftDeleteFieldContactCommand(recent.Id, "Entered twice"));
        }

        ItIs(LastDay.AddDays(1));
        AsHolder();
        var saved = await HoldAsync(contact.Id, LastDay.AddDays(30));
        Assert.False(saved.IsExpired);
        Assert.Empty(await QueuedAsync());
        // The other is within its period, and its hold is over: that asks for a decision too.
        Assert.Equal([recent.Id, contact.Id], await QueuedAsync(FieldContactRetentionView.Held));
        Assert.False(await IsShownAsync(contact.Id));
        var view = (await Send(new GetFieldContactForRetentionQuery(contact.Id)))!;
        Assert.Equal((!outOfScope, false, saved.HoldId), (view.IsDeleted, view.Retention!.IsExpired, Assert.Single(view.Retention.Holds).Id));
        Assert.Equal(new FieldContactStepsDto(), view.Steps);

        // Nobody else is let past what they may see by it.
        As(Officer);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactForRetentionQuery(contact.Id)));
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        Assert.Empty(await QueuedAsync(FieldContactRetentionView.Held));
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(contact.Id)));
        await NotFoundAsync(() => Send(new ReleaseFieldContactHoldCommand(contact.Id, saved.HoldId, "Not ours")));

        AsHolder();
        Assert.True((await Send(new ReleaseFieldContactHoldCommand(contact.Id, saved.HoldId, "Placed by mistake"))).IsExpired);
        Assert.Equal([contact.Id], await QueuedAsync());
        Assert.Equal([recent.Id], await QueuedAsync(FieldContactRetentionView.Held));
    }

    /// <summary>Placing or releasing a hold is no part in the contact, so it opens nothing to whoever did it once the contact is restricted.</summary>
    [Fact]
    public async Task A_contact_on_hold_that_is_restricted_later_is_closed_to_who_held_it()
    {
        var contact = await CreateAsync();
        As(Clerk);
        await Send(new ReleaseFieldContactHoldCommand(contact.Id, (await HoldAsync(contact.Id, new DateOnly(2027, 1, 15))).HoldId, "Dismissed"));
        var hold = await HoldAsync(contact.Id, new DateOnly(2027, 1, 15));
        await using (var db = CreateDb())
        {
            Assert.Equal([Officer], (await db.RecordAccessGrants.IgnoreQueryFilters().Where(g => g.RecordId == contact.Id).Select(g => g.UserId).ToListAsync()).Distinct());
            Assert.NotEqual(Clerk, (await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == contact.Id)).ModifiedBy);
        }
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedSensitive));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, "Informant."));

        As(Clerk);
        ActWith(Without(RoleNames.Records, Permissions.RestrictedSensitive));
        Assert.Empty(await QueuedAsync(FieldContactRetentionView.Held));
        Assert.Null(await Send(new GetFieldContactForRetentionQuery(contact.Id)));
        await NotFoundAsync(() => Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, "Dismissed")));
    }

    [Theory]
    [InlineData(FieldContactRetentionView.Expired)]
    [InlineData(FieldContactRetentionView.Held)]
    public async Task A_lock_that_ran_out_is_not_shown_as_held_in_the_queue(FieldContactRetentionView view)
    {
        var contact = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        As(Clerk);
        if (view == FieldContactRetentionView.Held)
            await HoldAsync(contact.Id, new DateOnly(2027, 1, 15));
        else
            ItIs(LastDay.AddDays(1));
        Assert.True(Assert.Single((await QueueAsync(view)).Contacts.Items).Contact.IsLocked);

        await using (var db = CreateDb())
            await db.FieldContacts.IgnoreQueryFilters().Where(c => c.Id == contact.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LockedAtUtc, DateTime.UtcNow.AddDays(-1)));
        var row = Assert.Single((await QueueAsync(view)).Contacts.Items);
        Assert.Equal((false, null, view == FieldContactRetentionView.Held), (row.Contact.IsLocked, row.Contact.LockedByUserId, row.Hold is not null));
    }

    [Fact]
    public async Task A_victims_pseudonym_stands_in_the_reasons_of_a_hold_too()
    {
        var (contact, _, _, _, _) = await VictimAsync();
        As(Clerk);
        ActWith(With(RoleNames.Records, Permissions.RecordsPseudonym));
        await HoldAsync(contact, new DateOnly(2027, 1, 15), "Alma Pseudovictim asked for it");
        ActWith(Without(RoleNames.Records, Permissions.RecordsPseudonym));

        Assert.DoesNotContain("Pseudovictim", Assert.Single((await ViewAsync(contact))!.Retention!.Holds).Reason, StringComparison.OrdinalIgnoreCase);
        var row = Assert.Single((await QueueAsync(FieldContactRetentionView.Held)).Contacts.Items);
        Assert.DoesNotContain("Pseudovictim", JsonSerializer.Serialize(row), StringComparison.OrdinalIgnoreCase);
    }

    // ---- Its trail ----

    [Fact]
    public async Task The_audit_log_keeps_an_expired_contacts_rows_and_links_none_of_them_to_it()
    {
        var contact = await CreateAsync();
        async Task<List<AuditLogEntryDto>> RowsAsync()
        {
            ActAs(Clerk, AgencyA);
            ActInRole(RoleNames.Admin);
            return (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
                .Where(r => r.Message == "Field contact created.").ToList();
        }
        Assert.EndsWith($"/{contact.RecordNumber}", Assert.Single(await RowsAsync()).NavigationUrl, StringComparison.Ordinal);
        ItIs(LastDay.AddDays(1));
        Assert.Null(Assert.Single(await RowsAsync()).NavigationUrl);
    }
}
