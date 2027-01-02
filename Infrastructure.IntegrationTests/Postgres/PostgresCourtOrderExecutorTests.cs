using System.Diagnostics;
using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Calls;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Carrying out an order (roadmap 1.20 PR 4b) on PostgreSQL, which production runs: every question the walk asks, in every table
/// it asks it of, with the foreign keys of the real schema; and what only a server with several connections can show, another
/// request writing about the record while it goes.
/// </summary>
public sealed class PostgresCourtOrderExecutorTests : CourtOrderRestoreHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly PostgresTestDatabase? _accountsDatabase = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    private readonly TestFieldKeys _keys = new();

    protected override Action<DbContextOptionsBuilder>? Accounts => _accountsDatabase is null ? null : o => o.UseNpgsql(_accountsDatabase.ConnectionString);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
        if (_database is null || _accountsDatabase is null)
            return;
        using (var accounts = _accountsDatabase.CreateAuthContext())
            accounts.Database.EnsureCreated();
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors([new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), .. sp.GetServices<AuditRowMacInterceptor>()]).Options));
    }

    protected override void BackUpRecords() => _database!.BackUp();
    protected override void RestoreRecords() => _database!.Restore();

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _accountsDatabase?.Dispose();
        _keys.Dispose();
    }

    [PostgresFact]
    public async Task An_arrest_goes_whole_on_postgres_and_a_row_written_meanwhile_goes_too()
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        // Another request, past its own checks, commits a row about the arrest after the executor's last look and before its commit.
        Executor.AfterIntent = _ => _database!.Query(
            $"""
             INSERT INTO "RecordOutputs" SELECT * FROM jsonb_populate_record(NULL::"RecordOutputs", '{OutputOf(r.ArrestId)}'::jsonb) RETURNING "Id"::text
             """);

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var accounts = CreateAccountsDb();
        Assert.NotNull((await accounts.CourtOrderJournalEntries.SingleAsync()).CompletedAtUtc);
        Assert.Contains(Executor.Said.Lines, l => l.Message.StartsWith("Cleared 1 rows written about a removed record", StringComparison.Ordinal));
    }

    private string OutputOf(Guid arrestId) => RowOf<RecordOutput>((nameof(RecordOutput.SubjectId), arrestId));

    /// <summary>A row with these values and the least its other columns allow, as JSON the server makes a row of.</summary>
    private string RowOf<T>(params (string Property, object Value)[] set)
    {
        using var db = CreateDb();
        var values = db.Model.FindEntityType(typeof(T))!.GetProperties().Where(p => !p.IsNullable || set.Any(s => s.Property == p.Name))
            .ToDictionary(p => p.GetColumnName(), p => set.FirstOrDefault(s => s.Property == p.Name).Value ?? p.Name switch
            {
                "JurisdictionId" => JurisdictionId,
                "AgencyId" => AgencyA,
                _ => p.ClrType == typeof(byte[]) ? "" : p.ClrType.IsEnum ? 0 : Least(p.ClrType),
            });
        return System.Text.Json.JsonSerializer.Serialize(values);
    }

    /// <summary>Writes such a row past the foreign keys to what it would need and this test does not.</summary>
    private void Plant<T>(params (string Property, object Value)[] set)
    {
        string table;
        using (var db = CreateDb())
            table = db.Model.FindEntityType(typeof(T))!.GetTableName()!;
        _database!.Query(
            $"""
             SET session_replication_role = replica;
             INSERT INTO "{table}" SELECT * FROM jsonb_populate_record(NULL::"{table}", '{RowOf<T>(set)}'::jsonb) RETURNING 'done'
             """);
    }

    [PostgresFact]
    public async Task A_whole_matter_goes_on_postgres()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var citation = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await AddFileAsync(AttachmentOwnerTypes.Case, caseId);
        var held = await ArrestAsync("AR-26-HELD", "Holder", "Hal", new DateTime(1960, 1, 1));
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        await SendStateReportAsync();
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId),
            (CourtOrders.CitationRecord, citation), (CourtOrders.CaseRecord, caseId), (CourtOrders.NameRecord, r.NameId));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([r.ArrestId, r.IncidentId, citation, caseId, r.NameId, "from the till"], [.. MayNameIt, "CourtOrderSetAsides"]));
        await using var db = CreateDb();
        Assert.Equal(1, await db.Arrests.CountAsync(a => a.Id == held.ArrestId));
        Assert.True(await db.CourtOrderStoreCounts.CountAsync(c => c.OrderId == orderId) > 20);
    }

    [PostgresFact]
    public async Task A_save_that_meets_the_removal_waits_for_it_and_finds_nothing()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task<int>? other = null;
        Executor.AfterIntent = _ =>
        {
            other = Task.Run(async () =>
            {
                await using var db = CreateDb();
                return await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "AR-26-BACK"));
            });
            // It has reached the row and waits: the executor holds the record until it commits.
            WaitUntilSomebodyWaits();
        };

        await CarryOutAsync(orderId);

        Assert.Equal(0, await other!.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    /// <summary>
    /// The texts that stay (PR 5a, D23), in the types the server keeps them in: read, redacted, and redacted again after a restore. Whoever
    /// had the narrative open meanwhile waits for the order and then cannot save it back as it was.
    /// </summary>
    [PostgresFact]
    public async Task What_was_marked_is_taken_out_on_postgres_and_nobody_saves_it_back()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "The heron man ran."));
        // A second report of the same matter, with the call it was made from, goes with the arrest; the call stays.
        var second = await CreateIncidentAsync();
        var call = Guid.NewGuid();
        var context = CallRemarks.ProtectionContext(call);
        var remarks = new CallRemarksContent(null, null, null, "The heron man is on the roof.");
        Plant<CallForService>(("Id", call), ("CallNumber", "K-1"));
        Plant<CallIncidentLink>(("CallId", call), ("IncidentId", second));
        Plant<CallRemarks>(("CallId", call),
            ("Protected", @"\x" + Convert.ToHexString(await _keys.Protector.ProtectAsync(remarks.ToJson(), context, CancellationToken.None))));
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, second));
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);
        await ReadTextsAsync(orderId, "The heron man");
        BackUp();

        await using var editor = CreateDb();
        var open = await editor.Narratives.SingleAsync();
        editor.Entry(open).Property(n => n.Content).CurrentValue = "The heron man ran away.";
        Task? saved = null;
        Executor.AfterIntent = _ =>
        {
            saved ??= Task.Run(() => editor.SaveChangesAsync()); // once: there is an entry for each line
            WaitUntilSomebodyWaits();
        };
        await CarryOutAsync(orderId);
        Executor.AfterIntent = null;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => saved!.WaitAsync(TimeSpan.FromMinutes(1)));

        async Task IsRedactedAsync()
        {
            Assert.Empty(await TracesAsync(["heron man", r.ArrestId, second], [.. MayNameIt, "CourtOrderSetAsides"]));
            await using var db = CreateDb();
            Assert.Equal("[redacted] ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
            Assert.Equal(remarks with { Remarks = "[redacted] is on the roof." }, CallRemarksContent.FromJson(await _keys.Protector.RevealAsync(
                await db.CallRemarks.Select(c => c.Protected).SingleAsync(), context, CancellationToken.None)));
            Assert.Equal(0, await db.CourtOrderTextReviews.CountAsync());
        }

        await IsRedactedAsync();

        await RestoreAsync();
        Assert.Equal(new CourtOrderRestoreReport(Entries: 2, RemovedAgain: 2, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());
        await IsRedactedAsync();
        Assert.Equal(0, (await CheckAsync()).RemovedAgain);
    }

    private void WaitUntilSomebodyWaits()
    {
        // The guard is long: it is for a change that lets nobody wait any more, not for a slow machine.
        var since = Stopwatch.StartNew();
        while (_database!.Query("SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").Count == 0)
        {
            Assert.True(since.Elapsed < TimeSpan.FromMinutes(2), "Nobody waited for the row.");
            Thread.Sleep(20);
        }
    }

    /// <summary>
    /// Evidence, a hold on it and a release of one name their report with no foreign key (1.11): each save holds the report's row, so
    /// one that meets the removal waits for it and is refused, and leaves nothing that names a report that is gone.
    /// </summary>
    private async Task RefusedWhenItsReportHasGoneAsync(string what)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task? other = null;
        Executor.AfterIntent = _ =>
        {
            other = Task.Run(() => AddAsync(what, r.ArrestId));
            WaitUntilSomebodyWaits();
        };

        await CarryOutAsync(orderId);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other!.WaitAsync(TimeSpan.FromMinutes(1)));
        await using var db = CreateDb();
        Assert.Equal((0, 0, 0), (await db.EvidenceItems.IgnoreQueryFilters().CountAsync(), await db.EvidenceHolds.IgnoreQueryFilters().CountAsync(),
            await db.EvidenceHoldReleases.IgnoreQueryFilters().CountAsync()));
    }

    [PostgresFact]
    public Task Evidence_taken_in_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("an item");

    [PostgresFact]
    public Task A_hold_placed_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("a hold");

    [PostgresFact]
    public Task A_hold_released_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("a release");

    /// <summary>The other way round: the hold was first, so the order waits for it and then finds it.</summary>
    [PostgresFact]
    public async Task A_hold_placed_just_before_its_report_goes_stops_the_order()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task refused;
        await using (var db = CreateDb())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.EvidenceHolds.Add(HoldOn(r.ArrestId));
            await db.SaveChangesAsync();
            refused = Task.Run(() => CarryOutAsync(orderId));
            await Task.Run(WaitUntilSomebodyWaits);
            await transaction.CommitAsync();
        }

        await Assert.ThrowsAsync<DomainException>(() => refused.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        await using var after = CreateDb();
        Assert.Equal(r.ArrestId, (await after.EvidenceHolds.SingleAsync()).OwnerId);
    }

    private static readonly EvidencePerson Technician = new(Guid.NewGuid(), "E. Technician", "4471");

    private EvidenceHold HoldOn(Guid arrestId) => EvidenceHold.OnReport(JurisdictionId, AgencyA, InvolvementOwnerTypes.Arrest, arrestId,
        new EvidenceHoldTerms(EvidenceHoldReason.Prosecutor, null, null, "Kept for the prosecutor."), Technician, DateTime.UtcNow);

    /// <summary>What the pages' own handlers save once they have looked at the report: only the save matters here.</summary>
    private async Task AddAsync(string what, Guid arrestId)
    {
        await using var db = CreateDb();
        object added = what switch
        {
            "an item" => Naming<EvidenceItem>(arrestId),
            "a hold" => HoldOn(arrestId),
            _ => Naming<EvidenceHoldRelease>(arrestId),
        };
        db.Add(added);
        await db.SaveChangesAsync();
    }

    /// <summary>An otherwise empty row that names the arrest: it is refused before it would be written.</summary>
    private static T Naming<T>(Guid arrestId) where T : class
    {
        var row = (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
        typeof(T).GetProperty(nameof(EvidenceItem.OwnerType))!.SetValue(row, InvolvementOwnerTypes.Arrest);
        typeof(T).GetProperty(nameof(EvidenceItem.OwnerId))!.SetValue(row, arrestId);
        return row;
    }

    /// <summary>
    /// Roadmap 1.20 PR 4c, D29: a real copy of the database put back in its place, as a restore does, with the accounts and the
    /// journal as they are.
    /// </summary>
    [PostgresFact]
    public async Task What_a_restored_backup_brought_back_is_removed_again_on_postgres()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);

        var report = await CheckAsync();

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), report);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Equal(0, (await CheckAsync()).RemovedAgain);
    }

    /// <summary>
    /// An order of nondisclosure (PR 6b) puts its marks on, a restored backup from before it gets them and the order's end again, and the
    /// lift takes them off, also after a restore.
    /// </summary>
    [PostgresFact]
    public async Task Records_are_marked_and_lifted_and_both_again_after_a_restore_on_postgres()
    {
        var r = await ArrestAsync();
        BackUp();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);
        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(r.ArrestId));

        // The backup is from before the order was logged.
        await RestoreAsync();
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());
        Assert.Equal((RecordRestrictions.Nondisclosed, RecordRestrictions.Nondisclosed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);

        BackUp();
        await LiftAsync(orderId);
        Assert.Equal((RecordRestrictions.None, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        await RestoreAsync();
        Assert.Equal(new CourtOrderRestoreReport(3, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());
        Assert.Equal((RecordRestrictions.None, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        Assert.NotNull((await GetAsync(orderId)).Lift!.LiftedAtUtc);
        Assert.Equal(0, (await CheckAsync()).MarksSet);
    }

    /// <summary>
    /// Two orders of nondisclosure on one record (PR 6b): the lift of one meets the carrying out of the other, whichever comes first. The second
    /// waits for the first, sees what it did, and the record stays under the mark of the order that stands.
    /// </summary>
    [PostgresFact]
    public async Task A_lift_and_another_order_that_meet_at_a_record_leave_it_marked()
    {
        var r = await ArrestAsync();
        var orders = new List<Guid>();
        for (var i = 0; i < 3; i++)
            orders.Add(await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)));
        await CarryOutAsync(orders[0]);
        await Send(new LiftCourtOrderCommand(orders[0], null, Vacated));

        ActAs(Supervisor, AgencyA);
        await MeetAsync(await LiftOfAsync(orders[0]), meets: await CarryOutOfAsync(orders[1]));
        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(r.ArrestId));

        ActAs(UserA, AgencyA);
        await Send(new LiftCourtOrderCommand(orders[1], null, Vacated));
        ActAs(Supervisor, AgencyA);
        await MeetAsync(await CarryOutOfAsync(orders[2]), meets: await LiftOfAsync(orders[1]));
        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(r.ArrestId));
        Assert.Equal((true, true, false), ((await GetAsync(orders[0])).Lift?.LiftedAtUtc is not null, (await GetAsync(orders[1])).Lift?.LiftedAtUtc is not null,
            (await GetAsync(orders[2])).Lift is not null));
    }

    private async Task<Func<Task>> LiftOfAsync(Guid orderId)
    {
        var confirm = new ConfirmCourtOrderLiftCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version));
        return () => Send(confirm);
    }

    private async Task<Func<Task>> CarryOutOfAsync(Guid orderId)
    {
        var carryOut = await CarryOutCommandAsync(orderId);
        return () => Send(carryOut);
    }

    /// <summary>Starts <paramref name="second"/> when <paramref name="meets"/> has done its work and not committed, and lets that end once the other waits for it.</summary>
    private async Task MeetAsync(Func<Task> second, Func<Task> meets)
    {
        // It is another request: it starts here, so that nothing of the first one's own context flows into it.
        var starts = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = Task.Run(async () =>
        {
            await starts.Task;
            await second();
        });
        Executor.AfterIntent = _ =>
        {
            Executor.AfterIntent = null; // the other one's own entry comes later
            starts.SetResult();
            WaitUntilSomebodyWaits();
        };
        await meets();
        await other.WaitAsync(TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// A person is taken out of a report that stays (PR 5b), with a filing, a copy that was given out and a blotter, and out of the same again
    /// once a restored backup has put them back.
    /// </summary>
    [PostgresFact]
    public async Task A_person_goes_out_of_a_report_on_postgres_and_again_after_a_restore()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Shed", "Marlowe Quillfeather, the heron man, hid. Orson Vexley ran.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        var copy = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(copy);
        await IssueBlotterAsync(r.IncidentId, AuditSubjects.Incident);
        await DeliverOutboxAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Marlowe Quillfeather, the heron man,");
        BackUp();

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await RestoreAsync();
        Assert.NotEmpty(await PlacesOfPersonAsync(r, r.ArrestId));

        Assert.Equal(new CourtOrderRestoreReport(Entries: 3, RemovedAgain: 3, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Empty(await PlacesOfPersonAsync(r, r.ArrestId));
        await using var db = CreateDb();
        Assert.Equal(r.OtherId, (await db.CaseFilings.SingleAsync()).DefendantNameId);
        Assert.Equal("[redacted] hid. Orson Vexley ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Equal(new CourtOrderRestoreReport(3, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>
    /// An arrest stays without the person it named wrongly (PR 8b), and whoever was arrested has what was theirs: their copy, their entries, a detail of every kind,
    /// the filing. And has it again once a restored backup has put the other back.
    /// </summary>
    [PostgresFact]
    public async Task A_mistaken_identity_is_put_right_on_postgres_and_again_after_a_restore()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Shed", "Marlowe Quillfeather, the heron man, hid. Orson Vexley ran.");
        var real = await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8));
        await LearnEverythingAsync(r.ArrestId, r.OtherId, r.VictimId);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, r.PersonId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await IssueBlotterAsync(r.ArrestId);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        var arrest = await LineAsync(orderId, r.ArrestId, r.PersonId, real);
        await DecideAsync(orderId, arrest, [.. (await RowsAsync(orderId, arrest)).Rows.Select(d =>
            (d.RowId, d.Kind == NameProfileItemKinds.OrganizationContact ? CourtOrders.KeepRow : CourtOrders.MoveRow))]);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness], IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await DecideAsync(orderId, report, [.. (await RowsAsync(orderId, report)).Rows.Select(d => (d.RowId, CourtOrders.KeepRow))]);
        await LineAsync(orderId, caseId, r.PersonId, real, CourtOrders.CaseRecord, instruction: "Adviser: do.");
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Marlowe Quillfeather, the heron man,");
        BackUp();

        await CarryOutAsync(orderId);

        await IsPutRightAsync();
        await RestoreAsync();
        Assert.NotEmpty(await PlacesOfPersonAsync(r));

        Assert.Equal(new CourtOrderRestoreReport(Entries: 3, RemovedAgain: 3, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        await IsPutRightAsync();
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(new CourtOrderRestoreReport(3, 0, 0, 0, 0), await CheckAsync());

        async Task IsPutRightAsync()
        {
            Assert.Empty(await PlacesOfPersonAsync(r));
            await using var db = CreateDb();
            Assert.Equal((Guid?)real, (await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
            var copy = await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == r.ArrestId);
            Assert.Equal(("Larkwright", (DateTime?)new DateTime(1988, 8, 8)), (copy.LastOrBusinessName, copy.DateOfBirth));
            Assert.Equal(3, await db.NameInvolvements.CountAsync(x => x.NameId == real)); // on the arrest, and twice on the report
            Assert.Equal(real, (await db.CaseFilings.SingleAsync()).DefendantNameId);
            var learned = await db.Names.Where(n => n.Id == real).Select(n => new
            {
                Names = n.Aliases.Count, Dates = n.AdditionalDatesOfBirth.Count, Numbers = n.Identifiers.Count, Marks = n.ScarsMarksTattoos.Count,
                Addresses = n.Addresses.Count, Emails = n.Emails.Count, Employers = n.Employers.Count, Descriptions = db.IndexFacts.OfDescriptions().Count(f => f.SubjectId == real && f.SourceOwnerId == r.ArrestId),
            }).SingleAsync();
            Assert.Equal(new { Names = 1, Dates = 1, Numbers = 1, Marks = 1, Addresses = 1, Emails = 1, Employers = 1, Descriptions = 2 }, learned);
            Assert.Equal([real], await db.VehiclePersonLinks.Select(l => l.NameId).ToListAsync());
            Assert.Equal("[redacted] hid. Orson Vexley ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
        }
    }

    [PostgresFact]
    public async Task What_cannot_be_removed_again_is_hidden_on_postgres_until_it_can()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        await using (var db = CreateDb())
        {
            db.EvidenceHolds.Add(HoldOn(r.ArrestId));
            await db.SaveChangesAsync();
        }

        var report = await CheckAsync();

        Assert.Equal((0, 1, 1), (report.RemovedAgain, report.Unresolved, report.Held));
        Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        await using (var db = CreateDb())
        {
            Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
            await db.EvidenceHolds.IgnoreQueryFilters().ExecuteDeleteAsync();
        }

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    [PostgresFact]
    public async Task A_refused_order_changes_nothing_on_postgres()
    {
        var r = await ArrestAsync(); // the incident's own description waits for a review
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);

        await WithoutTextAsync(r.IncidentId);
        Executor.JournalFails = new IOException("No space left on device");
        Assert.Equal("court-order.journal", (await RefusedAsync(orderId)).Code); // after every row was deleted: all of them are back
        Assert.IsType<DomainException>(await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    /// <summary>A final order to seal, confirmed, whose custodian decided to clear every field the names on its records hold (PR 7b-1b, B7).</summary>
    private async Task<Guid> SealingAsync(params (string Type, Guid Id)[] records)
    {
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        foreach (var (type, id) in records)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        foreach (var line in (await GetAsync(orderId)).ScopeLines)
        {
            var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line.Id)))!;
            if (read.Fields.Count > 0)
                await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line.Id,
                    read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, Clear: true)).ToList()));
        }
        await ConfirmAsync(orderId);
        await LeaveEveryTextAsync(orderId); // the order waits for the texts beside its records (B8)
        return orderId;
    }

    /// <summary>
    /// A seal (PR 7b-1b, D18, B7) on PostgreSQL: the mark, the fields of the name that were to be cleared, and the journal, in one transaction on the real
    /// server. Somebody who saves the record at that moment waits for the order: the seal holds the record until it commits, and the save that follows
    /// leaves it sealed.
    /// </summary>
    [PostgresFact]
    public async Task A_seal_is_carried_out_on_postgres_and_a_save_that_meets_it_waits_and_leaves_the_record_sealed()
    {
        var r = await ArrestAsync();
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.FbiNumber, "730114KB6"));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Task<int>? other = null;
        Executor.AfterIntent = _ =>
        {
            other = Task.Run(async () =>
            {
                await using var db = CreateDb();
                return await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "AR-26-LATE"));
            });
            // It has reached the row and waits: the executor holds the record until it commits.
            WaitUntilSomebodyWaits();
        };

        await CarryOutAsync(orderId);

        Assert.Equal(1, await other!.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal((RecordRestrictions.Sealed, RecordRestrictions.Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        await using (var db = CreateDb())
        {
            Assert.Null(await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).Select(n => n.FbiNumber).SingleAsync());
            var order = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
            Assert.Equal(CourtOrders.CarriedOut, order.Status);
            Assert.All(order.ScopeLines, l => Assert.True(l is { DoneAtUtc: not null, JournalEntryId: not null, WasSealed: true }));
            Assert.Equal("730114KB6", Assert.Single(order.ScopeLines.SelectMany(l => l.NameFields)).Kept);
        }
        // Closed to whoever is no custodian of records, and the order with it.
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Null(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
    }

    /// <summary>
    /// A backup from before a seal, restored (PR 7b-2; B6), on the real server: the check seals the record again from the journal, empties the name's field
    /// again and carries the order out again; a lift gives the field back; and a lift that a second restore loses is never done again by the check. A seal
    /// that failed leaves nothing on the server.
    /// </summary>
    [PostgresFact]
    public async Task A_seal_that_fails_leaves_nothing_on_postgres_and_one_restored_over_is_sealed_again_and_its_lift_left_to_a_custodian()
    {
        var r = await ArrestAsync();
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.FbiNumber, "730114KB6"));
        async Task<string?> FbiAsync()
        {
            await using var db = CreateDb();
            return await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).Select(n => n.FbiNumber).SingleAsync();
        }
        async Task<CourtOrder> OrderAsync(Guid id)
        {
            await using var db = CreateDb();
            return await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == id);
        }
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Executor.JournalFails = new IOException("No space left on device");
        Assert.Equal("court-order.journal", (await RefusedAsync(orderId)).Code);
        Assert.Equal((RecordRestrictions.None, "730114KB6"), (await MarksOfAsync(r.ArrestId), await FbiAsync()));
        Executor.JournalFails = null;

        BackUp();
        await CarryOutAsync(orderId);
        Assert.Equal(RecordRestrictions.Sealed, await MarksOfAsync(r.ArrestId));
        // Carried out once: a second attempt is refused and changes nothing.
        await RefusedAsync(orderId);

        await RestoreAsync();
        Assert.Equal((RecordRestrictions.None, "730114KB6"), (await MarksOfAsync(r.ArrestId), await FbiAsync()));
        var report = await CheckAsync();

        Assert.Equal((0, 0, 1, false), (report.Unresolved, report.Held, report.MarksSet, report.NeedsAttention));
        Assert.Equal((RecordRestrictions.Sealed, null), (await MarksOfAsync(r.ArrestId), await FbiAsync()));
        var order = await OrderAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.Equal("730114KB6", Assert.Single(order.ScopeLines.SelectMany(l => l.NameFields)).Kept);
        var custodian = Acting;
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        ActAs(custodian.UserId, custodian.AgencyId);
        ActWith(Clerk);

        // The lift, on the server: the seal comes off and the name has its number again.
        await Send(new LiftCourtOrderCommand(orderId, null, "Order of 3 December 2026 vacating the sealing order"));
        await ConfirmLiftAsync(orderId);
        Assert.Equal((RecordRestrictions.None, "730114KB6"), (await MarksOfAsync(r.ArrestId), await FbiAsync()));
        Assert.False((await CheckAsync()).NeedsAttention);

        // The same backup again: it has lost the lift. The check seals, and lifts nothing on the journal's word.
        await RestoreAsync();
        report = await CheckAsync();
        Assert.True(report.NeedsAttention);
        Assert.Equal((RecordRestrictions.Sealed, null), (await MarksOfAsync(r.ArrestId), await FbiAsync()));
        Assert.True(await OrderAsync(orderId) is { IsLifted: false, IsLiftToRepeat: true });
    }
}
