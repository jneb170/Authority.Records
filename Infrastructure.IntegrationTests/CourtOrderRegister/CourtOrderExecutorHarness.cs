using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Matching;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The executor (roadmap 1.20 PR 4b) as the host registers it, with an accounts database, a journal folder and a file store of
/// the test's own.
/// </summary>
public sealed class CourtOrderExecutorServices : IDisposable
{
    private readonly SqliteConnection _accounts = new("DataSource=:memory:");

    public string JournalFolder { get; } = Path.Combine(Path.GetTempPath(), "court-order-journal-" + Guid.NewGuid().ToString("N"));
    public MemoryRecordFileStore RecordFiles { get; } = new();

    /// <summary>What the pass after the commit said, for the reports a person has to read.</summary>
    public RecordingLogger<CourtOrderAfterCommit> Said { get; } = new([]);

    /// <summary>When set, writing the journal's intent throws it, as a full or read-only disk does.</summary>
    public Exception? JournalFails { get; set; }

    /// <summary>When set, the journal's files cannot be read at all.</summary>
    public Exception? JournalUnreadable { get; set; }

    /// <summary>Run after an entry's intent is on disk and before the transaction is committed.</summary>
    public Action<CourtOrderJournalEntry>? AfterIntent { get; set; }

    /// <summary>
    /// Run once the rows are deleted, before the last look and the commit, with the transaction's own context: where what another
    /// request writes meanwhile lands.
    /// </summary>
    public Func<AppDbContext, Task>? BeforeCommit { get; set; }

    /// <summary>Run just before the plan is made, with the transaction's own context: where what another process writes since the lists were read lands.</summary>
    public Func<AppDbContext, Task>? BeforePlan { get; set; }

    /// <summary>Run once the plan is made and before anything is deleted, with the transaction's own context.</summary>
    public Func<AppDbContext, Task>? BeforeDelete { get; set; }

    /// <param name="accounts">Where the accounts database is; null for one in memory.</param>
    public void Register(IServiceCollection services, Action<DbContextOptionsBuilder>? accounts = null)
    {
        services.AddSingleton<IRecordFileStore>(RecordFiles);
        services.AddSingleton<IHostEnvironment>(new TestHost(JournalFolder));
        services.AddSingleton(Options.Create(new CourtOrderOptions { JournalPath = JournalFolder }));
        services.AddSingleton<CourtOrderJournalFileStore>();
        services.AddSingleton<ICourtOrderJournalStore>(sp => new WatchedJournal(sp.GetRequiredService<CourtOrderJournalFileStore>(), this));
        services.AddSingleton<ILogger<CourtOrderAfterCommit>>(Said);
        services.AddSingleton<CourtOrderAfterCommit>();
        services.AddSingleton<ILogger<CourtOrderRestoreCheck>>(new RecordingLogger<CourtOrderRestoreCheck>(Said.Lines));
        services.AddSingleton<CourtOrderRestoreStatus>();
        services.AddSingleton<CourtOrderRestoreCheck>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.TryAddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton<AuditKeyRing>();
        // The entries an order empties each need a record of it that can be authenticated, as every entry is in production.
        services.AddSingleton<AuditSealSignal>();
        services.AddSingleton<AuditRowMacInterceptor>();
        services.AddSingleton<IAuditTombstones, AuditTombstoner>();
        services.AddSingleton<AuditAlertBook>();
        services.AddScoped<CourtOrderExecutor>();
        services.AddScoped<ICourtOrderExecutor>(sp => new WatchedExecutor(sp.GetRequiredService<CourtOrderExecutor>(), this));
        if (accounts is null)
        {
            _accounts.Open();
            using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_accounts).Options);
            db.Database.EnsureCreated();
        }
        services.AddDbContext<AuthDbContext>(accounts ?? (o => o.UseSqlite(_accounts)));
    }

    public void Dispose()
    {
        _accounts.Dispose();
        if (Directory.Exists(JournalFolder))
            Directory.Delete(JournalFolder, recursive: true);
    }

    /// <summary>Passes everything to the real journal, and lets a test fail it or look at the moment between it and the commit.</summary>
    private sealed class WatchedJournal(ICourtOrderJournalStore inner, CourtOrderExecutorServices test) : ICourtOrderJournalStore
    {
        public async Task WriteIntentAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken)
        {
            if (test.JournalFails is { } fails)
                throw fails;
            await inner.WriteIntentAsync(entry, cancellationToken);
            test.AfterIntent?.Invoke(entry);
        }

        public Task WriteCompletionAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken) =>
            inner.WriteCompletionAsync(entry, cancellationToken);

        public bool HasIntent(Guid entryId) => inner.HasIntent(entryId);
        public Task<CourtOrderJournalObjects> ReadAsync(CancellationToken cancellationToken) =>
            test.JournalUnreadable is { } fails ? Task.FromException<CourtOrderJournalObjects>(fails) : inner.ReadAsync(cancellationToken);
    }

    /// <summary>The real executor, with a moment between its deletes and its commit for a test to write in.</summary>
    private sealed class WatchedExecutor(CourtOrderExecutor inner, CourtOrderExecutorServices test) : ICourtOrderExecutor
    {
        public async Task<ICourtOrderRemoval> BeginAsync(
            IApplicationDbContext db, CourtOrder order, bool onlyLook, CancellationToken cancellationToken, bool besideClosed = false) =>
            new WatchedRemoval(await inner.BeginAsync(db, order, onlyLook, cancellationToken, besideClosed), (AppDbContext)db, test);

        public Task<ICourtOrderMarking> BeginMarkingAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken) =>
            inner.BeginMarkingAsync(db, order, cancellationToken);

        public Task<bool?> WasCarriedOutAsync(Guid orderId, CancellationToken cancellationToken) => inner.WasCarriedOutAsync(orderId, cancellationToken);

        public Task SaveEndingAsync(IApplicationDbContext db, CourtOrder order, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken) =>
            inner.SaveEndingAsync(db, order, byUserId, nowUtc, cancellationToken);
    }

    private sealed class WatchedRemoval(ICourtOrderRemoval inner, AppDbContext db, CourtOrderExecutorServices test) : ICourtOrderRemoval
    {
        public ICourtOrderMarking? Closed => inner.Closed;

        public async Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
        {
            if (test.BeforePlan is { } write)
                await write(db);
            return await inner.PlanAsync(personNames, cancellationToken);
        }

        public async Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken)
        {
            if (test.BeforeDelete is { } write)
                await write(db);
            return await inner.DeleteAsync(cancellationToken);
        }

        public void NoteEndings(IReadOnlyCollection<CourtOrder> orders) => inner.NoteEndings(orders);

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            if (test.BeforeCommit is { } write)
                await write(db);
            await inner.CommitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    public sealed class RecordingLogger<T>(List<(LogLevel Level, string Message)> lines) : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Lines => lines;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            // With what the exception says, as the console writes it.
            lock (Lines)
                Lines.Add((logLevel, exception is null ? formatter(state, exception) : $"{formatter(state, exception)}\n{exception}"));
        }
    }

    private sealed class TestHost(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>
/// Orders carried out for real over a database of the test's own, and the question every test of it ends with: does anything,
/// anywhere in the records database, still name what was removed?
/// </summary>
public abstract class CourtOrderExecutorHarness : CourtOrderCarryOutHarness
{
    // Initialized before the harness builds its services.
    protected readonly CourtOrderExecutorServices Executor = new();

    protected MemoryRecordFileStore RecordFiles => Executor.RecordFiles;

    /// <summary>Where the accounts database is; null for one in memory.</summary>
    protected virtual Action<DbContextOptionsBuilder>? Accounts => null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        Executor.Register(services, Accounts);
    }

    public override void Dispose()
    {
        base.Dispose();
        Executor.Dispose();
    }

    protected CourtOrderAfterCommit AfterCommit => Provider.GetRequiredService<CourtOrderAfterCommit>();

    protected AuthDbContext CreateAccountsDb() => Provider.CreateScope().ServiceProvider.GetRequiredService<AuthDbContext>();

    /// <summary>Carries the order out as it is now, with an answer on it: an order that takes something away waits for one (1.20 PR 10e-1, default 7).</summary>
    /// <param name="evidence">
    /// What is answered first of evidence (<see cref="CourtOrders.EvidenceAnswers"/>), and kept on the order. Null leaves the answer it has. Where nobody has given one and there is no evidence, which
    /// is what most tests are about, it answers that the order says nothing of evidence; with an item in custody the test has to say what it answers. A test of an order that nobody answered uses
    /// <see cref="RefusedAsync"/>, which answers nothing by itself.
    /// </param>
    protected async Task CarryOutAsync(Guid orderId, string? evidence = null)
    {
        if (evidence is null && (await GetAsync(orderId)).EvidenceAnswer is { Answer: null, CanBeAnswered: true } asked)
        {
            Assert.True(asked.StillHeld is null or { Count: 0 }, "Evidence is in custody on the order's records or on a report linked to them: say what is answered of it.");
            evidence = CourtOrders.EvidenceNotDirected;
        }
        await AnswerEvidenceAsync(orderId, evidence);
        await Send(await CarryOutCommandAsync(orderId));
    }

    /// <param name="stillHeld">What is said to have been shown as still in custody; null where nothing is.</param>
    protected async Task<CarryOutCourtOrderCommand> CarryOutCommandAsync(Guid orderId, IReadOnlyList<Guid>? stillHeld = null)
    {
        var order = await GetAsync(orderId);
        return new CarryOutCourtOrderCommand(orderId, Guid.Parse(order.ScopeVersion), Guid.Parse(order.Version), stillHeld);
    }

    /// <param name="left">The items it leaves to another order.</param>
    protected async Task AnswerEvidenceAsync(Guid orderId, string? answer, params Guid[] left)
    {
        if (answer is not null)
            await Send(new AnswerCourtOrderEvidenceCommand(orderId, null, answer, left));
    }

    /// <summary>The order as it is before anybody has answered what it says of evidence: no screen takes an answer back.</summary>
    protected async Task UnansweredAsync(Guid orderId)
    {
        await using var db = CreateDb();
        await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.EvidenceAnswer, (string?)null).SetProperty(o => o.EvidenceAnsweredByUserId, (Guid?)null).SetProperty(o => o.EvidenceAnsweredAtUtc, (DateTime?)null)
            .SetProperty(o => o.EvidenceLeftItemIds, (string?)null));
    }

    /// <summary>The refusal of an order that cannot be carried out; nothing about it, and nothing it names, has changed but for what is answered first.</summary>
    /// <param name="evidence">What is answered first of evidence; null leaves what it has, which is no answer until one is given.</param>
    protected async Task<DomainException> RefusedAsync(Guid orderId, string? evidence = null)
    {
        await AnswerEvidenceAsync(orderId, evidence);
        var before = await ContentAsync();
        var carryOut = await CarryOutCommandAsync(orderId);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(carryOut));
        Assert.Equal(before, await ContentAsync());
        return refused;
    }

    /// <summary>
    /// What an incident says in prose, taken off it: an order waits until somebody has read the text of a report that stays (D23), which
    /// is not what most tests are about.
    /// </summary>
    protected async Task WithoutTextAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, string.Empty));
    }

    /// <summary>
    /// A final order of nondisclosure, confirmed, that restricts <paramref name="records"/> for <paramref name="personNameId"/>, and is carried out
    /// next (roadmap 1.20 PR 6b, D15).
    /// </summary>
    protected Task<Guid> NondisclosureAsync(Guid personNameId, params (string Type, Guid Id)[] records) =>
        RestrictingAsync(CourtOrderKinds.TexasNondisclosure, null, personNameId, records);

    /// <summary>The same, by an order of the given kind; one of no state's own cites its law itself.</summary>
    protected async Task<Guid> RestrictingAsync(string kind, string? authority, Guid personNameId, params (string Type, Guid Id)[] records)
    {
        var orderId = await LogAsync(Today.AddDays(-5), kind, authority);
        foreach (var (type, id) in records)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Restrict,
                CourtOrders.NeedsPerson(CourtOrders.Restrict, type) ? personNameId : null));
        await ConfirmAsync(orderId);
        return orderId;
    }

    /// <summary>A confirmed order of nondisclosure with no line: all it reaches is a warrant for the person, which is handled by hand.</summary>
    protected async Task<Guid> WarrantOrderAsync(Record r)
    {
        var options = await Send(new GetWarrantOptionsQuery());
        var warrant = (await Send(new CreateWarrantCommand(new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id,
            WarrantNumber = "MC-2026-0118",
            CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = Today.AddDays(-10),
            ReceivedOn = Today.AddDays(-9),
            SubjectNameId = r.NameId,
            SubjectNameAsOnWarrant = "QUILLFEATHER, MARLOWE",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear (traffic)", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount,
            BondAmount = 425m,
            BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            CautionIds = [],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        }))).Id;
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasNondisclosure);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.WarrantRecord, warrant)], CourtOrders.HandledByHand, "Told the court."));
        await ConfirmAsync(orderId);
        return orderId;
    }

    protected const string Vacated = "Order of 14 November 2026 vacating the order of nondisclosure";

    protected async Task ConfirmLiftAsync(Guid orderId)
    {
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderLiftCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version)));
        ActAs(asker.UserId, asker.AgencyId);
    }

    /// <summary>A later order lifts it (D20): asked for by one person and confirmed by another.</summary>
    protected async Task LiftAsync(Guid orderId)
    {
        await Send(new LiftCourtOrderCommand(orderId, null, Vacated));
        await ConfirmLiftAsync(orderId);
    }

    protected async Task<RecordRestrictions> MarksOfAsync(Guid recordId)
    {
        await using var db = CreateDb();
        return (await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.RecordId == recordId))?.Flags
            ?? RecordRestrictions.None;
    }

    protected Task<CourtOrderTextReviewDto> TextsAsync(Guid orderId) => Send(new GetCourtOrderTextReviewQuery(orderId));

    /// <summary>
    /// Beside an order that seals (B8), whoever is signed in answers for every text nobody has answered, the same for all: each is left as it is. How many
    /// there were.
    /// </summary>
    protected async Task<int> LeaveEveryTextAsync(Guid orderId)
    {
        var review = await TextsAsync(orderId);
        var open = review.Texts.Where(t => t.Decision is null).ToList();
        foreach (var text in open)
            await Send(new LeaveCourtOrderTextCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));
        return open.Count;
    }

    /// <summary>
    /// Reads every text the order waits for, as the clerk does: each of these words is taken out wherever a text says it, and a text
    /// that says none of them is confirmed.
    /// </summary>
    protected async Task ReadTextsAsync(Guid orderId, params string[] marked)
    {
        var review = await TextsAsync(orderId);
        foreach (var text in review.Texts.Where(t => t.Decision is null && !t.IsFile))
        {
            var spans = marked.SelectMany(m => PlacesOf(text.Text, m)).ToList();
            if (spans.Count > 0)
                await Send(new RedactCourtOrderTextCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion, spans));
            else
                await Send(new ConfirmCourtOrderTextCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));
        }
    }

    protected static IEnumerable<CourtOrderTextSpan> PlacesOf(string text, string words)
    {
        for (var at = text.IndexOf(words, StringComparison.Ordinal); at >= 0; at = text.IndexOf(words, at + words.Length, StringComparison.Ordinal))
            yield return new CourtOrderTextSpan(at, words.Length);
    }

    protected async Task<Guid> ChargeAsync()
    {
        await using var db = CreateDb();
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "CRIMINAL TRESPASS", "Trespass", "B", "Property", "90J",
            OffenseLevel.ClassBMisdemeanor, false, "PC", "30.05(d)(1)", "57070020");
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>An arrest with everything of its own a report can have, on an incident with no text, and what it told the indices.</summary>
    protected sealed record Arrested(
        Guid IncidentId, long IncidentNumber, Guid ArrestId, Guid NameId, Guid OtherNameId, Guid WitnessId, Guid VehicleId, Guid PhotoId, Guid KeptPhotoId);

    /// <summary>The name record of whoever <see cref="ArrestWithEverythingAsync"/> arrests.</summary>
    protected virtual Task<Guid> ArrestedPersonAsync() => CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));

    protected async Task<Arrested> ArrestWithEverythingAsync()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var nameId = await ArrestedPersonAsync();
        var otherId = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var witnessId = await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7));
        // A photo of the person that no arrest brought.
        var kept = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, nameId, "licence.jpg", "image/jpeg", TestUploads.Jpeg(), MakePrimary: true));

        var number = await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-30).AddHours(10), [incidentNumber], "AR-26-ALL",
            PrimaryIncidentId: incidentId, ChargeIds: [await ChargeAsync()]));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();

        // The numbers that followed the arrest to the jail and the state (post-MVP item 5).
        Guid line;
        await using (var db = CreateDb())
            line = await db.ArrestChargeLinks.Where(l => l.ArrestId == arrestId).Select(l => l.Id).SingleAsync();
        await Send(new SaveArrestTrackingCommand(arrestId, null, "B-118", "123456789X", "5123456", [new ArrestChargeNumbersInput(line, ["A001"])]));
        await Send(new SaveArrestCustodyCommand(arrestId, null, ArrestCustodyAnswers.Hospital, PlaceName: "Quillfeather ward, City Hospital"));

        const string arrest = InvolvementOwnerTypes.Arrest;
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", "Quillfeather was found behind the shed."));
        var photo = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrestId, "booking.jpg", "image/jpeg", TestUploads.Jpeg(), MakePrimary: true));
        await using (var uploads = new TestUploads())
            await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Arrest, arrestId, await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Shed"));
        await Send(new LinkNameInvolvementCommand(arrest, arrestId, witnessId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        // What the indices learned from the arrest, on two people and a vehicle.
        await Send(new SaveNameAliasCommand(nameId, null, null, "Wexcombe", "Mo", null, arrest, arrestId));
        await Send(new SaveNameAliasCommand(otherId, null, null, "Harbour", "Ody", null, arrest, arrestId));
        await Send(new SaveNameAliasCommand(otherId, null, null, "Harbin", "Odie", null)); // from nowhere: hers to keep
        await Send(new SaveNameScarMarkTattooCommand(nameId, null, null, null, "Feather, left wrist", arrest, arrestId));
        await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddDays(-30), 71, 180, null, null, null, arrest, arrestId));
        var vehicle = (await Send(new CreateVehicleCommand(
            new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
                PrimaryColorCode = "SIL",
            },
            CreatedFromOwnerType: arrest, CreatedFromOwnerId: arrestId))).Id;
        await Send(new LinkVehiclePersonCommand(vehicle, nameId, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.Report,
            SourceOwnerType: arrest, SourceOwnerId: arrestId));
        await DeliverOutboxAsync();
        await using (var db = CreateDb())
        {
            // One event of the arrest that nothing could deliver.
            db.DeadLetterMessages.Add(DeadLetterMessage.From(await db.OutboxMessages.FirstAsync(m => m.AggregateId == arrestId)));
            await db.SaveChangesAsync();
        }
        return new Arrested(incidentId, incidentNumber, arrestId, nameId, otherId, witnessId, vehicle, photo, kept);
    }

    /// <param name="Merge">The merge that moved an alias the arrest told from the witness to somebody else's record.</param>
    /// <param name="Kept">The pair that an alias from no report makes too: of the arrest's other person, merged since.</param>
    /// <param name="KeptEvidence">On what that pair was matched, of which nothing was the arrest's.</param>
    /// <param name="Still">A pair with that same person that is open: a number the arrest told made it, and their name and date of birth do too.</param>
    protected sealed record Matched(Guid Merge, Guid Kept, string KeptEvidence, Guid Still);

    /// <summary>Two pairs that only an alias told by the arrest makes, one before a merge moved it and one after, and two that stand without what it told.</summary>
    protected async Task<Matched> MatchedByTheArrestAsync(Arrested r)
    {
        await Send(new SaveNameAliasCommand(r.WitnessId, null, null, "Zabrowski", "Tamsin", null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        var alike = await CreateNameAsync("Zabrowski", "Tamsin", new DateTime(1982, 6, 7));
        var survivor = await CreateNameAsync("Ostrander", "Viola", new DateTime(1955, 1, 9));
        var second = await CreateNameAsync("Harbin", "Odie", new DateTime(1971, 2, 3));
        await RunNameDuplicateScanAsync();
        async Task<List<NameDuplicateCandidate>> OfAsync(Guid nameId)
        {
            await using var db = CreateDb();
            return await db.NameDuplicateCandidates.AsNoTracking().Where(c => c.FirstNameId == nameId || c.SecondNameId == nameId).ToListAsync();
        }
        Assert.True(Assert.Single(await OfAsync(alike)).Involves(r.WitnessId));
        var kept = Assert.Single(await OfAsync(second));
        Assert.True(kept.Involves(r.OtherNameId));
        await Send(new MergeNamesCommand(r.OtherNameId, second, [], "The same person.", kept.Id));
        var merge = (await Send(new MergeNamesCommand(survivor, r.WitnessId, [], "The same person."))).MergeId;
        var third = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        await Send(new SaveNameIdentifierCommand(r.OtherNameId, null, sid, "0123456", "TX", InvolvementOwnerTypes.Arrest, r.ArrestId));
        await SendPastDuplicateCheckAsync(new SaveNameIdentifierCommand(third, null, sid, "0123456", "TX"),
            (command, ids, reason) => command with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
        await RunNameDuplicateScanAsync();
        Assert.Contains(await OfAsync(alike), p => p.Involves(survivor));
        var still = Assert.Single(await OfAsync(third));
        Assert.Equal((MatchStrength.Definitive, "SID,NAME_DOB"), (still.Strength, still.EvidenceCodes));
        await using var after = CreateDb();
        Assert.Equal(4, await after.NameDuplicateCandidates.CountAsync());
        Assert.Contains(await after.NameMerges.Select(m => m.EvidenceCodes).ToListAsync(), codes => codes.Length > 0);
        return new Matched(merge, kept.Id, kept.EvidenceCodes, still.Id);
    }

    protected async Task AssertMatchedOnWhatIsLeftAsync(Matched matched)
    {
        await using var db = CreateDb();
        var pairs = await db.NameDuplicateCandidates.IgnoreQueryFilters().ToDictionaryAsync(c => c.Id);
        Assert.Equal(2, pairs.Count);
        Assert.Equal((NameDuplicateStatuses.Merged, matched.KeptEvidence), (pairs[matched.Kept].Status, pairs[matched.Kept].EvidenceCodes));
        var still = pairs[matched.Still];
        Assert.Equal((NameDuplicateStatuses.Open, MatchStrength.Strong, "NAME_DOB"), (still.Status, still.Strength, still.EvidenceCodes));
        var merges = await db.NameMerges.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(2, merges.Count);
        Assert.All(merges, m => Assert.Equal((string.Empty, "The same person."), (m.EvidenceCodes, m.Reason)));
    }

    /// <summary>As if the order had been carried out this long ago; null for one whose pass after the commit never ran.</summary>
    protected async Task CompletedAsync(Guid orderId, TimeSpan? ago)
    {
        await using var accounts = CreateAccountsDb();
        await accounts.CourtOrderJournalEntries.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, ago is { } a ? DateTime.UtcNow - a : (DateTime?)null));
    }

    /// <summary>When the second look is due: no request that was running at the commit can be left.</summary>
    protected static TimeSpan Due => CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1);

    /// <summary>The table that names a removed record by design: the order itself.</summary>
    protected static readonly string[] MayNameIt = ["CourtOrderScopeLines"];

    /// <summary>
    /// The booking number that a jail gave an arrest it was sent (roadmap 1G.0 PR 13b), as the interface engine writes it.
    /// </summary>
    protected static InterfaceOutsideReference OutsideReference(InterfaceConnection connection, Guid arrestId, string number = "26-000001") =>
        OutsideReference(HandedOver(connection, arrestId), number);

    internal static InterfaceOutsideReference OutsideReference(InterfaceSendState state, string number = "26-000001") =>
        InterfaceOutsideReference.Of(state, InterfaceReferenceKind.BookingNumber, number, DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow);

    /// <summary>Where an arrest stands with a jail that was handed it, once it answered with <paramref name="reference"/>, or while the message is on its way.</summary>
    internal static InterfaceSendState HandedOver(InterfaceConnection connection, Guid arrestId, string? reference = null)
    {
        var state = InterfaceSendState.Due(connection, "arrest-for-booking", RestrictableRecordTypes.Arrest, arrestId, DateTime.UtcNow);
        HandOver(state, reference);
        return state;
    }

    protected static void HandOver(InterfaceSendState state, string? reference = null)
    {
        state.Claim(3, DateTime.UtcNow);
        state.HandOver("a");
        if (reference is not null)
            state.Delivered(1, reference, DateTime.UtcNow);
    }

    /// <summary>The jail says something of the arrest: the booking number it is shown with then, or null where nothing was put beside it.</summary>
    protected async Task<string?> JailSaysAsync(InterfaceConnection connection, Guid arrestId, string number)
    {
        await using var db = CreateDb();
        using (SystemAccess.Begin())
        {
            var state = await db.InterfaceSendStates.IgnoreQueryFilters().SingleAsync(s => s.ConnectionId == connection.Id && s.RecordId == arrestId);
            await OutsideReferences.SayAsync(db, state, InterfaceReferenceKind.BookingNumber, number, DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow, CancellationToken.None);
            await db.SaveChangesAsync();
        }
        return (await db.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.ConnectionId == connection.Id && r.RecordId == arrestId))?.Value;
    }

    /// <summary>The id of every row of a table that names the record in one of these columns: what must be gone with it.</summary>
    protected async Task<List<object>> IdsOfAsync(Guid recordId)
    {
        await using var db = CreateDb();
        var found = new List<object> { recordId };
        found.AddRange((await db.ArrestChargeLinks.IgnoreQueryFilters().Where(x => x.ArrestId == recordId).Select(x => x.Id).ToListAsync()).Cast<object>());
        found.AddRange((await db.ArrestTrackings.IgnoreQueryFilters().Where(x => x.ArrestId == recordId).ToListAsync())
            .SelectMany(x => x.Suffixes.Select(s => (object)s.Id).Append(x.Id)));
        found.AddRange((await db.ArrestCustodies.IgnoreQueryFilters().Where(x => x.ArrestId == recordId).Select(x => x.Id).ToListAsync()).Cast<object>());
        found.AddRange((await db.NarrativeLinks.IgnoreQueryFilters().Where(x => x.OwnerId == recordId).Select(x => x.NarrativeId).ToListAsync()).Cast<object>());
        found.AddRange((await db.MugshotLinks.IgnoreQueryFilters().Where(x => x.OwnerId == recordId).Select(x => x.MugshotId).ToListAsync()).Cast<object>());
        found.AddRange((await db.Attachments.IgnoreQueryFilters().Where(x => x.OwnerId == recordId).Select(x => x.Id).ToListAsync()).Cast<object>());
        found.AddRange((await db.NameInvolvements.IgnoreQueryFilters().Where(x => x.OwnerId == recordId).Select(x => x.Id).ToListAsync()).Cast<object>());
        return found;
    }
}
