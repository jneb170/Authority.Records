using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Which names of a protected person's home are shown (roadmap 1.12), on PostgreSQL: the reads that find the people's places, the
/// filter and the order by the names shown, and the copies of their address. What is shown to whom is tested by <c>PlaceWordsFlowTests</c>.
/// </summary>
public sealed class PostgresPlaceWordsTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid User = Guid.NewGuid();

    public PostgresPlaceWordsTests()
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

    [PostgresFact]
    public async Task The_list_its_order_its_filter_and_a_copied_address_leave_her_name_out_of_her_home()
    {
        var home = await LocationAsync("4512", "Quellinger residence", "The blue house");
        var (rose, zebra) = (await LocationAsync("1", "Rose Diner"), await LocationAsync("2", "Zebra Diner"));
        var lodger = await VictimAndLodgerAsync(home);

        Assert.Equal([home, rose, zebra], await ListAsync(true, "Quellinger residence", "Rose Diner", "Zebra Diner").Order());
        Assert.Equal([rose, home, zebra], await ListAsync(false, "Rose Diner", "The blue house", "Zebra Diner").Order());
        Assert.Equal([home], await ListAsync(true, "Quellinger residence").Filter("quellinger"));
        Assert.Empty(await ListAsync(false).Filter("quellinger"));
        Assert.Equal([home], await ListAsync(false, "The blue house").Filter("blue"));

        await using var db = Context(false);
        const string copied = "Quellinger residence, 4512 Harborview, Plano";
        var address = await ScreenPseudonyms.ForCopiedAddressesAsync(db, new Reader(false), [(lodger, copied)], CancellationToken.None);
        Assert.Equal("4512 Harborview, Plano", address(lodger, copied, copied));
        await using var holders = Context(true);
        address = await ScreenPseudonyms.ForCopiedAddressesAsync(holders, new Reader(true), [(lodger, copied)], CancellationToken.None);
        Assert.Equal(copied, address(lodger, copied, copied));
        // Whoever's copy it is: by its street and number, or by the name of the place.
        foreach (var (typed, shown) in new[]
            {
                ("Quellinger's, 4512 Harborview Ln, Plano", "[Withheld], 4512 Harborview Ln, Plano"), ("Quellinger residence, Plano", "Plano"),
                (copied, "4512 Harborview, Plano"),
                // Written as on an envelope, or with no comma between the name and the number.
                ("Quellinger residence\n4512 Harborview Ln\nPlano, TX 75074", "4512 Harborview Ln\nPlano, TX 75074"),
                ("c/o Quellinger, 4512 Harborview Ln\r\nPlano, TX 75074", "c/o [Withheld], 4512 Harborview Ln\r\nPlano, TX 75074"),
                ("Quellinger 4512 Harborview Ln, Plano", "[Withheld] 4512 Harborview Ln, Plano"),
                ("Quellinger residence 4512 Harborview Lane, Plano", "[Withheld] residence 4512 Harborview Lane, Plano"),
                ("Apt 2 at Quellinger's - 4512 Harborview Ln behind the barn, Plano", "Apt 2 at [Withheld] - 4512 Harborview Ln behind the barn, Plano"),
            })
            Assert.Equal(shown, (await ScreenPseudonyms.ForCopiedAddressesAsync(db, new Reader(false), [(null, typed)], CancellationToken.None))(null, typed, typed));
        const string elsewhere = "Quellinger's, 99 Harborview Ln, Plano";
        Assert.Equal(elsewhere, (await ScreenPseudonyms.ForCopiedAddressesAsync(db, new Reader(false), [(null, elsewhere)], CancellationToken.None))(null, elsewhere, elsewhere));
    }

    /// <summary>An arrest's or a citation's copy says where it was taken, and a filing packet asks by the case's incident.</summary>
    [PostgresFact]
    public async Task A_copy_that_says_its_location_and_a_filing_packet_leave_her_name_out()
    {
        const string copied = "Quellinger residence, 4512 Harborview, Plano";
        var home = await LocationAsync("4512", "Quellinger residence", "The blue house");
        await VictimAndLodgerAsync(home);

        await using var db = Context(false);
        var copy = new CopiedAddress(null, home, copied);
        Assert.Equal("4512 Harborview, Plano", (await ScreenPseudonyms.ForCopiedAddressesAsync(db, new Reader(false), [copy], CancellationToken.None)).Address(copy));
        await using var holders = Context(true);
        Assert.Equal(copied, (await ScreenPseudonyms.ForCopiedAddressesAsync(holders, new Reader(true), [copy], CancellationToken.None)).Address(copy));

        var place = await db.Locations.SingleAsync(l => l.Id == home);
        var hers = await db.VictimPseudonyms.Select(p => p.OwnerId).SingleAsync();
        Assert.Equal(copied, (await ScreenPseudonyms.ForFilingAsync(db, hers, [place], CancellationToken.None)).Address(home, copied));
        Assert.Equal("4512 Harborview, Plano", (await ScreenPseudonyms.ForFilingAsync(db, Guid.NewGuid(), [place], CancellationToken.None)).Address(home, copied));
    }

    private Listing ListAsync(bool holder, params string[] shown) => new(this, holder, shown);

    /// <summary>The list as a holder of <see cref="Permissions.RecordsPseudonym"/> or another reader gets it, whose rows show these names first.</summary>
    private sealed record Listing(PostgresPlaceWordsTests Test, bool Holder, string[] Shown)
    {
        public Task<List<Guid>> Order() => SendAsync(new GetLocationsPageQuery(SortField: LocationListSortFields.CommonPlace, SortDescending: false));

        public Task<List<Guid>> Filter(string name) => SendAsync(new GetLocationsPageQuery(CommonPlaceName: name));

        private async Task<List<Guid>> SendAsync(GetLocationsPageQuery query)
        {
            await using var db = Test.Context(Holder);
            var page = await new GetLocationsPageHandler(db, new TestTenantProvider(Test.Database.TenantId, Test.Database.AgencyId), new Reader(Holder))
                .Handle(query, CancellationToken.None);
            Assert.Equal(Shown, page.Items.Select(l => l.CommonPlaceName));
            return page.Items.Select(l => l.Id).ToList();
        }
    }

    private AppDbContext Context(bool holder) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, User, new Reader(holder).HasPermission)));

    private async Task<Guid> LocationAsync(string number, params string[] names)
    {
        var location = new LocationFactory().Create(Database.TenantId, new LocationContent
        {
            Kind = LocationKinds.Address, StreetNumber = number, StreetAddress = "Harborview", City = "Plano", PlaceNames = names,
        });
        await using var app = Database.CreateAppContext();
        await LocationMatchKeyBuilder.SetAsync(app, location, CancellationToken.None);
        app.Locations.Add(location);
        await app.SaveChangesAsync();
        app.LocationReadModels.Add(LocationReadModel.From(location));
        await app.SaveChangesAsync();
        return location.Id;
    }

    /// <summary>A victim with a pseudonym whose report is at <paramref name="home"/>, and the id of somebody else who has it as their address.</summary>
    private async Task<Guid> VictimAndLodgerAsync(Guid home)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-PLACE1", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        var role = new PicklistItem(Database.TenantId, Database.AgencyId, PicklistTypes.NameInvolvementRole, "Victim", "Victim", 1);
        Name Person(string last, string first) => new(Database.TenantId, Database.AgencyId, NameTypes.Person, last, first,
            null, null, null, new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var (victim, lodger) = (Person("QUELLINGER", "ALMA"), Person("MARBLEWICK", "RHEA"));
        await using var app = Database.CreateAppContext();
        app.AddRange(incident, role, victim, lodger);
        await app.SaveChangesAsync();
        var involvement = new NameInvolvement(Database.TenantId, Database.AgencyId, InvolvementOwnerTypes.Incident, incident.Id, victim.Id, role.Id, null, 1, User);
        app.AddRange(involvement, VictimPseudonym.Record(Database.TenantId, Database.AgencyId, involvement.Id, InvolvementOwnerTypes.Incident, incident.Id, victim.Id,
            "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 1), VictimPseudonyms.Texas, ["QUELLINGER", "ALMA"], User,
            new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
        await app.SaveChangesAsync();
        await app.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, home));
        await app.Names.Where(n => n.Id == lodger.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
        return lodger.Id;
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class Reader(bool holder) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) =>
            permission is Permissions.RecordsRead or Permissions.LocationRead or Permissions.NameRead or Permissions.IncidentRead
            || (holder && permission == Permissions.RecordsPseudonym);
        public bool IsDemoUser => false;
    }
}
