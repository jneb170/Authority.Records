using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.17 PR 3 on a real PostgreSQL: the field contacts' visibility filter, their read model's rule, the juvenile
/// restriction the stamper writes from a contact's people, and the name rule that follows it, at each read scope; and the court
/// order search over the people on contacts.
/// </summary>
public sealed class PostgresFieldContactRestrictionTests : IDisposable
{
    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Author = Guid.NewGuid();

    private readonly PostgresTestDatabase? _database;

    public PostgresFieldContactRestrictionTests()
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

    private async Task<Name> NameAsync(string last, int age)
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, last, "PAT", null, null, null,
            DateTime.UtcNow.Date.AddYears(-age).AddDays(-10), null, null, null, null, null, null, null, null, null, null, null, true, null);
        app.Names.Add(name);
        // This context dispatches no events, so the read-model rows are written here, as the projections write them.
        app.NameReadModels.Add(NameReadModel.From(name, null));
        await app.SaveChangesAsync();
        return name;
    }

    private async Task<Guid> ContactAsync(Guid? unit, params FieldContactPersonInput[] persons)
    {
        await using var app = Database.CreateAppContext();
        var place = new LocationFactory().Create(Database.TenantId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin");
        app.Locations.Add(place);
        await app.SaveChangesAsync();
        var contact = TestFieldContacts.New(Database.TenantId, Database.AgencyId, place.Id, Author, persons);
        if (unit is { } owning)
            ((IUnitOwned)contact).StampOwningUnit(owning);
        app.FieldContacts.Add(contact);
        await app.SaveChangesAsync();
        app.FieldContactReadModels.Add(FieldContactReadModel.From(contact));
        await app.SaveChangesAsync();
        return contact.Id;
    }

    private AppDbContext ContextFor(PermissionScope contactScope, params string[] permissions) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, Officer, permissions.Contains, null,
            p => !permissions.Contains(p) ? null : p == Permissions.FieldContactRead ? contactScope : PermissionScope.Agency,
            // Officer works North, in a division that holds North and South.
            () => new ScopeUnits(true, [North], [North, South]),
            fieldContactCutoffs: () => new FieldContactRetention(36, 12, TimeZoneInfo.Utc).At(DateTime.UtcNow))));

    [PostgresFact]
    public async Task A_contact_follows_its_restriction_and_the_readers_scope_and_a_childs_name_follows_the_contact_on_postgres()
    {
        var child = await NameAsync("YOUNG", 14);
        var driver = await NameAsync("OLDER", 40);
        var inNorth = await ContactAsync(North, TestFieldContacts.Unidentified(30, 40));
        var inSouth = await ContactAsync(South, TestFieldContacts.Unidentified(30, 40));
        var unowned = await ContactAsync(null, TestFieldContacts.Unidentified(30, 40));
        var juvenile = await ContactAsync(South, TestFieldContacts.Named(driver, Author, FieldContactPersonRole.Driver),
            TestFieldContacts.Named(child, Author, FieldContactPersonRole.Passenger));
        var estimated = await ContactAsync(North, TestFieldContacts.Unidentified(13, 15));
        await using (var app = Database.CreateAppContext())
        {
            var stamped = await app.RestrictedRecords.Where(r => r.RecordType == RestrictableRecordTypes.FieldContact).ToListAsync();
            Assert.Equal(new[] { juvenile, estimated }.Order(), stamped.Select(r => r.RecordId).Order());
            Assert.All(stamped, r => Assert.Equal(RecordRestrictions.Juvenile, r.Flags));
            Assert.Equal(child.Id, (await app.JuvenileOnlyNameRecords.SingleAsync()).NameId);
        }

        string[] reads = [Permissions.FieldContactRead, Permissions.NameRead];
        async Task SeesAsync(PermissionScope scope, string[] permissions, params Guid[] expected)
        {
            await using var officer = ContextFor(scope, permissions);
            Assert.Equal(expected.Order(), (await officer.FieldContacts.Select(c => c.Id).ToListAsync()).Order());
            Assert.Equal(expected.Order(), (await officer.FieldContactReadModels.WhereVisibleTo(officer.Access).Select(c => c.Id).ToListAsync()).Order());
            Assert.Equal(expected.Contains(juvenile), await officer.Names.AnyAsync(n => n.Id == child.Id));
            Assert.Equal(expected.Contains(juvenile), await officer.NameReadModels.WhereVisibleTo(officer.Access).AnyAsync(n => n.Id == child.Id));
            Assert.True(await officer.Names.AnyAsync(n => n.Id == driver.Id));
        }

        await SeesAsync(PermissionScope.Agency, reads, inNorth, inSouth, unowned);
        string[] holds = [.. reads, Permissions.RestrictedJuvenile];
        await using (var app = Database.CreateAppContext())
        {
            // Restricted-juvenile is held at agency scope: the restriction lets them past, the read's scope decides.
            await SeesAsync(PermissionScope.Agency, holds, inNorth, inSouth, unowned, juvenile, estimated);
            await SeesAsync(PermissionScope.Division, holds, inNorth, inSouth, unowned, juvenile, estimated);
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.FieldContact,
                juvenile, Officer, RecordAccessReason.Author, DateTime.UtcNow));
            await app.SaveChangesAsync();
            await SeesAsync(PermissionScope.Agency, reads, inNorth, inSouth, unowned, juvenile);
            await SeesAsync(PermissionScope.Unit, reads, inNorth, unowned, juvenile);
            await SeesAsync(PermissionScope.Own, reads, juvenile);
        }

        // Without fieldcontact.read a name reader cannot open the contact, so the child on it is hidden from them, part or not.
        await using (var withoutContacts = ContextFor(PermissionScope.Agency, Permissions.NameRead))
            Assert.Equal([driver.Id], await withoutContacts.Names.Select(n => n.Id).ToListAsync());
    }

    [PostgresFact]
    public async Task The_court_order_search_finds_a_person_on_contacts_by_name_record_and_by_the_copy_on_postgres()
    {
        var person = await NameAsync("O'QUILLFEATHER", 36);
        var other = await NameAsync("LI", 50);
        var named = await ContactAsync(North, TestFieldContacts.Named(other, Author), TestFieldContacts.Named(person, Author, FieldContactPersonRole.Companion));
        var byCopy = await ContactAsync(null, TestFieldContacts.Named(person, Author, FieldContactPersonRole.Driver) with { NameId = null });
        var shortName = await ContactAsync(null, TestFieldContacts.Named(other, Author) with { NameId = null });

        async Task<IReadOnlyList<CourtOrderCandidate>> FindAsync(Name subject)
        {
            await using var db = ContextFor(PermissionScope.Own, Permissions.CourtOrderWrite);
            var now = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(now.AddDays(-1));
            var order = CourtOrder.Log(Database.TenantId, Database.AgencyId, 2026, 7, CourtOrderKinds.FindAny(CourtOrderKinds.TexasExpunction)!,
                new CourtOrderDetails("County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null,
                    $"{subject.LastOrBusinessName}, {subject.FirstName}", DateOnly.FromDateTime(subject.DateOfBirth!.Value), null, false),
                new CourtOrderReceipt(today, CourtOrders.FromCourt, CourtOrders.SecureEmail), null, [], 30, today, Author, now);
            return (await CourtOrderCandidateSearch.RunAsync(db, db.Access, Database.TenantId, order, TimeZoneInfo.Utc, CancellationToken.None)).Candidates;
        }

        var found = await FindAsync(person);
        Assert.Equal(new[] { named, byCopy }.Order(), found.Select(c => c.RecordId).Order());
        Assert.All(found, c => Assert.Equal(CourtOrders.FieldContactRecord, c.RecordType));
        Assert.Equal(["Companion"], found.Single(c => c.RecordId == named).Roles);
        // A two-letter surname is compared whole, so it does not match a part of a longer one.
        Assert.Equal(new[] { named, shortName }.Order(), (await FindAsync(other)).Select(c => c.RecordId).Order());
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
