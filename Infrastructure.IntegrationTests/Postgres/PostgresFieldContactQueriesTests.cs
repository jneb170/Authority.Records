using System.Data.Common;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// What the field contact reads (roadmap 1.17, PR 4b) ask of PostgreSQL that the sweep over the demo's contacts does not: the
/// list and the review queue at each scope of the read and of the review, a reviewer's own contacts left out by each way one is
/// theirs, a report's contacts, the first person of each row, and the versions a change of a linked incident's pseudonyms moves.
/// </summary>
public sealed class PostgresFieldContactQueriesTests : IDisposable
{
    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();
    private static readonly Guid Author = Guid.NewGuid();

    private readonly PostgresTestDatabase? _database;

    public PostgresFieldContactQueriesTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    /// <summary>A detention submitted by <paramref name="submitter"/>, two people on it, its reporting officer named and its row written.</summary>
    private async Task<FieldContact> ContactAsync(
        Guid? unit, int daysAgo, Guid? author = null, Guid? submitter = null, Guid? officer = null, Guid? incident = null, Guid? arrest = null, Guid? citation = null,
        FieldContactPersonInput[]? persons = null, FieldContactVehicleInput[]? vehicles = null)
    {
        var (by, submits) = (author ?? Author, submitter ?? author ?? Author);
        // As the host saves: the contact's author is whoever is signed in.
        await using var app = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString)
                .AddInterceptors(new AuditInterceptor(new UserModificationContext(by))).Options,
            Tenant(), new TestDomainEventDispatcher());
        var place = new LocationFactory().Create(Database.TenantId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin");
        app.Locations.Add(place);
        app.LocationReadModels.Add(LocationReadModel.From(place));
        await app.SaveChangesAsync();
        var contact = TestFieldContacts.New(Database.TenantId, Database.AgencyId, place.Id, by, DateTime.UtcNow.Date.AddDays(-daysAgo).AddHours(10),
            // The vehicles come with the edit below, and with them who was in which.
            persons?.Select(p => p with { VehicleNumber = null }).ToArray()
                ?? [TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Companion), TestFieldContacts.Unidentified(50, 60)]);
        if (vehicles is not null)
        {
            contact.AcquireLock(new UserModificationContext(by), TimeSpan.FromMinutes(15));
            contact.Update(new FieldContactDetails
            {
                Kind = contact.Kind, ReasonId = contact.ReasonId, ContactedAt = AgencyLocalTime.FromUtc(contact.ContactedAtUtc, TimeZoneInfo.Utc), LocationId = place.Id, LegalBasis = contact.LegalBasis,
                Persons = persons!, Vehicles = vehicles,
            }, new FieldContactSubmitRules([], new HashSet<Guid>()), null, new UserModificationContext(by));
            contact.ReleaseLock(new UserModificationContext(by));
        }
        if (unit is { } owning)
            ((IUnitOwned)contact).StampOwningUnit(owning);
        var context = new UserModificationContext(submits);
        contact.AcquireLock(context, TimeSpan.FromMinutes(15));
        if (incident is { } linked)
            contact.AddLink(InvolvementOwnerTypes.Incident, linked, null, context);
        if (arrest is { } custody)
            contact.AddLink(InvolvementOwnerTypes.Arrest, custody, null, context);
        if (citation is { } issued)
            contact.AddLink(InvolvementOwnerTypes.Citation, issued, null, context);
        contact.Submit(new FieldContactSubmitRules([], new HashSet<Guid>()), context);
        contact.ReleaseLock(context);
        app.FieldContacts.Add(contact);
        app.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(contact), OfficerOfRecordRoles.Reporting, officer ?? by, "Oscar Officer", "101", 0, by, DateTime.UtcNow));
        await app.SaveChangesAsync();
        // This context dispatches no events, so the read-model row is written here, as the projection writes it.
        app.FieldContactReadModels.Add(FieldContactReadModel.From(contact));
        await app.SaveChangesAsync();
        return contact;
    }

    /// <summary>An arrest linked to <paramref name="incident"/>.</summary>
    private async Task<Guid> ArrestOnAsync(Guid incident)
    {
        await using var app = Database.CreateAppContext();
        var arrest = new ArrestFactory().Create(Database.TenantId, Database.AgencyId, null, DateTime.UtcNow.AddDays(-2), "AR-" + incident.ToString("N")[..6]);
        app.AddRange(arrest, new IncidentArrestLink(Database.TenantId, incident, arrest.Id, Author));
        await app.SaveChangesAsync();
        return arrest.Id;
    }

    /// <summary>A citation linked to <paramref name="incident"/>.</summary>
    private async Task<Guid> CitationOnAsync(Guid incident)
    {
        await using var app = Database.CreateAppContext();
        var citation = new Citation(Database.TenantId, Database.AgencyId, "Speeding", new DateTime(2026, 6, 1), "CT-" + incident.ToString("N")[..6]);
        app.AddRange(citation, new IncidentCitationLink(Database.TenantId, incident, citation.Id, Author));
        await app.SaveChangesAsync();
        return citation.Id;
    }

    /// <summary>Contacts are kept 36 months and a juvenile's 12, as by default; the ones here are days old where a test says no other.</summary>
    private static FieldContactCutoffs Cutoffs => new FieldContactRetention(36, 12, TimeZoneInfo.Utc).At(DateTime.UtcNow);

    private AppDbContext ContextFor(PermissionScope read, PermissionScope review, Guid? user = null, params string[] without) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        Tenant(), new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, user ?? Reviewer, p => !without.Contains(p), null,
            p => p == Permissions.FieldContactRead ? read : p == Permissions.FieldContactReview ? review : PermissionScope.Agency,
            // The reviewer works North, in a division that holds North and South.
            () => new ScopeUnits(true, [North], [North, South]),
            fieldContactCutoffs: () => Cutoffs)));

    private ReviewersTenant Tenant() => new(Database.TenantId, Database.AgencyId);

    private FieldContactListHandlers Handlers(AppDbContext db)
    {
        var user = new HoldsEverything();
        return new FieldContactListHandlers(db, Tenant(), user, new EveryModule(), new FieldContactPresenter(db, Tenant(), user, new NoUserNames()));
    }

    private FieldContactSearchHandlers SearchHandlers(AppDbContext db, params string[] without)
    {
        var user = new HoldsEverything(without);
        return new FieldContactSearchHandlers(db, Tenant(), user, new EveryModule(), new FieldContactPresenter(db, Tenant(), user, new NoUserNames()));
    }

    [PostgresFact]
    public async Task The_list_and_the_queue_follow_each_scope_and_leave_out_what_is_the_reviewers_own_on_postgres()
    {
        var inNorth = await ContactAsync(North, 2);
        var inSouth = await ContactAsync(South, 3);
        var written = await ContactAsync(North, 4, author: Reviewer, submitter: Author, officer: Author);
        var submitted = await ContactAsync(North, 5, submitter: Reviewer);
        var reporting = await ContactAsync(North, 6, officer: Reviewer);
        FieldContact[] all = [inNorth, inSouth, written, submitted, reporting];

        async Task<(List<Guid> Listed, List<Guid> Queued)> ReadAsync(PermissionScope read, PermissionScope review)
        {
            await using var db = ContextFor(read, review);
            var handlers = Handlers(db);
            return ((await handlers.Handle(new GetFieldContactsPageQuery(AwaitingReviewOnly: true), CancellationToken.None)).Items.Select(i => i.Id).ToList(),
                (await handlers.Handle(new GetFieldContactReviewQueueQuery(), CancellationToken.None)).Items.Select(i => i.Id).ToList());
        }

        var everything = await ReadAsync(PermissionScope.Agency, PermissionScope.Agency);
        Assert.Equal(all.Select(c => c.Id), everything.Listed); // newest first
        Assert.Equal([inNorth.Id, inSouth.Id], everything.Queued); // the longest waiting first
        Assert.Equal([inNorth.Id, inSouth.Id], (await ReadAsync(PermissionScope.Agency, PermissionScope.Division)).Queued);
        Assert.Equal([inNorth.Id], (await ReadAsync(PermissionScope.Agency, PermissionScope.Unit)).Queued);
        Assert.Empty((await ReadAsync(PermissionScope.Agency, PermissionScope.Own)).Queued);

        var unit = await ReadAsync(PermissionScope.Unit, PermissionScope.Agency);
        Assert.DoesNotContain(inSouth.Id, unit.Listed);
        Assert.Contains(inNorth.Id, unit.Listed);
        Assert.Equal([inNorth.Id], unit.Queued);

        await using var context = ContextFor(PermissionScope.Agency, PermissionScope.Agency);
        var row = (await Handlers(context).Handle(new GetFieldContactsPageQuery(ReportingOfficerUserId: Reviewer), CancellationToken.None)).Items.Single();
        Assert.Equal((reporting.Id, "Oscar Officer", FieldContactPersonRole.Companion), (row.Id, row.Officer, row.Person!.Role)); // the first person entered
    }

    /// <summary>
    /// The searches and the sections of PR 4c in each shape their SQL takes: people, vehicles and places joined in at each scope
    /// of the read, and a contact tied to an incident with a victim's pseudonym, or to an arrest or a citation on one, left out of a
    /// person's or a vehicle's results.
    /// </summary>
    [PostgresFact]
    public async Task Searches_and_sections_find_by_person_vehicle_and_place_and_leave_out_who_is_hidden_on_postgres()
    {
        var incident = Guid.NewGuid();
        Name NewName(string last, string first) => new(Database.TenantId, Database.AgencyId, NameTypes.Person, last, first, null, null, null,
            new DateTime(1990, 5, 20), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var (known, victim) = (NewName("O'SAMPLE", "JORDAN"), NewName("PSEUDOVICTIM", "ALMA"));
        var car = new Vehicle(Database.TenantId, Database.AgencyId, new VehicleDetails { MakeCode = "HOND" }, DateTime.UtcNow.Date);
        await using (var app = Database.CreateAppContext())
        {
            app.AddRange(known, victim, car);
            // As the projections write them: this context dispatches no events.
            app.NameReadModels.AddRange(NameReadModel.From(known, null), NameReadModel.From(victim, null));
            app.NameMatchKeyReadModels.AddRange(new[] { known, victim }.SelectMany(n => NameMatchKeyReadModel.KeysFor(n, NameMatchKeyTypes.None)));
            app.VictimPseudonyms.Add(VictimPseudonym.Record(Database.TenantId, Database.AgencyId, Guid.NewGuid(), InvolvementOwnerTypes.Incident, incident, victim.Id,
                "A.B.", VictimPseudonyms.StalkingRecordingIndecentAssault, null, new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 1),
                VictimPseudonyms.Texas, ["Pseudovictim", "Alma"], Author, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        FieldContactVehicleInput OnRecord(string plate) => new() { VehicleId = car.Id, Snapshot = ReportVehicleSnapshot.Of(car, null, Author), PlateNumber = plate };
        FieldContactPersonInput Named(Name name) => TestFieldContacts.Named(name, Author);
        var plain = await ContactAsync(North, 2, persons: [TestFieldContacts.Unidentified(30, 40), Named(known)],
            vehicles: [OnRecord("ABC1234") with { PlateStateCode = "TX" }]);
        var tied = await ContactAsync(South, 3, incident: incident, persons: [Named(victim), Named(known)], vehicles: [OnRecord("ABC1239")]);
        var untied = await ContactAsync(North, 4, persons: [Named(victim)]);
        var onArrest = await ContactAsync(South, 5, arrest: await ArrestOnAsync(incident), persons: [Named(victim)], vehicles: [OnRecord("ABC1238")]);
        var onCitation = await ContactAsync(South, 6, citation: await CitationOnAsync(incident), persons: [Named(victim)], vehicles: [OnRecord("ABC1237")]);

        async Task<List<Guid>> FindAsync(SearchFieldContactsQuery search, PermissionScope scope = PermissionScope.Agency, params string[] without)
        {
            await using var db = ContextFor(scope, PermissionScope.Agency);
            return (await SearchHandlers(db, without).Handle(search, CancellationToken.None)).Items.Select(i => i.Id).ToList();
        }
        const string pseudonym = Permissions.RecordsPseudonym;

        // Someone who may see the true names.
        Assert.Equal([plain.Id, tied.Id], await FindAsync(new(Name: "o'sample jordan 5/20/1990")));
        Assert.Equal([plain.Id], await FindAsync(new(Name: "O'Sample"), PermissionScope.Unit));
        Assert.Equal([tied.Id, untied.Id, onArrest.Id, onCitation.Id], await FindAsync(new(NameId: victim.Id, DateOfBirth: new DateOnly(1990, 5, 20))));
        Assert.Equal([plain.Id, tied.Id, onArrest.Id, onCitation.Id], await FindAsync(new(PlatePattern: "abc123?", PlateStateCode: "TX")));
        Assert.Equal([plain.Id], await FindAsync(new(PlatePattern: "ABC1234", VehicleId: car.Id, Name: "O'Sample", From: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-5)))));
        Assert.Equal([untied.Id], await FindAsync(new(LocationId: untied.LocationId)));
        Assert.Equal([plain.Id, tied.Id, untied.Id, onArrest.Id, onCitation.Id], await FindAsync(new(AddressContains: "main, austin")));

        // Someone who may not: neither the person nor the vehicle says which contact the pseudonym is on.
        Assert.Empty(await FindAsync(new(Name: "Pseudovictim"), without: pseudonym));
        Assert.Equal([plain.Id, tied.Id], await FindAsync(new(NameId: known.Id), without: pseudonym));
        Assert.Equal([plain.Id], await FindAsync(new(PlatePattern: "ABC12*"), without: pseudonym));
        Assert.Equal([plain.Id], await FindAsync(new(NameId: known.Id, VehicleId: car.Id), without: pseudonym));
        Assert.Equal([tied.Id], await FindAsync(new(LocationId: tied.LocationId), without: pseudonym));
        Assert.Equal([onArrest.Id], await FindAsync(new(LocationId: onArrest.LocationId), without: pseudonym));
        Assert.Equal([onCitation.Id], await FindAsync(new(LocationId: onCitation.LocationId), without: pseudonym));

        await using var context = ContextFor(PermissionScope.Agency, PermissionScope.Agency);
        var sections = SearchHandlers(context, pseudonym);
        var onName = (await sections.Handle(new GetFieldContactsForNameQuery(victim.Id), CancellationToken.None))!;
        Assert.True(onName.Withheld);
        Assert.Equal([untied.Id], onName.Contacts.Items.Select(i => i.Id));
        Assert.Equal([plain.Id], (await sections.Handle(new GetFieldContactsForVehicleQuery(car.Id), CancellationToken.None))!.Items.Select(i => i.Id));
        Assert.Equal([tied.Id], (await sections.Handle(new GetFieldContactsForLocationQuery(tied.LocationId!.Value), CancellationToken.None))!.Items.Select(i => i.Id));

        // What a court order asks of the contacts it speaks of (roadmap 1.20).
        Task<IReadOnlySet<Guid>> WithheldAsync(params string[] without) => CourtOrderInvolvements.WithheldContactsAsync(
            context, new HoldsEverything(without), context.Access, [plain.Id, tied.Id, untied.Id, onArrest.Id, onCitation.Id], CancellationToken.None);
        Assert.Equal(new[] { tied.Id, onArrest.Id, onCitation.Id }.Order(), (await WithheldAsync(pseudonym)).Order());
        Assert.Empty(await WithheldAsync());
    }

    /// <summary>
    /// Which contacts are past their period and what keeps one (PR 6a, D19), as PostgreSQL works it out: a report that is not deleted, a hold
    /// before its review date, a court order's mark; and a juvenile's sooner. The rest are on the retention queue only.
    /// </summary>
    [PostgresFact]
    public async Task What_is_past_its_period_is_on_the_retention_queue_alone_unless_a_report_or_a_hold_keeps_it_on_postgres()
    {
        const int past36Months = 1200; // days
        var today = Cutoffs.Today;
        var (arrest, deletedArrest) = (await ArrestOnAsync(Guid.NewGuid()), await ArrestOnAsync(Guid.NewGuid()));
        var recent = await ContactAsync(North, 2);
        var past = await ContactAsync(North, past36Months);
        var tied = await ContactAsync(South, past36Months + 1, arrest: arrest);
        var onDeleted = await ContactAsync(South, past36Months + 2, arrest: deletedArrest);
        var held = await ContactAsync(North, past36Months + 3);
        var lapsed = await ContactAsync(North, past36Months + 4);
        var released = await ContactAsync(North, past36Months + 5);
        var underOrder = await ContactAsync(North, past36Months + 6);
        var child = await ContactAsync(North, 400);
        var heldRecent = await ContactAsync(North, 3);
        await using (var app = Database.CreateAppContext())
        {
            var user = new UserModificationContext(Author);
            (await app.Arrests.SingleAsync(a => a.Id == deletedArrest)).SoftDelete(Author);
            app.FieldContactHolds.Add(held.PlaceHold("Open appeal", today.AddDays(30), today, user));
            app.FieldContactHolds.Add(heldRecent.PlaceHold("Open appeal", today.AddDays(9), today, user));
            app.FieldContactHolds.Add(lapsed.PlaceHold("Open appeal", today.AddDays(-1), today.AddDays(-1), user));
            var over = released.PlaceHold("Open appeal", today.AddDays(30), today, user);
            released.ReleaseHold(over, "Dismissed", user);
            app.FieldContactHolds.Add(over);
            app.AddRange(
                new RestrictedRecord(child.Id, Database.TenantId, Database.AgencyId, RestrictableRecordTypes.FieldContact, RecordRestrictions.Juvenile, DateTime.UtcNow),
                RestrictedRecord.HeldForCourtOrder(underOrder.Id, Database.TenantId, Database.AgencyId, RestrictableRecordTypes.FieldContact, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        await using var db = ContextFor(PermissionScope.Agency, PermissionScope.Agency);
        var listed = (await Handlers(db).Handle(new GetFieldContactsPageQuery(), CancellationToken.None)).Items.Select(i => i.Id).ToList();
        // The one under an order is the custodian's alone, or nobody's; that is the restriction's to say, not the period's.
        Assert.Equal([recent.Id, heldRecent.Id, tied.Id, held.Id], listed.Where(id => id != underOrder.Id));
        Assert.Equal(listed.Order(), (await db.FieldContacts.Select(c => c.Id).ToListAsync()).Intersect(listed).Order());
        Assert.Equal([tied.Id], (await SearchHandlers(db).Handle(new SearchFieldContactsQuery(LocationId: tied.LocationId), CancellationToken.None)).Items.Select(i => i.Id));
        Assert.Empty((await SearchHandlers(db).Handle(new SearchFieldContactsQuery(LocationId: past.LocationId), CancellationToken.None)).Items);

        var access = new HoldsEverything();
        var retention = new FieldContactRetentionHandlers(db, new FieldContactPresenter(db, Tenant(), access, new NoUserNames()));
        var expired = await retention.Handle(new GetFieldContactRetentionQueueQuery(), CancellationToken.None);
        Assert.Equal([released.Id, lapsed.Id, onDeleted.Id, past.Id, child.Id], expired.Contacts.Items.Select(r => r.Contact.Id)); // the oldest first
        Assert.Equal(0, expired.RestrictedCount);
        Assert.Equal((false, today.AddDays(-1)), (expired.Contacts.Items[1].Hold!.IsInForce, expired.Contacts.Items[1].Hold!.ReviewOn));
        var onHold = await retention.Handle(new GetFieldContactRetentionQueueQuery(FieldContactRetentionView.Held), CancellationToken.None);
        Assert.Equal([heldRecent.Id, held.Id], onHold.Contacts.Items.Select(r => r.Contact.Id)); // the first to be reviewed first

        Assert.True((await retention.Handle(new GetFieldContactForRetentionQuery(onDeleted.Id), CancellationToken.None))!.Retention!.IsExpired);
        Assert.False((await retention.Handle(new GetFieldContactForRetentionQuery(held.Id), CancellationToken.None))!.Retention!.IsExpired);
        Assert.Null(await retention.Handle(new GetFieldContactForRetentionQuery(recent.Id), CancellationToken.None));
        Assert.Null(await retention.Handle(new GetFieldContactForRetentionQuery(underOrder.Id), CancellationToken.None));
    }

    /// <summary>
    /// A child's name open by one contact alone, as PostgreSQL works it out: the name goes from its author with the contact, as with a deleted
    /// one, unless they manage retention, and comes back with a hold. In the filter on names and in the test on their read model alike.
    /// </summary>
    [PostgresFact]
    public async Task A_name_open_by_a_contact_alone_closes_with_it_on_postgres()
    {
        Name Child(string first) => new(Database.TenantId, Database.AgencyId, NameTypes.Person, "YOUNG", first, null, null, null,
            DateTime.UtcNow.Date.AddYears(-14), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var (current, past, held) = (Child("CURRENT"), Child("PAST"), Child("HELD"));
        await using (var app = Database.CreateAppContext())
        {
            app.AddRange(current, past, held);
            app.NameReadModels.AddRange(NameReadModel.From(current, null), NameReadModel.From(past, null), NameReadModel.From(held, null));
            await app.SaveChangesAsync();
        }
        await ContactAsync(North, 300, persons: [TestFieldContacts.Named(current, Author)]);
        await ContactAsync(North, 400, persons: [TestFieldContacts.Named(past, Author)]); // past a juvenile's twelve months, within everybody else's
        var kept = await ContactAsync(North, 401, persons: [TestFieldContacts.Named(held, Author)]);
        await using (var app = Database.CreateAppContext())
        {
            app.FieldContactHolds.Add(kept.PlaceHold("Open appeal", Cutoffs.Today.AddDays(30), Cutoffs.Today, new UserModificationContext(Author)));
            await app.SaveChangesAsync();
            Assert.Equal(3, await app.JuvenileOnlyNameRecords.CountAsync());
        }

        async Task SeesAsync(Guid[] names, Guid user, params string[] without)
        {
            await using var db = ContextFor(PermissionScope.Agency, PermissionScope.Agency, user, without);
            // Whether a contact is kept is a long question: asked more than once, it made the statement slow to plan and to compile.
            foreach (var sql in new[] { db.Names.ToQueryString(), db.NameReadModels.WhereVisibleTo(db.Access).ToQueryString() })
                Assert.True(sql.Split("FROM \"FieldContactHolds\"").Length <= 2, sql);
            Assert.Equal(names.Order(), (await db.Names.Select(n => n.Id).ToListAsync()).Order());
            Assert.Equal(names.Order(), (await db.NameReadModels.WhereVisibleTo(db.Access).Select(n => n.Id).ToListAsync()).Order());
        }
        await SeesAsync([current.Id, held.Id], Author, Permissions.RestrictedJuvenile, Permissions.FieldContactManage);
        await SeesAsync([current.Id, past.Id, held.Id], Author, Permissions.RestrictedJuvenile);
        var stranger = Guid.NewGuid(); // the Reviewer is who saves here, and so has a part in every contact
        await SeesAsync([], stranger, Permissions.RestrictedJuvenile);
        await SeesAsync([current.Id, past.Id, held.Id], stranger, Permissions.FieldContactManage);
    }

    /// <summary>The reads that say which vehicles are a protected victim's (<see cref="VictimVehicles"/>), each in the shape its SQL takes.</summary>
    [PostgresFact]
    public async Task The_vehicles_that_lead_back_to_a_victim_are_read_on_postgres()
    {
        Name NewName(string last, string first, int year = 1990) => new(Database.TenantId, Database.AgencyId, NameTypes.Person, last, first, null, null, null,
            new DateTime(year, 5, 20), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var (victim, duplicate, namesake) = (NewName("PSEUDOVICTIM", "ALMA"), NewName("Pseudovictim", "Alma"), NewName("Pseudovictim", "Alma", 1961));
        var car = new Vehicle(Database.TenantId, Database.AgencyId, new VehicleDetails { MakeCode = "HOND", VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352" }, DateTime.UtcNow.Date);
        await using (var app = Database.CreateAppContext())
        {
            app.AddRange(victim, duplicate, namesake, car);
            app.NameMatchKeyReadModels.AddRange(new[] { victim, duplicate, namesake }.SelectMany(n => NameMatchKeyReadModel.KeysFor(n, NameMatchKeyTypes.None)));
            await app.SaveChangesAsync();
        }
        await ContactAsync(North, 2, persons: [TestFieldContacts.Named(duplicate, Author) with { VehicleNumber = 1 }],
            vehicles: [new() { VehicleId = car.Id, Snapshot = ReportVehicleSnapshot.Of(car, null, Author), PlateNumber = "ABC1234", PlateStateCode = "TX" }]);

        await using var db = ContextFor(PermissionScope.Own, PermissionScope.Own);
        var duplicates = await VictimVehicles.DuplicatesAsync(
            db, [new(victim.Id, [("Pseudovictim", "Alma")], new HashSet<DateTime> { new(1990, 5, 20) })], CancellationToken.None);
        Assert.Equal([victim.Id, duplicate.Id], duplicates.Select(d => d.NameId).OrderBy(id => id == duplicate.Id));
        var vehicles = await VictimVehicles.OfAsync(db, duplicates.ToDictionary(d => d.NameId, d => d.Person), CancellationToken.None);
        Assert.True(vehicles[victim.Id].Holds(car.Id, null, null));
        Assert.True(vehicles[victim.Id].Holds(null, "abc-1234", null));
        Assert.True(vehicles[victim.Id].Holds(null, null, "1hgcm82633a004352"));
        Assert.False(vehicles[victim.Id].Holds(Guid.NewGuid(), "ABC1235", null));
        Assert.Empty(await VictimVehicles.OfPropertyAsync(db, [Guid.NewGuid()], CancellationToken.None));
    }

    [PostgresFact]
    public async Task A_change_of_an_incidents_pseudonyms_moves_the_version_of_the_contacts_that_lead_to_it_on_postgres()
    {
        var (incident, other) = (Guid.NewGuid(), Guid.NewGuid());
        var linked = await ContactAsync(South, 2, incident: incident);
        var onItsArrest = await ContactAsync(South, 2, arrest: await ArrestOnAsync(incident));
        var onItsCitation = await ContactAsync(South, 2, citation: await CitationOnAsync(incident));
        var elsewhere = await ContactAsync(South, 2, incident: other, arrest: await ArrestOnAsync(other), citation: await CitationOnAsync(other));

        // Whoever changes the pseudonym reads neither contact.
        await using (var db = ContextFor(PermissionScope.Own, PermissionScope.Own))
        {
            Assert.Empty(await db.FieldContacts.ToListAsync());
            await ScreenPseudonyms.MoveScreenedVersionsAsync(db, incident, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using var after = Database.CreateAppContext();
        var versions = await after.FieldContacts.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.ContentVersion);
        Assert.NotEqual(linked.ContentVersion, versions[linked.Id]);
        Assert.NotEqual(onItsArrest.ContentVersion, versions[onItsArrest.Id]);
        Assert.NotEqual(onItsCitation.ContentVersion, versions[onItsCitation.Id]);
        Assert.Equal(elsewhere.ContentVersion, versions[elsewhere.Id]);
    }

    /// <summary>
    /// A stop's data is one row of its own table (PR 5): written, replaced whole on a loaded contact, and gone with the kind. The
    /// second of two stops tied to one citation at once is refused by the citation's version.
    /// </summary>
    [PostgresFact]
    public async Task A_stops_data_is_replaced_and_taken_away_and_two_stops_at_once_for_a_citation_conflict_on_postgres()
    {
        var rules = new FieldContactSubmitRules([], new HashSet<Guid>()) { StopCodes = StateProfile.Texas.StopDataCodes };
        var user = new UserModificationContext(Author);
        Guid citation, stop;
        await using (var db = Database.CreateAppContext())
        {
            var place = new LocationFactory().Create(Database.TenantId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin");
            var cited = new Citation(Database.TenantId, Database.AgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1", TimeZoneInfo.Utc);
            db.AddRange(place, cited);
            await db.SaveChangesAsync();
            var contact = new FieldContactFactory().Create(Database.TenantId, Database.AgencyId, new FieldContactDetails
            {
                Kind = FieldContactKind.MotorVehicleStop, ContactedAt = AgencyLocalTime.FromUtc(DateTime.UtcNow.AddDays(-1), TimeZoneInfo.Utc),
                LocationId = place.Id, Persons = [TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver)],
            }, Author);
            contact.AcquireLock(user, TimeSpan.FromMinutes(15));
            contact.RecordStopData(new() { Reason = "ViolationOfLaw", Searched = false, RaceOrEthnicityKnownBefore = true }, rules, null, user);
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
            (citation, stop) = (cited.Id, contact.Id);
        }

        async Task<FieldContactStopData?> StoredAsync()
        {
            await using var db = Database.CreateAppContext();
            return (await db.FieldContacts.AsNoTracking().SingleAsync(c => c.Id == stop)).StopData;
        }
        async Task ChangeAsync(Action<FieldContact> change)
        {
            await using var db = Database.CreateAppContext();
            change(await db.FieldContacts.SingleAsync(c => c.Id == stop));
            await db.SaveChangesAsync();
        }
        Assert.Equal(new() { Reason = "ViolationOfLaw", Searched = false, RaceOrEthnicityKnownBefore = true }, await StoredAsync());
        var replaced = new FieldContactStopData { Reason = "VehicleTrafficViolation", Searched = true, SearchReason = "Inventory", ForceUsed = false };
        await ChangeAsync(c => c.RecordStopData(replaced, rules, null, user));
        Assert.Equal(replaced, await StoredAsync());

        // The rival ties its stop just after the second user was told that the citation has none.
        var rival = new AfterTheStopsAreAsked(async () =>
        {
            await using var first = Database.CreateAppContext();
            await StopRecords.HoldForStopAsync(first, InvolvementOwnerTypes.Citation, citation, stopId: null, CancellationToken.None);
            await first.SaveChangesAsync();
        });
        await using (var second = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(rival).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher()))
        {
            await StopRecords.HoldForStopAsync(second, InvolvementOwnerTypes.Citation, citation, stopId: null, CancellationToken.None);
            Assert.True(rival.Ran);
            await Assert.ThrowsAnyAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        }

        var at = DateTime.UtcNow.AddDays(-1);
        await ChangeAsync(c => c.Update(new FieldContactDetails
        {
            Kind = FieldContactKind.Consensual, ReasonId = Guid.NewGuid(), ContactedAt = AgencyLocalTime.FromUtc(at, TimeZoneInfo.Utc),
            LocationId = c.LocationId!.Value, Persons = [TestFieldContacts.Unidentified(30, 40)],
        }, rules, null, user));
        Assert.Null(await StoredAsync());
        await using var after = Database.CreateAppContext();
        Assert.Equal(0, await after.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"FieldContactStopData\"").SingleAsync());
    }

    /// <summary>Runs <c>rival</c> once, when the question whether a record has a stop has been answered.</summary>
    private sealed class AfterTheStopsAreAsked(Func<Task> rival) : DbCommandInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (!Ran && command.CommandText.Contains("EXISTS", StringComparison.Ordinal)
                && command.CommandText.Contains("\"FieldContactLinks\"", StringComparison.Ordinal))
            {
                Ran = true;
                await rival();
            }
            return result;
        }
    }

    private sealed class ReviewersTenant(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Reviewer;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class HoldsEverything(params string[] without) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => !without.Contains(permission);
        public bool IsDemoUser => false;
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    private sealed class EveryModule : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => true;
        public bool IsEnabled(Guid agencyId, string moduleKey) => true;
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }
}
