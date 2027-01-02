using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Organization;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Real application pipeline (handlers, behaviors, validators, projections) on in-memory
/// SQLite, with two agencies in one jurisdiction and a switchable acting user, so involvement
/// and matching tests can check agency isolation (issue #118) as well as behaviour.
/// </summary>
public abstract class MasterIndexHarness : IDisposable
{
    // Per test, not static: the duplicate scan keeps per-process state keyed by jurisdiction (its
    // one-scan-at-a-time gate and the full-scan request count), so test classes running in
    // parallel must not share one.
    protected readonly Guid JurisdictionId = Guid.NewGuid();
    protected static readonly Guid AgencyA = Guid.NewGuid();
    protected static readonly Guid AgencyB = Guid.NewGuid();
    protected static readonly Guid UserA = Guid.NewGuid();
    protected static readonly Guid UserB = Guid.NewGuid();

    /// <summary>Display names the user lookup returns, by user id; empty unless a test fills it.</summary>
    protected readonly Dictionary<Guid, string> UserNames = new();

    /// <summary>Each user's agency, as the user directory knows it (an access list takes only the agency's own users).</summary>
    protected readonly Dictionary<Guid, Guid> UserAgencies = new();

    /// <summary>
    /// Each user's role as Identity would hold it, for a decision about a user other than the one acting (whether a lock's
    /// holder may still see a record, <see cref="IUserRecordAccess"/>); a user not listed sees nothing.
    /// </summary>
    protected readonly Dictionary<Guid, string> UserRoles = new();

    /// <summary>
    /// The instant by which field contacts expire and their holds end (roadmap 1.17, D19): the harness's own, so that a contact with a
    /// fixed date does not expire with the calendar. A test of the expiry moves it.
    /// </summary>
    protected DateTime ContactsJudgedAtUtc { get; set; } = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    /// <summary>The harness agencies' date (the default zone), which is the day before the UTC one in their evening.</summary>
    protected static DateTime AgencyToday => new AgencyCalendar(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)).Today;

    /// <summary>Replaces services before the provider is built; a derived class's field initializers have run by then.</summary>
    protected virtual void ConfigureServices(IServiceCollection services) { }

    /// <summary>Files the mugshot storage holds (photos, the print logo), by storage key.</summary>
    protected readonly MemoryFileStorage StoredFiles = new();

    /// <summary>How many custodians of records the agency has: none until a test says so.</summary>
    protected readonly TestRecordsCustodians Custodians = new();

    private readonly SqliteConnection _connection;
    private readonly Actor _actor = new();
    protected readonly ServiceProvider Provider;

    protected MasterIndexHarness()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        // With the audit interceptor, as AddInfrastructure registers it, so CreatedAt and
        // ModifiedAt are stamped as in production (the duplicate scan reads them). With the one that MACs audit rows only where a
        // class registers it: it needs an accounts database for its key.
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>((sp, o) => o
            .UseSqlite(_connection, sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
            // And a class's own, where it registers one: what happens between a read and its save (a write that meets another's).
            .AddInterceptors([new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), .. sp.GetServices<AuditRowMacInterceptor>(),
                .. sp.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor>()]));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddSingleton(_actor);
        services.AddScoped<ITenantProvider>(sp => new ActorTenant(sp.GetRequiredService<Actor>(), JurisdictionId));
        services.AddScoped<IModificationContext>(sp => new UserModificationContext(sp.GetRequiredService<Actor>().UserId));
        services.AddScoped<ICurrentUserContext>(sp => sp.GetRequiredService<Actor>() switch
        {
            { IsNobody: true } => new NobodySignedIn(),
            { Permissions: { } held } actor => new PermissionSetUser(held, actor.Roles, actor.Scopes, actor.IsDemoUser),
            _ => new TestCurrentUser(),
        });
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();
        services.AddScoped<ArrestFactory>(); // CreateArrestHandler needs it; AddApplication() doesn't register domain factories
        services.AddSingleton<IUserLookupService>(new TestUserNames(UserNames, UserAgencies));
        services.AddSingleton<IRecordsCustodians>(Custodians);
        services.AddSingleton<ICaseAssigneeDirectory>(new NoCaseAssignees()); // OpenCaseCommand needs one
        // A withdrawal asks the journal of carried-out orders (1.20 PR 4d-2). Nothing was carried out here; the harness that carries orders out puts the real one in its place.
        services.AddSingleton<ICourtOrderExecutor>(new NoOrderCarriedOut());
        // Everybody here belongs to an agency as their home one (UserAgencies): nobody is a member of a second.
        services.AddSingleton<IUserDirectory>(new Infrastructure.IntegrationTests.TestInfrastructure.EmptyUserDirectory());
        services.AddScoped<IUserRecordAccess>(sp => new RoleMapRecordAccess(UserRoles, sp.GetService<IUserOrganization>()));
        services.AddSingleton<IAgencyDirectory>(new Configurations.FixedAgencies(JurisdictionId, (AgencyA, "Alder Police"), (AgencyB, "Birch Police")));
        services.AddSingleton<IMugshotStorageService>(StoredFiles); // the record prints read the agency's logo
        // Closing an incident checks its linked arrests and citations (RestrictedRecordPartTests closes one).
        services.AddScoped<Modules.Records.Domain.Abstractions.ILifecyclePolicy<Incident>>(
            _ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        services.AddScoped<Modules.Records.Domain.Abstractions.IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<Modules.Records.Domain.Abstractions.IArrestRepository, Shared.Infrastructure.Arrests.EfArrestRepository>();
        services.AddScoped<Modules.Records.Domain.Abstractions.ICitationRepository, Shared.Infrastructure.Citations.EfCitationRepository>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
        // The rebuild recomputes record restrictions (roadmap 1.3), as AddInfrastructure registers it.
        services.AddTransient<IRecordRestrictionMaintenance, RecordRestrictionMaintenance>();
        services.AddSingleton<Modules.Records.Application.Release.Copies.IReleaseCopyRenderer>(new Release.TextReleaseCopyRenderer());
        services.AddSingleton<Modules.Records.Application.Release.Letters.IReleaseLetterRenderer>(new Release.TextReleaseLetterRenderer());
        services.AddSingleton<Modules.Records.Application.Arrests.Affidavits.IAffidavitRenderer>(new Release.TextReleaseCopyRenderer());
        services.AddSingleton<Modules.Records.Application.Reports.Public.IPublicOutputRenderer>(new Reports.TextPublicOutputRenderer());
        // The outbox processor's pass, as the host runs it (DeliverOutboxAsync).
        services.AddSingleton(new DomainEventTypeRegistry(typeof(IDomainEvent).Assembly));
        services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
        services.AddSingleton<IOptions<ApplicationMaintenanceOptions>>(Options.Create(new ApplicationMaintenanceOptions()));
        services.AddScoped<DeadLetterQueueWriter>();
        services.AddScoped<IUserOrganization>(sp => new ContactsExpireAsOf(ActivatorUtilities.CreateInstance<UserOrganizationResolver>(sp), () => ContactsJudgedAtUtc));
        ConfigureServices(services);

        Provider = services.BuildServiceProvider();

        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        TestAuditTombstones.CreateFunction(db);
        // Reports here open directly, as before report review (roadmap 1.1).
        TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA, AgencyB);
    }

    /// <summary>Who the harness acts as now, to put back after acting as someone else.</summary>
    protected (Guid UserId, Guid AgencyId, IReadOnlySet<string>? Permissions) Acting => (_actor.UserId, _actor.AgencyId, _actor.Permissions);

    /// <summary>
    /// Acts as <paramref name="userId"/> in <paramref name="agencyId"/>. With <see cref="Guid.Empty"/> for both, as the host's own
    /// background work, where nobody is signed in and asking who is reading, or for the user or their agency, fails (<see cref="NobodySignedIn"/>).
    /// </summary>
    protected void ActAs(Guid userId, Guid agencyId)
    {
        _actor.UserId = userId;
        _actor.AgencyId = agencyId;
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    protected T Versioned<T>(T command) where T : class => TestRecordVersions.Current(Provider, command);

    protected async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = Provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    protected async Task Send(IRequest request)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    /// <summary>
    /// Does <paramref name="act"/> as a jurisdiction administrator (roadmap 3.11, D15): an Admin's permissions and the
    /// region's settings, which no agency role holds. The actor is then as before.
    /// </summary>
    protected async Task AsRegionAdminAsync(Func<Task> act)
    {
        var (permissions, roles, scopes) = (_actor.Permissions, _actor.Roles, _actor.Scopes);
        ActWith(RolePermissions.For(RoleNames.Admin).Append(Permissions.JurisdictionSettings).ToHashSet(StringComparer.Ordinal));
        try
        {
            await act();
        }
        finally
        {
            (_actor.Permissions, _actor.Roles, _actor.Scopes) = (permissions, roles, scopes);
        }
    }

    /// <summary>The region's name linking setting (roadmap 3.11), as its administrator sets it.</summary>
    protected Task SetNameLinkingAsync(bool on) =>
        AsRegionAdminAsync(() => Send(new Modules.Records.Application.Configurations.Region.SetRegionSettingCommand(
            ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, on ? "On" : "Off", Locked: false)));

    protected async Task Publish(INotification notification)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(notification);
    }

    /// <summary>
    /// The outbox processor's next pass: every event a save's own delivery did not finish (it failed, or a handler
    /// left the event to the outbox) is delivered as the host delivers it, with no signed-in user and so with
    /// jurisdiction-wide query filters. The acting user is the same afterwards.
    /// </summary>
    protected async Task DeliverOutboxAsync()
    {
        var (userId, agencyId) = (_actor.UserId, _actor.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await new OutboxProcessor(
                Provider,
                Provider.GetRequiredService<DomainEventTypeRegistry>(),
                Provider.GetRequiredService<IApplicationActivityTracker>(),
                Provider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
                NullLogger<OutboxProcessor>.Instance).ProcessOutboxMessages(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    /// <summary>
    /// The NIBRS re-check worker's next pass (roadmap 1.15 PR 5a): every agency a setting change queued is re-checked as the
    /// host's worker does, with no signed-in user. Returns how many agencies it re-checked with every report rebuilt. The
    /// acting user is the same afterwards.
    /// </summary>
    protected async Task<int> RunNibrsRecheckQueueAsync(Shared.Infrastructure.Nibrs.NibrsRecheckWorkerOptions? options = null)
    {
        var (userId, agencyId) = (_actor.UserId, _actor.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await new Shared.Infrastructure.Nibrs.NibrsRecheckWorker(
                Provider,
                new StartedLifetime(),
                Options.Create(options ?? new Shared.Infrastructure.Nibrs.NibrsRecheckWorkerOptions()),
                NullLogger<Shared.Infrastructure.Nibrs.NibrsRecheckWorker>.Instance).RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    /// <summary>
    /// The background duplicate scan's next pass, as the host runs it, with no signed-in user. It must finish: a jurisdiction's scan that
    /// fails is only logged, and is tried again at the next pass. The acting user is the same afterwards.
    /// </summary>
    protected async Task RunNameDuplicateScanAsync()
    {
        var (userId, agencyId) = (_actor.UserId, _actor.AgencyId);
        var log = new CourtOrderRegister.CourtOrderExecutorServices.RecordingLogger<Shared.Infrastructure.Names.NameDuplicateScanService>([]);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            using var service = new Shared.Infrastructure.Names.NameDuplicateScanService(
                Provider, Options.Create(new Shared.Infrastructure.Names.NameDuplicateScanOptions()), log);
            await service.RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
        Assert.DoesNotContain(log.Lines, l => l.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    /// <summary>A host that has started, for a background worker run once by a test.</summary>
    protected sealed class StartedLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    /// <summary>
    /// The refusal drain's next pass (roadmap 1.3, D22; #505): every refused attempt queued with its "not found" row is
    /// decided and its restricted-record row written, as the host's background service does, with no signed-in user. The
    /// acting user is the same afterwards.
    /// </summary>
    protected async Task<int> DrainRefusalChecksAsync()
    {
        var (userId, agencyId) = (_actor.UserId, _actor.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await Provider.GetRequiredService<Modules.Records.Application.Common.Audit.RestrictedRefusalProcessor>()
                .DrainAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    /// <summary>The records database as it is now, as a backup holds it. The caller disposes it.</summary>
    protected SqliteConnection BackUpSqlite()
    {
        var backup = new SqliteConnection("DataSource=:memory:");
        backup.Open();
        _connection.BackupDatabase(backup);
        return backup;
    }

    /// <summary>Puts a backup in the place of the records database.</summary>
    protected void RestoreSqlite(SqliteConnection backup) => backup.BackupDatabase(_connection);

    /// <summary>
    /// Marks a record as held for a court order, as the check after a restore does (roadmap 1.20, D29): the mark is added to what the
    /// record already carries.
    /// </summary>
    protected async Task HoldForCourtOrderAsync(string recordType, Guid recordId)
    {
        await using var db = CreateDb();
        if (await db.Set<RestrictedRecord>().IgnoreQueryFilters().SingleOrDefaultAsync(r => r.RecordId == recordId) is { } mark)
            mark.Set(mark.Flags | RecordRestrictions.HeldForCourtOrder, DateTime.UtcNow);
        else
            db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(recordId, JurisdictionId, AgencyA, recordType, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Seals a record as a court order's line will (roadmap 1.20 PR 7b; 3.3 D18), or with <paramref name="sealedNow"/> false lifts the
    /// seal: the mark beside what the record already carries, in a save of its own.
    /// </summary>
    protected async Task SealAsync(string recordType, Guid recordId, bool sealedNow = true)
    {
        await using var db = CreateDb();
        var mark = await db.Set<RestrictedRecord>().SingleOrDefaultAsync(r => r.RecordId == recordId);
        if (mark is null)
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, recordType, RecordRestrictions.Sealed, DateTime.UtcNow));
        else if (sealedNow || mark.Flags != RecordRestrictions.Sealed)
            mark.Set(sealedNow ? mark.Flags | RecordRestrictions.Sealed : mark.Flags & ~RecordRestrictions.Sealed, DateTime.UtcNow);
        else
            db.Set<RestrictedRecord>().Remove(mark);
        await db.SaveChangesAsync();
    }

    private int _restrictingOrders;

    /// <summary>
    /// Puts a record under a carried-out order of nondisclosure (roadmap 1.20; 3.3 D15) without the search, the scope's two people and the journal
    /// (<c>CourtOrderRestrictTests</c> carries one out for real): the executor's own code marks it, and the order's line names <paramref name="personNameId"/> where the record stays for others
    /// (an incident, a case): somebody on no record of the test's when it does not say who.
    /// </summary>
    protected async Task RestrictFromPublicAsync(string recordType, Guid recordId, Guid? personNameId = null, string kind = CourtOrderKinds.TexasNondisclosure)
    {
        await using var db = CreateDb();
        var order = CourtOrder.Log(JurisdictionId, AgencyA, 2026, 900 + ++_restrictingOrders, CourtOrderKinds.FindAny(kind)!,
            new CourtOrderDetails("County Court", $"ND-{_restrictingOrders}", "Example", null, null, "A Petitioner", null,
                CourtOrderKinds.FindAny(kind)!.NeedsAuthority ? "Example Code 12" : null, false),
            new CourtOrderReceipt(new DateOnly(2026, 12, 10), CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
            [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, new DateOnly(2026, 12, 12), UserA, DateTime.UtcNow);
        if (recordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord)
            personNameId ??= Guid.NewGuid();
        order.AddScopeLine(recordType, recordId, null, CourtOrders.Restrict, personNameId, null, null, UserA, DateTime.UtcNow);
        db.Add(order);
        db.Entry(order.ScopeLines.Single()).Property(nameof(CourtOrderScopeLine.DoneAtUtc)).CurrentValue = DateTime.UtcNow;
        await CourtOrderMarking.PutOnAsync(db, [(recordType, recordId)], JurisdictionId, AgencyA, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    /// <summary>A context as the acting user. Dispose it.</summary>
    protected AppDbContext CreateDb() => Provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private int _incidentNumbers;

    /// <summary>
    /// A record number (incident, arrest or citation) no other in this test's database has: the prefix and a count of the numbers asked for so far,
    /// so it is the same on every run. For a test that wants a prefix of its own to look for.
    /// </summary>
    protected string NextIncidentNumber(string prefix) => $"{prefix}{++_incidentNumbers:D5}";

    protected async Task<Guid> CreateIncidentAsync(bool open = true, string? number = null)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = _actor.AgencyId,
            Details = new IncidentDetails
            {
                // Counted, not random: each test has a database of its own, so the numbers are the same on every run
                // and two never collide. A random number failed now and then, holding by chance the digits a test
                // asserted were absent (a screened phone's "512", #615) or matching another incident's in the same test.
                IncidentNum = number ?? NextIncidentNumber("26-H"),
                Description = "Master index test incident",
                LocalNum = string.Empty
            }
        });

        if (open)
        {
            incident.Open(
                new UserModificationContext(_actor.UserId),
                new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        }

        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    protected async Task<Guid> CreateLocationAsync(string street = "Main St", string city = "Austin")
    {
        var location = new LocationFactory().Create(JurisdictionId, street, city, streetNumber: "100");
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    protected async Task<Guid> CreateNameAsync(
        string last,
        string? first,
        DateTime? dob = null,
        string? dl = null,
        Guid? dlState = null,
        string? fbi = null,
        string? ssn = null,
        string? phone = null,
        string nameType = "Person")
    {
        var recordNumber = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            nameType, last, first, null, null, null, dob, dl, dlState, null, null, null, null,
            null, null, fbi, null, ssn, false, null, PrimaryPhone: phone))).RecordNumber;

        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    /// <summary>Edits a name record as the page does, by what it reads now, past the duplicate check.</summary>
    protected async Task EditNameAsync(Guid nameId, Func<UpdateNameDetailsCommand, UpdateNameDetailsCommand> change)
    {
        Name n;
        await using (var db = CreateDb())
            n = await db.Names.AsNoTracking().SingleAsync(x => x.Id == nameId);
        await Send(new AcquireNameLockCommand(nameId));
        await SendPastDuplicateCheckAsync(Versioned(change(new UpdateNameDetailsCommand(
                nameId, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.SexId, n.RaceId, n.DateOfBirth, n.DriversLicenseNumber,
                n.DriversLicenseStateId, n.HeightInches, n.WeightLbs, n.HairColorId, n.EyeColorId, n.SuffixId, n.PlaceOfBirth, n.FbiNumber, n.LocalNumber,
                n.SocialSecurityNumber, n.IsCitizen, n.DeceasedDate, PrimaryPhone: n.PrimaryPhone, PrimaryLocationId: n.PrimaryLocationId))),
            (cmd, ids, reason) => cmd with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
    }

    /// <summary>
    /// Sends a create the way an index that already holds duplicates got them (entered before the
    /// duplicate check on create, issue #128, or by a user who confirmed a different person):
    /// when the check stops it, the matches are confirmed with a reason, and a blocking match is
    /// let through by switching the acting agency to "RequireReason" for that one create. Tests
    /// of matching, merging and the duplicate queue need such pairs as their starting data.
    /// </summary>
    protected async Task<CreateNameResult> CreateNamePastDuplicateCheckAsync(CreateNameCommand command)
    {
        CreateNameResult result = null!;
        await PastDuplicateCheckAsync(
            async () => result = await Send(command),
            async (reviewed, reason) => result = await Send(command with { ReviewedMatchNameIds = reviewed, NotDuplicateReason = reason }));
        return result;
    }

    /// <summary>
    /// Sends an edit the way <see cref="CreateNamePastDuplicateCheckAsync"/> sends a create: when the
    /// duplicate check on edit (issue #128) stops it, the matches are confirmed with a reason, and a
    /// blocking match is let through for that one edit. For tests that need duplicates made by editing.
    /// </summary>
    protected Task SendPastDuplicateCheckAsync<TCommand>(TCommand command, Func<TCommand, IReadOnlyList<Guid>, string, TCommand> reviewed)
        where TCommand : IBaseRequest =>
        PastDuplicateCheckAsync(
            () => SendAny(command),
            (ids, reason) => SendAny(reviewed(command, ids, reason)));

    protected async Task SendAny(IBaseRequest request)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send((object)request);
    }

    private async Task PastDuplicateCheckAsync(Func<Task> send, Func<IReadOnlyList<Guid>, string, Task> sendReviewed)
    {
        try
        {
            await send();
        }
        catch (PossibleDuplicateNameException ex)
        {
            AgencyConfiguration? allowed = null;
            if (ex.IsBlocked)
            {
                await using var db = CreateDb();
                allowed = new AgencyConfiguration(
                    JurisdictionId, _actor.AgencyId, ConfigurationKeys.NameDuplicateIdentifierMatch, NameDuplicateIdentifierModes.RequireReason);
                db.AgencyConfigurations.Add(allowed);
                await db.SaveChangesAsync();
            }

            try
            {
                await sendReviewed(ex.Matches.Select(m => m.Candidate.NameId).ToList(), "Test data: a duplicate already in the index");
            }
            finally
            {
                if (allowed is not null)
                {
                    await using var db = CreateDb();
                    await db.AgencyConfigurations.Where(c => c.Id == allowed.Id).ExecuteDeleteAsync();
                }
            }
        }
    }

    /// <summary>Seeds the agency's defaults for a picklist type and returns the id of one value.</summary>
    protected async Task<Guid> RoleAsync(string picklistType, string value)
    {
        await Send(new SeedDefaultPicklistItemsCommand(picklistType));
        await using var db = CreateDb();
        return await db.PicklistItems
            .Where(p => p.AgencyId == _actor.AgencyId && p.PicklistType == picklistType && p.Value == value)
            .Select(p => p.Id)
            .SingleAsync();
    }

    /// <summary>
    /// Links cash stolen to the incident, so a completed property offense the test builds reports the property NIBRS asks of
    /// it (error 074, roadmap 1.10N PR 4a). Returns the involvement.
    /// </summary>
    protected async Task<Guid> LinkStolenCashAsync(Guid incidentId, long value = 120)
    {
        var cash = await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = NibrsCodes.PropertyMoney, IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
        }));
        return await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, cash.Id,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null, new ReportPropertyFactsInput { Value = value }));
    }

    /// <summary>
    /// Every column of the records database that holds one of these values, as a value of its own or within a longer text, as
    /// "Table.Column". It reads whatever tables there are, so it knows nothing of the catalog a court order or a disposal works from.
    /// </summary>
    protected async Task<List<string>> TracesAsync(IEnumerable<object> values, params string[] except)
    {
        var wanted = values.SelectMany(Written).ToList();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        await using var db = CreateDb();
        await ReadEveryRowAsync(db, (table, column, text) =>
        {
            if (!except.Contains(table) && wanted.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                found.Add($"{table}.{column}");
        });
        return [.. found];
    }

    /// <summary>How a value is written where it is kept: an id with its hyphens in a column and without them in a file's name.</summary>
    protected static string[] Written(object value) => value is Guid id ? [id.ToString("D"), id.ToString("N")] : [value.ToString()!];

    /// <summary>
    /// Every value of every table but the audit trail (which records a refusal) and the tables given, to compare before and after. Leave a table out
    /// here, never by the lines of the text: a row's version is 16 random bytes, and one of them can be a line break.
    /// </summary>
    protected async Task<string> ContentAsync(params string[] except)
    {
        var rows = new List<string>();
        await using var db = CreateDb();
        await ReadEveryRowAsync(db, (table, column, text) =>
        {
            if (table is not ("AuditTrailEntries" or "AuditEntrySubjects") && !except.Contains(table))
                rows.Add($"{table}.{column}={text}");
        });
        rows.Sort(StringComparer.Ordinal);
        return string.Join('\n', rows);
    }

    /// <summary>Every value of every row of a database, as text: its table, its column and what it says.</summary>
    protected static async Task ReadEveryRowAsync(DbContext db, Action<string, string, string> read)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        var tables = db.Model.GetEntityTypes().Where(t => t.GetTableName() is not null).Select(t => (Table: t.GetTableName()!, Schema: t.GetSchema())).Distinct();
        foreach (var (table, schema) in tables.OrderBy(t => t.Table, StringComparer.Ordinal))
        {
            await using var command = connection.CreateCommand();
            // SQLite has no schemas: the accounts' tables are in one on PostgreSQL.
            command.CommandText = schema is null || db.Database.IsSqlite() ? $"SELECT * FROM \"{table}\"" : $"SELECT * FROM \"{schema}\".\"{table}\"";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                for (var i = 0; i < reader.FieldCount; i++)
                    if (!await reader.IsDBNullAsync(i))
                        read(table, reader.GetName(i), reader.GetValue(i) switch
                        {
                            byte[] bytes => Encoding.UTF8.GetString(bytes),
                            // PostgreSQL has types of its own for these: a day reads as SQLite stores it, and a list by what is in it.
                            DateTime at => at.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture),
                            DateOnly on => on.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                            Array list => string.Join('\n', list.Cast<object?>()),
                            var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
                        });
        }
    }

    /// <summary>
    /// Writes a row straight into a table: these columns as given, the rest empty where they can be and otherwise the least
    /// their type allows, and of this agency. For a kind of row that takes a whole feature to make, where only what it names matters. Answers its id.
    /// </summary>
    protected async Task<Guid> PlantAsync(string table, params (string Column, object? Value)[] set)
    {
        await using var db = CreateDb();
        var id = Guid.NewGuid();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in db.Model.GetEntityTypes().Where(t => t.GetTableName() == table).SelectMany(t => t.GetProperties()))
        {
            var column = property.GetColumnName(StoreObjectIdentifier.Table(table, property.DeclaringType.GetSchema()))!;
            var given = set.FirstOrDefault(s => s.Column == property.Name || s.Column == column);
            var value = given.Column is not null ? given.Value : property.IsPrimaryKey() && property.ClrType == typeof(Guid) ? id
                : property.Name switch
                {
                    "JurisdictionId" => JurisdictionId,
                    "AgencyId" or "RecordedByAgencyId" or "ProposedByAgencyId" => AgencyA,
                    _ => LeastStored(property),
                };
            if (given.Column is null && property.IsColumnNullable())
                continue;
            values[column] = property.GetRelationalTypeMapping().GenerateSqlLiteral(value);
        }
        // The other rows and columns it would need are not the point: neither is checked while this row is written. (PostgreSQL checks the columns.)
        await db.Database.OpenConnectionAsync();
        var (off, on) = db.Database.IsSqlite()
            ? ("PRAGMA foreign_keys=OFF; PRAGMA ignore_check_constraints=ON", "PRAGMA foreign_keys=ON; PRAGMA ignore_check_constraints=OFF")
            : ("SET session_replication_role = replica", "RESET session_replication_role");
        await db.Database.ExecuteSqlRawAsync(off);
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", values.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", values.Values)})"
            .Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
        try
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(on);
        }
        return id;
    }

    /// <summary>A row of the list of descriptions that the release before roadmap 1.29 PR 2b-1 kept: all five values, which nothing writes any more.</summary>
    protected Task<Guid> PlantOldDescriptionAsync(Guid nameId, DateTime day, DateTime recordedAtUtc, NameDescriptors said, SourceReport? source = null, Guid? by = null) =>
        PlantAsync("NameDescriptorHistory",
            ("SubjectId", nameId), ("EffectiveDate", day.Date), ("RecordedAtUtc", recordedAtUtc), ("RecordedByUserId", by ?? UserA),
            ("SourceOwnerType", source?.OwnerType), ("SourceOwnerId", source?.OwnerId), ("HeightInches", said.HeightInches), ("WeightLbs", said.WeightLbs),
            ("HairColorId", said.HairColorId), ("EyeColorId", said.EyeColorId), ("SkinToneId", said.SkinToneId));

    /// <summary>The step of a start that copies those rows into the facts (<see cref="NameDescriptorCopy"/>), with nobody signed in. Returns how many facts it wrote.</summary>
    protected async Task<int> CopyOldDescriptionsAsync(ILogger? logger = null)
    {
        var (user, agency, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await NameDescriptorCopy.RunAsync(Provider, logger ?? new FailsOnError());
        }
        finally
        {
            ActAs(user, agency);
        }
    }

    /// <summary>The step goes on after an error, and a test that expects none has to hear of it.</summary>
    private sealed class FailsOnError : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
                throw new InvalidOperationException(formatter(state, exception), exception);
        }
    }

    /// <summary>
    /// The least a column can hold. An enum's first member can be the stand-in for a name a later release stored, which its column
    /// refuses to write (<c>NameOrStandIn</c>, roadmap 1G.0 PR 22): then the first member the column takes.
    /// </summary>
    private static object LeastStored(IProperty property)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (!type.IsEnum)
            return Least(type);
        var mapping = property.GetRelationalTypeMapping();
        foreach (var member in Enum.GetValues(type))
        {
            try
            {
                mapping.GenerateSqlLiteral(member);
                return member;
            }
            catch (InvalidOperationException)
            {
                // The column does not store this member: the next one.
            }
        }

        return Least(type);
    }

    protected static object Least(Type type) => (Nullable.GetUnderlyingType(type) ?? type) switch
    {
        var t when t == typeof(string) => string.Empty,
        var t when t == typeof(Guid) => Guid.NewGuid(),
        var t when t == typeof(byte[]) => Array.Empty<byte>(),
        var t when t == typeof(DateTime) => new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc),
        var t when t == typeof(DateOnly) => new DateOnly(2026, 11, 1),
        var t when t.IsEnum => Enum.GetValues(t).GetValue(0)!,
        var t => Activator.CreateInstance(t)!,
    };

    public virtual void Dispose()
    {
        Provider.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    protected sealed class Actor
    {
        public Guid UserId { get; set; } = UserA;
        public Guid AgencyId { get; set; } = AgencyA;

        /// <summary>No user and no agency: a background service of the host at work.</summary>
        public bool IsNobody => UserId == Guid.Empty && AgencyId == Guid.Empty;

        /// <summary>A Super user (<c>ActInRole(RoleNames.Super)</c>, in no agency), whose sign-in names no jurisdiction.</summary>
        public bool IsSuper => AgencyId == Guid.Empty && Roles?.Contains(RoleNames.Super) == true;

        /// <summary>When set, the actor holds exactly these permissions instead of an Admin's.</summary>
        public IReadOnlySet<string>? Permissions { get; set; }

        /// <summary>The roles the actor is in, for a check that names roles (a setting that lists them); none unless set.</summary>
        public IReadOnlySet<string>? Roles { get; set; }

        /// <summary>The scope of each permission held narrower than agency (roadmap 1.3, PR 5); every other is agency-wide.</summary>
        public IReadOnlyDictionary<string, PermissionScope>? Scopes { get; set; }

        /// <summary>A visitor's account of the public demo.</summary>
        public bool IsDemoUser { get; set; }
    }

    /// <summary>Whether the user acted as is a visitor of the public demo, with whatever they are given by <c>ActWith</c>.</summary>
    protected void ActAsDemoVisitor(bool demo = true) => _actor.IsDemoUser = demo;

    /// <summary>Acts with exactly <paramref name="permissions"/>: <c>null</c> restores the default Admin.</summary>
    protected void ActWith(IReadOnlySet<string>? permissions)
    {
        _actor.Permissions = permissions;
        _actor.Scopes = null;
        if (permissions is null)
            _actor.Roles = null;
    }

    /// <summary>Acts with exactly <paramref name="permissions"/>, those in <paramref name="scopes"/> held at that scope (PR 5).</summary>
    protected void ActWith(IReadOnlySet<string> permissions, IReadOnlyDictionary<string, PermissionScope> scopes)
    {
        _actor.Permissions = permissions;
        _actor.Scopes = scopes;
    }

    /// <summary>Acts in <paramref name="role"/>, holding its default permissions unless <paramref name="permissions"/> says otherwise, each agency-wide.</summary>
    protected void ActInRole(string role, IReadOnlySet<string>? permissions = null)
    {
        _actor.Roles = new HashSet<string>(StringComparer.Ordinal) { role };
        _actor.Permissions = permissions ?? RolePermissions.For(role);
        _actor.Scopes = null;
    }

    /// <summary>Acts in several roles at once, holding exactly <paramref name="permissions"/>, each agency-wide.</summary>
    protected void ActInRoles(IReadOnlySet<string> permissions, params string[] roles)
    {
        _actor.Roles = roles.ToHashSet(StringComparer.Ordinal);
        _actor.Permissions = permissions;
        _actor.Scopes = null;
    }

    /// <summary>The agency's structure as the application reads it, with field contacts judged at the harness's instant.</summary>
    private sealed class ContactsExpireAsOf(IUserOrganization inner, Func<DateTime> nowUtc) : IUserOrganization
    {
        public UserOrganization For(Guid agencyId, Guid userId) => inner.For(agencyId, userId);
        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) => inner.For(agencyId, userId, on);
        public DateOnly TodayIn(Guid agencyId) => inner.TodayIn(agencyId);
        public bool ScopesByUnit(Guid agencyId) => inner.ScopesByUnit(agencyId);
        public bool NondisclosureByPermissionOnly(Guid agencyId) => inner.NondisclosureByPermissionOnly(agencyId);
        public FieldContactRetention? FieldContactRetention(Guid agencyId) => inner.FieldContactRetention(agencyId);
        public FieldContactCutoffs FieldContactCutoffs(Guid agencyId) =>
            inner.FieldContactRetention(agencyId)?.At(nowUtc()) ?? Modules.Records.Domain.FieldContacts.FieldContactCutoffs.Unknown;
        public void Invalidate(Guid agencyId) => inner.Invalidate(agencyId);
    }

    /// <summary>Another user's access from <see cref="UserRoles"/>, with their units from the harness's organisation, if any.</summary>
    private sealed class RoleMapRecordAccess(Dictionary<Guid, string> roles, IUserOrganization? organization) : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(roles.TryGetValue(userId, out var role)
                ? RecordAccess.For(agencyId, userId, RolePermissions.For(role).Contains,
                    organization is null ? null : () => organization.For(agencyId, userId).UnitsAndAncestors,
                    permission => RolePermissions.For(role).Contains(permission) ? RolePermissions.ScopeFor(role, permission) : null,
                    () => organization?.ScopesByUnit(agencyId) == true
                        ? new ScopeUnits(true, [.. organization.For(agencyId, userId).UnitSubtree], [.. organization.For(agencyId, userId).DivisionSubtree])
                        : new ScopeUnits(false, [], []),
                    nondisclosureByPermissionOnly: organization is null ? null : () => organization.NondisclosureByPermissionOnly(agencyId),
                    fieldContactCutoffs: organization is null ? null : () => organization.FieldContactCutoffs(agencyId))
                : RecordAccess.For(agencyId, userId, static _ => false));
    }

    private sealed class NoCaseAssignees : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    protected sealed class MemoryFileStorage : IMugshotStorageService
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken)
        {
            var key = $"{jurisdictionId:N}/{mugshotId:N}{Path.GetExtension(fileName)}";
            Files[key] = content;
            return Task.FromResult(new MugshotStorageSaveResult(key, content.LongLength));
        }

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(Files.TryGetValue(storagePath, out var bytes) ? new MemoryStream(bytes) : null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken)
        {
            Files.Remove(storagePath);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The host's user context in a background service's scope (<c>BlazorCurrentUserContext</c>): it does not answer "no", it throws.
    /// Work done for the system must not ask who is reading, not even beside a check for system mode.
    /// </summary>
    protected sealed class NobodySignedIn : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => throw Asked();
        public bool HasPermission(string permission) => throw Asked();
        public PermissionScope? ScopeOf(string permission) => throw Asked();
        public bool IsDemoUser => throw Asked();

        public static InvalidOperationException Asked() => new("Nobody is signed in: background work asked who it is working for.");
    }

    private sealed class PermissionSetUser(
        IReadOnlySet<string> held, IReadOnlySet<string>? roles = null, IReadOnlyDictionary<string, PermissionScope>? scopes = null,
        bool isDemoUser = false) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roles?.Contains(roleName) == true;
        public bool HasPermission(string permission) => held.Contains(permission);
        public PermissionScope? ScopeOf(string permission)
            => !held.Contains(permission) ? null : scopes?.TryGetValue(permission, out var scope) == true ? scope : PermissionScope.Agency;
        public bool IsDemoUser => isDemoUser;
    }

    /// <summary>
    /// One jurisdiction's, whatever a worker sets. With nobody signed in it fails when asked for the user or the agency, as the host's does;
    /// for a Super user it fails when asked for the jurisdiction, as an API request's does (<c>HttpTenantProvider</c>), so a query that still
    /// applies a jurisdiction filter fails here too.
    /// </summary>
    private sealed class ActorTenant(Actor actor, Guid jurisdictionId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => actor.IsSuper ? throw new InvalidOperationException("Missing required claim: jurisdiction") : jurisdictionId;
        public Guid GetAgencyId() => actor.IsNobody ? throw NobodySignedIn.Asked() : actor.AgencyId;
        public Guid GetUserId() => actor.IsNobody ? throw NobodySignedIn.Asked() : actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}

/// <summary>The executor where no test carries an order out: its journal is empty.</summary>
internal sealed class NoOrderCarriedOut : ICourtOrderExecutor
{
    public Task<ICourtOrderRemoval> BeginAsync(
        IApplicationDbContext db, Modules.Records.Domain.Entities.CourtOrder order, bool onlyLook, CancellationToken cancellationToken, bool besideClosed = false) =>
        throw new InvalidOperationException("This harness carries no order out.");

    public Task<ICourtOrderMarking> BeginMarkingAsync(IApplicationDbContext db, Modules.Records.Domain.Entities.CourtOrder order, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This harness carries no order out.");

    public Task<bool?> WasCarriedOutAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult<bool?>(false);

    public Task SaveEndingAsync(
        IApplicationDbContext db, Modules.Records.Domain.Entities.CourtOrder order, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken) =>
        db.SaveChangesAsync(cancellationToken);
}
