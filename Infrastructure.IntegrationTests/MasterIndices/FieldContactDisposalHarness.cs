using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.FieldContacts;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Field contacts disposed of for real (roadmap 1.17, D20), over a database of the test's own: two clerks who answer for retention, the audit log
/// with its tombstones and its integrity check, and a contact that leaves something in every table that can hold something of one.
/// </summary>
public abstract class FieldContactDisposalHarness : FieldContactRetentionHarness
{
    protected static readonly Guid SecondClerk = Guid.NewGuid();

    /// <summary>A word typed in every text of <see cref="EverythingAsync"/>'s contact and beside it, and nowhere else.</summary>
    protected const string Typed = "Larkspurrow";

    protected const string ScheduleItem = "PS4125-05a";

    // Initialized before the harness builds its services.
    private readonly CourtOrderExecutorServices _executor = new();

    protected FieldContactDisposalHarness()
    {
        UserNames[SecondClerk] = "Rosa Retention";
        UserAgencies[SecondClerk] = AgencyA;
        UserRoles[SecondClerk] = RoleNames.Records;
    }

    /// <summary>Run once a confirmation holds its contacts, before it reads them again.</summary>
    protected Func<Task>? OnceHeld { get; set; }

    /// <summary>Run once everything is removed, before the commit.</summary>
    protected Func<Task>? BeforeCommit { get; set; }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<TimeProvider>(new JudgedClock(this));
        _executor.Register(services);
        services.AddSingleton<AuditEpochService>();
        services.AddSingleton<AuditBreakReporter>();
        services.AddSingleton<AuditChainSealer>();
        services.AddSingleton<AuditChainVerifier>();
        services.AddSingleton<FieldContactRemoval>();
        services.AddSingleton<IFieldContactRemoval>(sp => new WatchedRemoval(sp.GetRequiredService<FieldContactRemoval>(), this));
    }

    public override void Dispose()
    {
        base.Dispose();
        _executor.Dispose();
    }

    /// <summary>The harness's day for what a disposal is judged by (<see cref="MasterIndexHarness.ContactsJudgedAtUtc"/>), and never a time already past.</summary>
    private sealed class JudgedClock(FieldContactDisposalHarness test) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            base.GetUtcNow() is var now && test.ContactsJudgedAtUtc > now.UtcDateTime ? new DateTimeOffset(test.ContactsJudgedAtUtc) : now;
    }

    private sealed class WatchedRemoval(FieldContactRemoval inner, FieldContactDisposalHarness test) : IFieldContactRemoval
    {
        public async Task<IFieldContactRemovalRun> BeginAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
        {
            var run = await inner.BeginAsync(db, contactIds, cancellationToken);
            if (test.OnceHeld is { } act)
                await act();
            return new WatchedRun(run, test);
        }
    }

    private sealed class WatchedRun(IFieldContactRemovalRun inner, FieldContactDisposalHarness test) : IFieldContactRemovalRun
    {
        public Task RemoveAsync(IReadOnlyCollection<FieldContact> contacts, TimeZoneInfo agencyZone, DateTime nowUtc, CancellationToken cancellationToken) =>
            inner.RemoveAsync(contacts, agencyZone, nowUtc, cancellationToken);

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (test.BeforeCommit is { } act)
                await act();
            await inner.CommitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // ---- Proposing and confirming ----

    protected Task<FieldContactDisposalSavedDto> ProposeAsync(params Guid[] contacts) => ProposeAsync("Past its period", contacts);

    /// <summary>The first clerk's proposal.</summary>
    protected Task<FieldContactDisposalSavedDto> ProposeAsync(string reason, params Guid[] contacts)
    {
        As(Clerk);
        return Send(new ProposeFieldContactDisposalCommand(contacts, ScheduleItem, reason));
    }

    protected async Task<PagedDisposals> DisposalsAsync(FieldContactDisposalView view = FieldContactDisposalView.Open) =>
        new((await Send(new GetFieldContactDisposalsQuery(view))).Items);

    protected sealed record PagedDisposals(IReadOnlyList<FieldContactDisposalDto> Items)
    {
        public FieldContactDisposalDto Single => Assert.Single(Items);
    }

    /// <summary>The second clerk's confirmation, of the proposal as it stands now.</summary>
    protected async Task<FieldContactDisposalSavedDto> ConfirmAsync(Guid disposalId)
    {
        As(SecondClerk);
        return await Send(new ConfirmFieldContactDisposalCommand(disposalId, await VersionAsync(disposalId)));
    }

    protected async Task<Guid> VersionAsync(Guid disposalId)
    {
        await using var db = CreateDb();
        return await db.FieldContactDisposals.IgnoreQueryFilters().Where(d => d.Id == disposalId).Select(d => d.ContentVersion).SingleAsync();
    }

    /// <summary>Proposed by one clerk and confirmed by the other.</summary>
    protected async Task<FieldContactDisposalSavedDto> DisposeOfAsync(params Guid[] contacts) => await ConfirmAsync((await ProposeAsync(contacts)).Id);

    /// <summary>A confirmation that is refused with <paramref name="code"/>, and of the contact nothing is gone.</summary>
    protected async Task<DomainException> NotConfirmedAsync(string code, Guid disposalId, Guid contactId)
    {
        var refused = await RefusedAsync(code, () => ConfirmAsync(disposalId));
        var stored = await StoredAsync(contactId);
        Assert.Null(stored.DisposedAtUtc);
        Assert.NotEmpty(stored.Persons);
        Assert.NotNull(stored.LocationId);
        return refused;
    }

    /// <summary>
    /// An open court order that names no record yet, for a person called Jordan Sample: one that only restricts the public, from which a contact can be
    /// set aside, or one that seals, on a line of which it can be (3.3, amendment B4).
    /// </summary>
    protected CourtOrder NewOrder(bool publicOnly) => CourtOrder.Log(JurisdictionId, AgencyA, 2029, publicOnly ? 1 : 2,
        CourtOrderKinds.FindAny(publicOnly ? CourtOrderKinds.TexasNondisclosure : CourtOrderKinds.TexasJuvenileSealing)!,
        new CourtOrderDetails("County Court", "ND-1", "Example", null, null, "Jordan Sample", null, null, false),
        new CourtOrderReceipt(new DateOnly(2026, 12, 10), CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
        [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, new DateOnly(2026, 12, 12), UserA, DateTime.UtcNow);

    // ---- A contact with everything ----

    protected sealed record Everything(
        FieldContactSavedDto Contact, Guid Driver, Guid Passenger, Guid Vehicle, Guid Place, IReadOnlyList<Guid> Ids, IReadOnlyList<Guid> ClosedReports);

    /// <summary>
    /// A stop that ended in an arrest, with a text in every place one is typed, that has been through everything a contact can go through and
    /// leaves a row in every table that can hold something of it; and is expired and on the queue again.
    /// </summary>
    protected async Task<Everything> EverythingAsync()
    {
        As(Supervisor);
        var report = await CreateIncidentAsync(open: false);
        As(Officer);
        var retired = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2), phone: "9725550144");
        var survivor = await CreateNameAsync("Sample", "Jordana", dob: new DateTime(1988, 2, 2));
        var passenger = await CreateNameAsync("Other", "Olive", dob: new DateTime(1970, 6, 6));
        var vehicle = await VehicleAsync();
        var frisk = (await OptionsAsync()).Actions[0].Id;
        var entry = await StopEntryAsync($"{Typed} ran the red light") with
        {
            Narrative = $"Spoke with {Typed}", LocationDetail = $"{Typed}'s porch",
            Vehicles = [new() { VehicleId = vehicle, Description = $"{Typed} drives it" }],
            Persons =
            [
                Named(retired, FieldContactPersonRole.Driver) with { DescriptionAtTime = $"{Typed}, red coat", VehicleNumber = 1 },
                Named(passenger, FieldContactPersonRole.Passenger) with { DescriptionAtTime = $"Friend of {Typed}", VehicleNumber = 1 },
            ],
            Actions = [new(frisk, $"{Typed} kept a hand in a pocket")],
            Officers = [Reporting(Officer), Assisting(Colleague)],
        };
        var contact = await CreateAsync(entry);
        await RecordAsync(contact.Id, StopAnswers("Arrest") with
        {
            Searched = true, SearchReason = "IncidentToArrest", SearchConsented = false, ContrabandFound = true, ContrabandKind = "Alcohol",
            ContrabandDescription = $"{Typed}'s flask", ContrabandLedToArrest = false, OffenseText = $"{Typed} failed to appear",
        });
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, report);
        contact = await SubmitAsync(contact.Id);

        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedInternal, Permissions.RestrictedSensitive, Permissions.NameMerge));
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, $"{Typed} informs."));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.FieldContact, contact.Id, [Clerk, SecondClerk, Officer], []));
        await SurfacesAsync(contact, survivor, passenger, vehicle, entry.LocationId!.Value);

        As(Clerk);
        var hold = await HoldAsync(contact.Id, new DateOnly(2027, 1, 15), $"{Typed}'s appeal");
        await Send(new ReleaseFieldContactHoldCommand(contact.Id, hold.HoldId, $"{Typed}'s appeal is over"));
        await PlantBesideAsync(contact.Id, contact.RecordNumber);

        var stored = await StoredAsync(contact.Id);
        // The report it was tied to is gone, so that nothing keeps it.
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == report).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true));
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        Assert.Equal([contact.Id], await QueuedAsync());
        return new Everything(contact, survivor, passenger, vehicle, entry.LocationId!.Value,
            [.. stored.Persons.Select(p => p.Id), .. stored.Vehicles.Select(v => v.Id), hold.HoldId], [report]);
    }

    /// <summary>
    /// What the contact leaves that takes another part of the system to write: its areas, the notice that it was returned (roadmap 4.4), and events
    /// of it that were not delivered.
    /// </summary>
    private async Task PlantBesideAsync(Guid contactId, long number)
    {
        foreach (var table in new[] { "ReportAreaStamps", "ReportAreaStampHistory" })
            await PlantAsync(table, ("OwnerType", RestrictableRecordTypes.FieldContact), ("OwnerId", contactId));
        await PlantAsync("WorkNotices", ("RecordType", RestrictableRecordTypes.FieldContact), ("RecordId", contactId), ("AboutId", contactId));
        var said = $$"""{"AggregateId":"{{contactId}}","RecordNumber":{{number}},"Reason":"{{Typed}} asked"}""";
        await PlantAsync("OutboxMessages", ("Type", "FieldContactReturnedDomainEvent"), ("Content", said), ("ProcessedOnUtc", null));
        await PlantAsync("DeadLetterMessages", ("Type", "FieldContactReturnedDomainEvent"), ("Content", said));
    }

    // ---- The audit log's integrity ----

    protected Task StartIntegrityAsync() => Provider.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty: true, CancellationToken.None);

    protected async Task SealAuditLogAsync()
    {
        while (await Provider.GetRequiredService<AuditChainSealer>().SealBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    protected Task<AuditVerificationResult> VerifyAuditLogAsync() => Provider.GetRequiredService<AuditChainVerifier>().VerifyAsync(true, CancellationToken.None);
}
