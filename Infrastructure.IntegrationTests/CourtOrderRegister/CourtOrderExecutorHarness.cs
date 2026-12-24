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
        public async Task<ICourtOrderRemoval> BeginAsync(IApplicationDbContext db, CourtOrder order, bool onlyLook, CancellationToken cancellationToken) =>
            new WatchedRemoval(await inner.BeginAsync(db, order, onlyLook, cancellationToken), (AppDbContext)db, test);

        public Task<ICourtOrderMarking> BeginMarkingAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken) =>
            inner.BeginMarkingAsync(db, order, cancellationToken);
    }

    private sealed class WatchedRemoval(ICourtOrderRemoval inner, AppDbContext db, CourtOrderExecutorServices test) : ICourtOrderRemoval
    {
        public async Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
        {
            if (test.BeforePlan is { } write)
                await write(db);
            return await inner.PlanAsync(personNames, cancellationToken);
        }

        public Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken) => inner.DeleteAsync(cancellationToken);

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

    /// <summary>Carries the order out at the scope it has now.</summary>
    protected async Task CarryOutAsync(Guid orderId) =>
        await Send(new CarryOutCourtOrderCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

    /// <summary>The refusal of an order that cannot be carried out; nothing about it, and nothing it names, has changed.</summary>
    protected async Task<DomainException> RefusedAsync(Guid orderId)
    {
        var before = await ContentAsync();
        var refused = await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId));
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

    protected async Task<Arrested> ArrestWithEverythingAsync()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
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

    /// <summary>
    /// Every column of the records database that holds one of these values, as a value of its own or within a longer text, as
    /// "Table.Column". It reads whatever tables there are, so it knows nothing of the catalog the executor works from.
    /// </summary>
    protected async Task<List<string>> TracesAsync(IEnumerable<object> values, params string[] except)
    {
        var wanted = values.SelectMany(v => v is Guid id ? new[] { id.ToString("D"), id.ToString("N") } : [v.ToString()!]).ToList();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        await ReadEveryRowAsync((table, column, text) =>
        {
            if (!except.Contains(table) && wanted.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                found.Add($"{table}.{column}");
        });
        return [.. found];
    }

    /// <summary>
    /// Every value of every table but the audit trail (which records a refusal) and the tables given, to compare before and after. Leave a table out
    /// here, never by the lines of the text: a row's version is 16 random bytes, and one of them can be a line break.
    /// </summary>
    protected async Task<string> ContentAsync(params string[] except)
    {
        var rows = new List<string>();
        await ReadEveryRowAsync((table, column, text) =>
        {
            if (table is not ("AuditTrailEntries" or "AuditEntrySubjects") && !except.Contains(table))
                rows.Add($"{table}.{column}={text}");
        });
        rows.Sort(StringComparer.Ordinal);
        return string.Join('\n', rows);
    }

    private async Task ReadEveryRowAsync(Action<string, string, string> read)
    {
        await using var db = CreateDb();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        foreach (var table in db.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct().Order(StringComparer.Ordinal))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\"";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                for (var i = 0; i < reader.FieldCount; i++)
                    if (!await reader.IsDBNullAsync(i))
                        read(table, reader.GetName(i), reader.GetValue(i) switch
                        {
                            byte[] bytes => Encoding.UTF8.GetString(bytes),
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
                    _ => Least(property.ClrType),
                };
            if (given.Column is null && property.IsColumnNullable())
                continue;
            values[column] = property.GetRelationalTypeMapping().GenerateSqlLiteral(value);
        }
        // The other rows and columns it would need are not the point: neither is checked while this row is written. (PostgreSQL checks them.)
        await db.Database.OpenConnectionAsync();
        if (db.Database.IsSqlite())
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=OFF; PRAGMA ignore_check_constraints=ON");
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", values.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", values.Values)})"
            .Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
        try
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
        finally
        {
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON; PRAGMA ignore_check_constraints=OFF");
        }
        return id;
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
