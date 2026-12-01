using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The warrant queries the HTTP API sends (roadmap 1.16, PR 4) on PostgreSQL, which the API tests run on SQLite: every
/// filter of the list (the validation worklist's base-date cutoffs, the needs-attention subqueries over the history, the
/// state file clear, the number search lower-cased on both sides) and every sort, the name section and the name list's
/// markers through a merge, with and without the sealed-warrant permission (the restricted notice is read to decide), the
/// reads by id and record number, and the warrants an arrest served. Each is translated and run, and answers exactly the
/// warrants the rule names.
/// </summary>
public sealed class PostgresWarrantQueriesTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly Guid _clerk = Guid.NewGuid();
    private readonly Guid _checker = Guid.NewGuid();
    private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);

    public PostgresWarrantQueriesTests()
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
    public async Task EveryListFilterAndSort_RunsOnPostgres_AndAnswersTheWarrantsItsRuleNames()
    {
        var w = await SeedAsync();
        await using var db = Database.CreateAppContext();
        var handler = new GetWarrantsPageHandler(db, Tenant());

        async Task<HashSet<Guid>> Ids(GetWarrantsPageQuery query) =>
            (await handler.Handle(query with { PageSize = 100 }, CancellationToken.None)).Items.Select(i => i.Id).ToHashSet();

        Assert.Equal(w.All, await Ids(new GetWarrantsPageQuery()));
        Assert.Empty(await Ids(new GetWarrantsPageQuery(Search: "CPF-ELSEWHERE")));
        Assert.Empty(await Ids(new GetWarrantsPageQuery(Search: "CPF-DELETED")));
        Assert.Equal(new HashSet<Guid> { w.Overdue, w.Located, w.Sealed, w.Deceased, w.OtherAgency },
            await Ids(new GetWarrantsPageQuery(Statuses: [WarrantStatus.Active])));
        Assert.Equal(new HashSet<Guid> { w.LateRecall, w.Recalled },
            await Ids(new GetWarrantsPageQuery(Statuses: [WarrantStatus.Served, WarrantStatus.Recalled])));
        Assert.Equal(w.All, await Ids(new GetWarrantsPageQuery(TypeId: w.TypeId)));
        Assert.Equal(new HashSet<Guid> { w.OtherAgency }, await Ids(new GetWarrantsPageQuery(StateFileOwner: WarrantStateFileOwner.OtherAgency)));
        Assert.Equal(new HashSet<Guid> { w.OtherAgency }, await Ids(new GetWarrantsPageQuery(PastStatedExpiryOnly: true)));
        Assert.Equal(new HashSet<Guid> { w.Overdue }, await Ids(new GetWarrantsPageQuery(ValidationDueWithinDays: 0)));
        Assert.Equal(new HashSet<Guid> { w.Overdue, w.Located, w.Sealed, w.Deceased }, await Ids(new GetWarrantsPageQuery(ValidationDueWithinDays: 365)));
        Assert.Equal(new HashSet<Guid> { w.Overdue, w.Located, w.Sealed }, await Ids(new GetWarrantsPageQuery(CheckPendingOnly: true)));
        Assert.Equal(new HashSet<Guid> { w.Recalled }, await Ids(new GetWarrantsPageQuery(StateClearPendingOnly: true)));
        Assert.Equal(new HashSet<Guid> { w.Overdue, w.Located, w.LateRecall, w.Recalled, w.Deceased },
            await Ids(new GetWarrantsPageQuery(NeedsAttentionOnly: true)));
        Assert.Equal(new HashSet<Guid> { w.Overdue, w.Sealed, w.LateRecall, w.OtherAgency }, await Ids(new GetWarrantsPageQuery(SubjectNameId: w.Subject)));
        Assert.Equal(new HashSet<Guid> { w.Overdue },
            await Ids(new GetWarrantsPageQuery(ReceivedFrom: _today.AddDays(-250), ReceivedTo: _today.AddDays(-150))));
        Assert.Equal(new HashSet<Guid> { w.OtherAgency },
            await Ids(new GetWarrantsPageQuery(IssuedFrom: _today.AddDays(-45), IssuedTo: _today.AddDays(-35))));

        // The number search ignores case on both sides, and a number also matches the record number.
        Assert.Equal(new HashSet<Guid> { w.Overdue }, await Ids(new GetWarrantsPageQuery(Search: "cpf-overdue")));
        Assert.Equal(new HashSet<Guid> { w.Located }, await Ids(new GetWarrantsPageQuery(Search: "CAUSE-LOC")));
        var recordNumber = (await db.Warrants.AsNoTracking().SingleAsync(x => x.Id == w.Sealed)).RecordNumber;
        Assert.Contains(w.Sealed, await Ids(new GetWarrantsPageQuery(Search: recordNumber.ToString())));

        // Each sort, both ways, pages through everything once.
        foreach (var sort in WarrantSortFields.All)
            foreach (var descending in new[] { false, true })
            {
                var first = await handler.Handle(new GetWarrantsPageQuery(SortField: sort, SortDescending: descending, PageSize: 4), CancellationToken.None);
                var second = await handler.Handle(new GetWarrantsPageQuery(SortField: sort, SortDescending: descending, PageSize: 4, PageNumber: 2), CancellationToken.None);
                Assert.Equal(w.All.Count, first.TotalCount);
                Assert.Equal(w.All, first.Items.Concat(second.Items).Select(i => i.Id).ToHashSet());
            }
    }

    [PostgresFact]
    public async Task TheNameSectionAndMarkers_FollowMerges_AndARestrictedNoticeIsReadToDecide_OnPostgres()
    {
        var w = await SeedAsync();

        // A reader of sealed warrants sees them all, the merged-away name's included.
        await using (var db = Database.CreateAppContext())
        {
            var handlers = new GetWarrantsForNameHandlers(db, Tenant(), new Holding(Permissions.NameRead));
            var section = await handlers.Handle(new GetWarrantsForNameQuery(w.Subject), CancellationToken.None);
            Assert.Equal(new HashSet<Guid?> { w.Overdue, w.Located, w.Sealed, w.LateRecall, w.OtherAgency }, section.Select(s => s.Id).ToHashSet());
            Assert.All(section.TakeWhile(s => s.IsActive), s => Assert.True(s.IsActive));
            Assert.False(section.SkipWhile(s => s.IsActive).Any(s => s.IsActive)); // active first

            var markers = await handlers.Handle(new GetActiveWarrantsForNamesQuery([w.Subject, w.DeceasedName, Guid.NewGuid()]), CancellationToken.None);
            Assert.Equal(4, markers.Single(m => m.NameId == w.Subject).ActiveCount);
            Assert.Equal(1, markers.Single(m => m.NameId == w.DeceasedName).ActiveCount);
            Assert.Equal(2, markers.Count);
        }

        // A reader of warrants who may not read sealed ones gets one restricted item and the marker's flag, nothing more.
        await using (var db = ContextFor(p => p != Permissions.WarrantConfidential))
        {
            var handlers = new GetWarrantsForNameHandlers(db, Tenant(), new Holding(Permissions.NameRead));
            var section = await handlers.Handle(new GetWarrantsForNameQuery(w.Subject), CancellationToken.None);
            var restricted = Assert.Single(section, s => s.Restricted);
            Assert.Null(restricted.Id);
            Assert.Null(restricted.WarrantNumber);
            Assert.Same(restricted, section[0]);
            Assert.Equal(new HashSet<Guid?> { w.Overdue, w.Located, w.LateRecall, w.OtherAgency },
                section.Where(s => !s.Restricted).Select(s => s.Id).ToHashSet());

            var marker = Assert.Single(await handlers.Handle(new GetActiveWarrantsForNamesQuery([w.Subject]), CancellationToken.None));
            Assert.True(marker.Restricted);
            Assert.Equal(3, marker.ActiveCount);

            var page = await new GetWarrantsPageHandler(db, Tenant()).Handle(new GetWarrantsPageQuery(PageSize: 100), CancellationToken.None);
            Assert.DoesNotContain(page.Items, i => i.Id == w.Sealed);
        }
    }

    [PostgresFact]
    public async Task TheReadsByIdAndNumber_AndTheWarrantsAnArrestServed_RunOnPostgres()
    {
        var w = await SeedAsync();
        await using var db = Database.CreateAppContext();
        var reads = new GetWarrantHandlers(db);

        var byId = await reads.Handle(new GetWarrantByIdQuery(w.Overdue), CancellationToken.None);
        Assert.NotNull(byId);
        Assert.Contains(WarrantAttention.ValidationOverdue, byId!.Attention);
        Assert.Contains(WarrantAttention.NotConfirmed, byId.Attention);
        var byNumber = await reads.Handle(new GetWarrantByRecordNumberQuery(byId.RecordNumber), CancellationToken.None);
        Assert.Equal(w.Overdue, byNumber!.Id);

        var served = await new GetWarrantsServedByArrestHandler(db, Tenant(), new Holding(Permissions.ArrestRead), new EveryModule())
            .Handle(new GetWarrantsServedByArrestQuery(w.Arrest), CancellationToken.None);
        Assert.Equal(w.LateRecall, Assert.Single(served).Id);
        Assert.Contains(WarrantAttention.ServedAfterRecall, served[0].Attention);
    }

    // ---- Seed ----

    private sealed record Seeded(
        Guid TypeId, Guid Subject, Guid DeceasedName, Guid Arrest,
        Guid Overdue, Guid Located, Guid LateRecall, Guid Recalled, Guid Sealed, Guid Deceased, Guid OtherAgency)
    {
        public HashSet<Guid> All => [Overdue, Located, LateRecall, Recalled, Sealed, Deceased, OtherAgency];
    }

    /// <summary>
    /// Seven warrants of the agency, each standing for one rule: overdue for validation and not confirmed (entered in the
    /// state file 200 days ago); located, on a name since merged into the subject; served by an arrest, then recalled with
    /// an effective date before the service (a late recall); recalled while still recorded as entered in the state file;
    /// sealed; on a name recorded as deceased, its entry checked by a second clerk; and entered by another agency, past the
    /// expiry written on it, on the subject too. Beside them, on the subject, another agency's warrant and a deleted one,
    /// which no answer carries.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        var typeId = Guid.NewGuid();
        await using var db = Database.CreateAppContext();
        var subject = Person("SUBJECT");
        var mergedAway = Person("MERGED");
        var deceased = Person("DECEASED", deceased: new DateTime(2026, 1, 15));
        db.Names.AddRange(subject, mergedAway, deceased);
        var arrest = new Arrest(Database.TenantId, Database.AgencyId, subject.Id, DateTime.UtcNow.AddDays(-3), "AR-PG-1", null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        await db.Names.Where(n => n.Id == mergedAway.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.MergedIntoNameId, subject.Id));

        var now = DateTime.UtcNow;
        var overdue = Add(db, typeId, subject.Id, "CPF-OVERDUE", issued: _today.AddDays(-202), received: _today.AddDays(-201));
        var located = Add(db, typeId, mergedAway.Id, "CPF-LOCATED", issued: _today.AddDays(-10), received: _today.AddDays(-9), courtCase: "Cause-Loc-7");
        var lateRecall = Add(db, typeId, subject.Id, "CPF-LATE", issued: _today.AddDays(-20), received: _today.AddDays(-19));
        var recalled = Add(db, typeId, deceased.Id, "CPF-RECALLED", issued: _today.AddDays(-20), received: _today.AddDays(-19));
        var @sealed = Add(db, typeId, subject.Id, "CPF-SEALED", issued: _today.AddDays(-8), received: _today.AddDays(-7));
        var onDeceased = Add(db, typeId, deceased.Id, "CPF-DECEASED", issued: _today.AddDays(-6), received: _today.AddDays(-5));
        var other = Add(db, typeId, subject.Id, "CPF-OTHER", issued: _today.AddDays(-40), received: _today.AddDays(-39),
            owner: WarrantStateFileOwner.OtherAgency, expires: _today.AddDays(-10));
        // Two that no answer may carry: another agency's, on the same person, and a deleted one.
        Add(db, typeId, subject.Id, "CPF-ELSEWHERE", issued: _today.AddDays(-30), received: _today.AddDays(-29), agencyId: Guid.NewGuid());
        var deleted = Add(db, typeId, subject.Id, "CPF-DELETED", issued: _today.AddDays(-30), received: _today.AddDays(-29));
        await db.SaveChangesAsync();
        deleted.Warrant.SoftDelete(_clerk, "Entered twice");

        overdue.Warrant.RecordStateFileEntry(new WarrantStateFileEntryInput(WarrantStateFileEntryKind.Entered, _today.AddDays(-200), ByText: "TCIC operator"),
            _clerk, _today);
        overdue.Warrant.RecordConfirmation(new WarrantConfirmationInput(now.AddHours(-2), WarrantConfirmedWith.Court, WarrantConfirmationOutcome.NotConfirmed),
            _clerk, now);
        located.Warrant.RecordLocate(new WarrantLocateInput("Sample County Sheriff's Office", _today.AddDays(-1)), _clerk, _today);
        lateRecall.Warrant.RecordService(new WarrantServiceInput(WarrantServiceMethod.Arrested, now.AddDays(-3), ArrestId: arrest.Id, ByText: "Deputy Ames"),
            _clerk, now);
        lateRecall.Warrant.RecordStatus(new WarrantStatusInput(WarrantStatusKind.Recalled, _today.AddDays(-5), _today, WarrantSource.Court),
            _clerk, _today, d => DateOnly.FromDateTime(d));
        recalled.Warrant.RecordStateFileEntry(new WarrantStateFileEntryInput(WarrantStateFileEntryKind.Entered, _today.AddDays(-18), ByText: "TCIC operator"),
            _clerk, _today);
        recalled.Warrant.RecordStatus(new WarrantStatusInput(WarrantStatusKind.Recalled, _today, _today, WarrantSource.Clerk), _clerk, _today);
        @sealed.Warrant.Seal("Sealed indictment", new Editor(_clerk));
        onDeceased.Warrant.RecordSecondPartyCheck(_checker, "Matches the warrant");
        await db.SaveChangesAsync();

        return new Seeded(typeId, subject.Id, deceased.Id, arrest.Id,
            overdue.Warrant.Id, located.Warrant.Id, lateRecall.Warrant.Id, recalled.Warrant.Id, @sealed.Warrant.Id, onDeceased.Warrant.Id,
            other.Warrant.Id);
    }

    private sealed record Added(Warrant Warrant);

    private Added Add(
        AppDbContext db, Guid typeId, Guid subject, string number, DateOnly issued, DateOnly received, string? courtCase = null,
        WarrantStateFileOwner owner = WarrantStateFileOwner.ThisAgency, DateOnly? expires = null, Guid? agencyId = null)
    {
        var warrant = new WarrantFactory().Create(Database.TenantId, agencyId ?? Database.AgencyId, new WarrantDetails
        {
            TypeId = typeId,
            WarrantNumber = number,
            CourtCaseNumber = courtCase,
            IssuingCourtName = "Sample City Municipal Court",
            IssuedOn = issued,
            ReceivedOn = received,
            ExpiresOn = expires,
            SubjectNameId = subject,
            SubjectNameAsOnWarrant = "SAMPLE, PAT",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear")],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "In the county only",
            StateFileOwner = owner,
            OwnerAgencyName = owner == WarrantStateFileOwner.OtherAgency ? "Sample County Sheriff's Office" : null,
        }, _today, _clerk);
        db.Warrants.Add(warrant);
        return new Added(warrant);
    }

    private Name Person(string last, DateTime? deceased = null) =>
        new(Database.TenantId, Database.AgencyId, NameTypes.Person, $"{last}{Guid.NewGuid():N}"[..20], "PAT", null, null, null,
            new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, deceased);

    private TestTenantProvider Tenant() => new(Database.TenantId, Database.AgencyId);

    /// <summary>A context whose user holds every permission <paramref name="holds"/> allows (the hand-built default holds all).</summary>
    private AppDbContext ContextFor(Func<string, bool> holds) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            Tenant(), new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, _clerk, holds)));

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class Holding(params string[] held) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => held.Contains(permission);
        public bool IsDemoUser => false;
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

    private sealed class Editor(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
