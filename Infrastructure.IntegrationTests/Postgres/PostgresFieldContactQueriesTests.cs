using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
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
    private async Task<FieldContact> ContactAsync(Guid? unit, int daysAgo, Guid? author = null, Guid? submitter = null, Guid? officer = null, Guid? incident = null)
    {
        var (by, submits) = (author ?? Author, submitter ?? author ?? Author);
        // As the host saves: the contact's author is whoever is signed in.
        await using var app = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString)
                .AddInterceptors(new AuditInterceptor(new UserModificationContext(by))).Options,
            Tenant(), new TestDomainEventDispatcher());
        var place = new Location(Database.TenantId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin");
        app.Locations.Add(place);
        await app.SaveChangesAsync();
        var contact = TestFieldContacts.New(Database.TenantId, Database.AgencyId, place.Id, by, DateTime.UtcNow.Date.AddDays(-daysAgo).AddHours(10),
            TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Companion), TestFieldContacts.Unidentified(50, 60));
        if (unit is { } owning)
            ((IUnitOwned)contact).StampOwningUnit(owning);
        var context = new UserModificationContext(submits);
        contact.AcquireLock(context, TimeSpan.FromMinutes(15));
        if (incident is { } linked)
            contact.AddLink(InvolvementOwnerTypes.Incident, linked, null, context);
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

    private AppDbContext ContextFor(PermissionScope read, PermissionScope review) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        Tenant(), new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, Reviewer, _ => true, null,
            p => p == Permissions.FieldContactRead ? read : p == Permissions.FieldContactReview ? review : PermissionScope.Agency,
            // The reviewer works North, in a division that holds North and South.
            () => new ScopeUnits(true, [North], [North, South]))));

    private ReviewersTenant Tenant() => new(Database.TenantId, Database.AgencyId);

    private FieldContactListHandlers Handlers(AppDbContext db)
    {
        var user = new HoldsEverything();
        return new FieldContactListHandlers(db, Tenant(), user, new EveryModule(), new FieldContactPresenter(db, Tenant(), user, new NoUserNames()));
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

    [PostgresFact]
    public async Task A_change_of_an_incidents_pseudonyms_moves_the_version_of_the_contacts_linked_to_it_on_postgres()
    {
        var (incident, other) = (Guid.NewGuid(), Guid.NewGuid());
        var linked = await ContactAsync(South, 2, incident: incident);
        var elsewhere = await ContactAsync(South, 2, incident: other);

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
        Assert.Equal(elsewhere.ContentVersion, versions[elsewhere.Id]);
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

    private sealed class HoldsEverything : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => true;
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
