using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Pins;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Locks;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The reach of an order (specification 3.3, Testing Plan; roadmap 1.20 PR 10b): one person with everything the system can hold of them at once, an order that
/// takes it away, everything that runs again afterwards, and a look into every column of every table, what is stored encrypted, every file and what the
/// journal and the log say. The looking knows nothing of the catalog the executor works from.
/// </summary>
public abstract class CourtOrderReachHarness : CourtOrderEndingHarness
{
    private readonly TestFieldKeys _keys = new();
    private readonly CourtOrderExecutorServices.RecordingLogger<ApplicationMaintenanceCoordinator> _maintenance = new([]);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        services.AddSingleton<IHostApplicationLifetime>(new StartedLifetime());
        services.AddSingleton<LockCleanupService>();
        services.AddSingleton<ILogger<ApplicationMaintenanceCoordinator>>(_maintenance);
        services.AddSingleton<ApplicationMaintenanceCoordinator>();
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    private const string Ssn = "234-56-7891";
    private const string Licence = "41872256";
    private const string StateId = "07734518";
    private const string Phone = "512-555-0147";
    private const string Email = "heron@example.test";
    private const string Employer = "Heronsgate Foundry";

    /// <summary>What says who the person is, each value in a place of its own.</summary>
    protected static readonly string[] Person =
        ["Quillfeather", "Marlowe", "1990-04-12", "04/12/1990", "4/12/1990", Ssn, Licence, Fbi, StateId, Phone, Email, Employer, "Wexcombe", "Feather, left wrist"];

    /// <summary>What the court said, which only the register keeps.</summary>
    protected static readonly string[] OfTheCourt = [Court, CauseNumber, "Elm Street", "TRN-9911223344"];

    protected override Task<Guid> ArrestedPersonAsync() =>
        CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12), dl: Licence, fbi: Fbi, ssn: Ssn, phone: Phone);

    /// <param name="Of">The arrest with everything of its own, on its report.</param>
    /// <param name="Ids">The ids of the five records and of what belongs to them alone.</param>
    /// <param name="Said">What was typed on them.</param>
    protected sealed record Matter(Arrested Of, Guid Citation, Guid Case, IReadOnlyList<object> Ids, IReadOnlyList<object> Said)
    {
        public (string Type, Guid Id)[] Records =>
        [
            (CourtOrders.ArrestRecord, Of.ArrestId), (CourtOrders.IncidentRecord, Of.IncidentId), (CourtOrders.CitationRecord, Citation),
            (CourtOrders.CaseRecord, Case), (CourtOrders.NameRecord, Of.NameId),
        ];
    }

    /// <summary>
    /// A person arrested, cited, on the report as its suspect, in the case and its filing, in what was printed, released, published, sent to the state and to the
    /// jail, in the remarks of the call, and under a second name record that was merged into theirs.
    /// </summary>
    protected async Task<Matter> MatterAsync()
    {
        var r = await ArrestWithEverythingAsync();
        await Send(new SaveNameEmailCommand(r.NameId, null, Email));
        await Send(new SaveNameEmployerCommand(r.NameId, null, Employer, null, "Caster", null, null));
        await Send(new SaveNameIdentifierCommand(r.NameId, null, await RoleAsync(PicklistTypes.NameIdentifierType, "SID"), StateId, "TX", InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameAddressCommand(r.NameId, null, await CreateLocationAsync("Weir Lane", "Example"), null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        var twin = await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12));
        await Send(new MergeNamesCommand(r.NameId, twin, [], "Quillfeather twice."));

        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", r.NameId), ("Age", "36"), ("Sex", "M"), ("Race", "W"));
        await TellAsync(r.IncidentId, "Report", "Quillfeather took it from the till.");
        var citation = await CitationAsync(r.NameId, "CT-26-ALL", r.IncidentNumber);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, citation, "Stop", "Quillfeather drove off by the weir."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await FileAsync(caseId, r.NameId, r.ArrestId);
        await Send(new ExportFilingPacketCommand(filing, 1));
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        (string Type, Guid Id)[] owners =
        [
            (AttachmentOwnerTypes.Incident, r.IncidentId), (AttachmentOwnerTypes.Citation, citation), (AttachmentOwnerTypes.Case, caseId), (AttachmentOwnerTypes.Name, r.NameId),
        ];
        foreach (var (type, id) in owners)
            await AddFileAsync(type, id);
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new PrintIncidentReportCommand(Id: r.IncidentId));
        await Send(new PrintNameReportCommand(Id: r.NameId));
        await PublishBlotterAsync(r.ArrestId, "AR-26-ALL", Guid.NewGuid());
        var held = await ArrestAsync("AR-26-HELD", "Holder", "Hal", new DateTime(1960, 1, 1));
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        await SendStateReportAsync();
        await SendToTheJailAsync(r);
        await CalledInAsync(r.IncidentId, "Quillfeather is on the roof.");
        (string Type, Guid Id)[] pages =
        [
            (PinnedRecordTypes.Arrest, r.ArrestId), (PinnedRecordTypes.Incident, r.IncidentId), (PinnedRecordTypes.Citation, citation), (PinnedRecordTypes.Case, caseId),
            (PinnedRecordTypes.Name, r.NameId),
        ];
        foreach (var (type, id) in pages)
        {
            await Send(new PinRecordCommand(type, id));
            await Send(new NoteRecentRecordCommand(type, id, RecentRecordAct.Opened));
        }
        // Past Draft, so that the reports count them.
        await Send(new OpenArrestCommand(r.ArrestId));
        await using (var db = CreateDb()) // issuing one asks for the offense and the officer, which nothing here is about
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsIssued, true));
        await DeliverOutboxAsync();
        await BuildReportFactsAsync();

        List<object> ids = [caseId, filing, twin, r.NameId];
        foreach (var id in (Guid[])[r.ArrestId, r.IncidentId, citation])
            ids.AddRange(await IdsOfAsync(id));
        return new Matter(r, citation, caseId, ids, ["AR-26-ALL", "CT-26-ALL", "behind the shed", "from the till", "by the weir", "Larkspur", "Harbour"]);
    }

    /// <summary>The arrest went to the jail, which gave it a number: the ledger, what the message said, where it stands and what came back.</summary>
    private async Task SendToTheJailAsync(Arrested r)
    {
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        var sent = InterfaceLedgerEntry.HandedOver(connection, new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail),
            "arrest-for-booking", 1, Guid.NewGuid(), RestrictableRecordTypes.Arrest, r.ArrestId, 3, "TX-1", [], ["last-name"], [r.NameId], DateTime.UtcNow);
        var said = await _keys.Protector.ProtectAsync("{\"last-name\":\"Quillfeather\"}"u8.ToArray(), InterfaceSentContent.ProtectionContext(sent.MessageId!.Value), CancellationToken.None);
        var stands = HandedOver(connection, r.ArrestId, "TX-9");
        await using var db = CreateDb();
        db.InterfaceConnections.Add(connection);
        db.InterfaceLedgerEntries.Add(sent);
        db.InterfaceSendStates.Add(stands);
        db.InterfaceSentContents.Add(InterfaceSentContent.For(stands, sent.MessageId.Value, said, DateTime.UtcNow));
        db.InterfaceOutsideReferences.Add(OutsideReference(stands));
        await db.SaveChangesAsync();
    }

    /// <summary>The call a report was made from, with what its caller said, which is stored encrypted.</summary>
    protected async Task CalledInAsync(Guid incidentId, string remarks)
    {
        var call = await PlantAsync("CallsForService", ("CallNumber", "K-1"));
        await PlantAsync("CallIncidentLinks", ("CallId", call), ("IncidentId", incidentId));
        await PlantAsync("CallRemarks", ("CallId", call), ("Protected", await _keys.Protector.ProtectAsync(
            new CallRemarksContent("Benedek Bystander", null, null, remarks).ToJson(), CallRemarks.ProtectionContext(call), CancellationToken.None)));
    }

    /// <summary>One look at everything the application keeps: each text and the place it is in.</summary>
    protected sealed record Look(IReadOnlyList<(string Place, string Text)> Found)
    {
        /// <summary>The places that say one of these.</summary>
        public IEnumerable<string> Of(IEnumerable<object> values)
        {
            var wanted = values.SelectMany(Written).ToList();
            return Found.Where(f => wanted.Any(w => f.Text.Contains(w, StringComparison.OrdinalIgnoreCase))).Select(f => f.Place).Distinct().Order(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Looks into every column of both databases, what a column holds encrypted, the files by their name and content, the journal's own files, and what the
    /// host logged.
    /// </summary>
    protected async Task<Look> LookAsync()
    {
        var found = new List<(string Place, string Text)>();
        await using (var db = CreateDb())
            await ReadEveryRowAsync(db, (table, column, text) => found.Add(($"{table}.{column}", text)));
        await using (var accounts = CreateAccountsDb())
            await ReadEveryRowAsync(accounts, (table, column, text) => found.Add(($"accounts: {table}.{column}", text)));
        found.AddRange((await OpenedAsync()).Select(o => ($"{o.Table} (opened)", o.Text)));
        found.AddRange(StoredFiles.Files.Concat(RecordFiles.Files).Select(f => ("file", $"{f.Key}\n{Encoding.UTF8.GetString(f.Value)}")));
        foreach (var file in Directory.Exists(Executor.JournalFolder) ? Directory.GetFiles(Executor.JournalFolder) : [])
            found.Add(("journal file", await File.ReadAllTextAsync(file)));
        found.AddRange(Executor.Said.Lines.Concat(_maintenance.Lines).Select(l => ("log", l.Message)));
        return new Look(found);
    }

    /// <summary>What the tables with an encrypted column hold, opened. One that is added has to be opened here, or the look would pass over what it says.</summary>
    private async Task<List<(string Table, string Text)>> OpenedAsync()
    {
        await using var db = CreateDb();
        Assert.Equal(["CallRemarks", "InterfaceMappingSamples", "InterfaceMessageContents", "InterfaceSentContents", "InterfaceSigningSecrets"],
            db.Model.GetEntityTypes().Where(t => t.FindProperty("Protected")?.ClrType == typeof(byte[])).Select(t => t.GetTableName()!).Order(StringComparer.Ordinal));
        var stored = new List<(string Table, string Context, byte[] Protected)>();
        stored.AddRange((await db.CallRemarks.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(x => ("CallRemarks", CallRemarks.ProtectionContext(x.CallId), x.Protected)));
        stored.AddRange((await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().ToListAsync())
            .Select(x => ("InterfaceSentContents", InterfaceSentContent.ProtectionContext(x.MessageId), x.Protected)));
        // The other three hold what another system sent or a secret of ours, and the seed has none.
        Assert.False(await db.InterfaceMessageContents.IgnoreQueryFilters().AnyAsync() || await db.InterfaceMappingSamples.IgnoreQueryFilters().AnyAsync());
        var opened = new List<(string, string)>();
        foreach (var (table, context, content) in stored)
            opened.Add((table, Encoding.UTF8.GetString(await _keys.Protector.RevealAsync(content, context, CancellationToken.None))));
        return opened;
    }

    /// <summary>That the look finds each of these somewhere before the order: one it cannot find would prove nothing by being absent afterwards.</summary>
    protected async Task EachIsThereAsync(IEnumerable<object> values)
    {
        var look = await LookAsync();
        Assert.Empty(values.Where(v => !look.Of([v]).Any()));
    }

    protected async Task<List<OutboxMessage>> EventsAsync()
    {
        await using var db = CreateDb();
        return await db.OutboxMessages.AsNoTracking().ToListAsync();
    }

    /// <summary>
    /// Everything that runs again after an order: every event there is, delivered once more; the read models and the report facts built again; the look for
    /// duplicates and the state's checks; the maintenance window, at a start of the host and on a request. None of it fails, and none of it finds that a
    /// removed record came back.
    /// </summary>
    protected async Task EverythingRunsAgainAsync()
    {
        await using (var db = CreateDb())
            await db.OutboxMessages.ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcessedOnUtc, (DateTime?)null)
                .SetProperty(m => m.ProcessingStartedOnUtc, (DateTime?)null).SetProperty(m => m.NextRetryOnUtc, (DateTime?)null));
        await DeliverOutboxAsync();
        Assert.All(await EventsAsync(), m => Assert.True(m.ProcessedOnUtc is not null && m.Error is null, $"{m.Type}: {m.Error}"));
        await Send(new RebuildReadModelsCommand());
        await BuildReportFactsAsync();
        await RunNameDuplicateScanAsync();
        await RunNibrsRecheckQueueAsync();

        // A window a process: one the host opens as it starts, and one that a request opens.
        var (alerts, rows) = ((await AlertsAsync()).Count, (await RowsOfTheCheckAsync()).Count);
        var window = await TheHostStartsAsync();
        await RunAsync(new SignedIn(UserA, AgencyA), async () =>
        {
            using var request = Provider.CreateScope();
            await window.RunRequestMaintenanceAsync(request.ServiceProvider, JurisdictionId);
        });
        Assert.DoesNotContain(_maintenance.Lines.Concat(Executor.Said.Lines), l => l.Level >= LogLevel.Error);
        Assert.Equal((alerts, rows), ((await AlertsAsync()).Count, (await RowsOfTheCheckAsync()).Count));
    }

    /// <summary>The maintenance of a process that starts, with nobody signed in.</summary>
    private async Task<ApplicationMaintenanceCoordinator> TheHostStartsAsync()
    {
        var window = ActivatorUtilities.CreateInstance<ApplicationMaintenanceCoordinator>(Provider);
        await RunAsync(null, () => window.RunStartupMaintenanceAsync(Provider));
        return window;
    }

    /// <summary>
    /// Puts the backup in the place of the records database and of the files, and starts the host on it (D29): what the orders took is there again, and gone
    /// once the host has started, with nothing left for a person to do but to read the alert.
    /// </summary>
    private async Task TheHostStartsOnTheBackupAsync(IEnumerable<object> gone, params Guid[] orders)
    {
        var ended = new List<string>();
        foreach (var order in orders)
            ended.Add(EndOf(await OrderInDbAsync(order)));
        await RestoreAsync();
        Assert.NotEmpty((await LookAsync()).Of(gone).Except(KeepsTheId));

        await TheHostStartsAsync();

        Assert.False(Status.Last!.NeedsAttention);
        Assert.DoesNotContain(_maintenance.Lines.Concat(Executor.Said.Lines), l => l.Level >= LogLevel.Error);
        Assert.NotEmpty(await AlertsAsync());
        for (var i = 0; i < orders.Length; i++)
            Assert.Equal(ended[i], EndOf(await OrderInDbAsync(orders[i])));
    }

    private static string EndOf(CourtOrder order) => $"{order.Year}-{order.Number} {order.KindCode} {order.Status} {order.IsReduced} {order.ClosedAtUtc:O}";

    /// <summary>The worker's pass that compares the report facts with the records, as the host runs it, with nobody signed in.</summary>
    private async Task BuildReportFactsAsync()
    {
        var acting = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            Assert.Empty((await ReportFactsWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, refresh: true, CancellationToken.None)).Failures);
        }
        finally
        {
            ActAs(acting.UserId, acting.AgencyId);
        }
    }

    /// <summary>
    /// What a request that was still running when the order was carried out leaves behind it (D31): every event of before, back among those to deliver, and
    /// delivered from what it says; then the second look, when no such request can be left.
    /// </summary>
    protected async Task WhatWasOnItsWayArrivesAsync(IReadOnlyCollection<OutboxMessage> before, Guid orderId, IEnumerable<object> ids)
    {
        await using (var db = CreateDb())
        {
            var there = await db.OutboxMessages.Select(m => m.Id).ToListAsync();
            var late = before.Where(m => !there.Contains(m.Id)).ToList();
            Assert.NotEmpty(late);
            db.OutboxMessages.AddRange(late);
            await db.SaveChangesAsync();
            var lateIds = late.Select(m => m.Id).ToList();
            await db.OutboxMessages.Where(m => lateIds.Contains(m.Id)).ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcessedOnUtc, (DateTime?)null));
        }
        await DeliverOutboxAsync();
        Assert.NotEmpty((await LookAsync()).Of(ids).Except(KeepsTheId)); // so that there is something for the second look to find
        await CompletedAsync(orderId, Due);
        await AfterCommit.RunAsync(null, CancellationToken.None);
    }

    // ---- What each database is asked: CourtOrderReachTests on SQLite, PostgresCourtOrderReachTests on the server ----

    /// <summary>The only thing that may name a removed record by its id once an order has ended (D28, D29): the order's own line, and the journal.</summary>
    protected static readonly string[] KeepsTheId = ["CourtOrderScopeLines.RecordId", "accounts: CourtOrderJournalEntries.Content", "journal file"];

    /// <summary>When the backup was made that a test puts back: before anybody logged the order, with its scope confirmed, or once it was carried out.</summary>
    protected const string Unknown = "unknown", Confirmed = "confirmed", Done = "carried out";

    /// <summary>Makes the backup if this is the moment for it.</summary>
    private void At(string moment, string? backUpAt)
    {
        if (moment == backUpAt)
            BackUp();
    }

    protected async Task A_whole_matter_and_the_person_are_gone_again_after_a_restore(string backUpAt)
    {
        var m = await MatterAsync();
        At(Unknown, backUpAt);
        var orderId = await ConfirmedAsync(m.Records);
        await ReadTextsAsync(orderId, "Quillfeather");
        At(Confirmed, backUpAt);
        await CarryOutAsync(orderId);
        At(Done, backUpAt);
        await EndAsync(orderId);
        await NobodyNamesThemAsync(m, "the order ended");

        // From after the carry-out, the backup brings back the order alone, with whom and what it was about.
        await TheHostStartsOnTheBackupAsync(backUpAt == Done ? OfTheCourt : m.Ids, orderId);

        await NobodyNamesThemAsync(m, "the host started on the backup");
        await EverythingRunsAgainAsync();
        await NobodyNamesThemAsync(m, "everything ran again");
    }

    protected async Task A_whole_matter_and_the_person_leave_nothing_behind_once_the_order_has_ended()
    {
        var m = await MatterAsync();
        await EachIsThereAsync([.. Person, .. m.Said, .. m.Ids]);
        // The seed holds what the Testing Plan names, and a table that it stops filling proves nothing any more.
        var tables = (await LookAsync()).Of([.. Person, .. m.Said, .. m.Ids]).Select(p => p.Split('.')[0]).ToHashSet();
        Assert.Empty(HeldBefore.Except(tables));
        var orderId = await ConfirmedAsync(m.Records);
        await ReadTextsAsync(orderId, "Quillfeather");
        var before = await EventsAsync();

        await CarryOutAsync(orderId);

        await NothingButTheOrderNamesThemAsync(m, "carried out");
        await EverythingRunsAgainAsync();
        await NothingButTheOrderNamesThemAsync(m, "everything ran again");
        await WhatWasOnItsWayArrivesAsync(before, orderId, m.Ids);
        await NothingButTheOrderNamesThemAsync(m, "what was on its way arrived");

        await EndAsync(orderId);

        Assert.True((await OrderInDbAsync(orderId)).IsReduced);
        await NobodyNamesThemAsync(m, "the order ended");
        await EverythingRunsAgainAsync();
        await NobodyNamesThemAsync(m, "everything ran again after the end");
    }

    /// <summary>
    /// A sealed arrest, and then an order to destroy it (B11 (4)): an order that seals is never reduced by itself, so it would name the person and the court for
    /// good. It ends with the last of its records, and once the second order has ended nothing says what either was about.
    /// </summary>
    /// <param name="backUpAt">A backup to start the host on at the end, from before the first order (<see cref="Unknown"/>) or from between the two (<see cref="Done"/>).</param>
    protected async Task A_sealed_arrest_that_a_later_order_destroys_is_forgotten_by_both_orders(string? backUpAt = null)
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        At(Unknown, backUpAt);
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await EndAsync(sealing);
        At(Done, backUpAt);
        await EachIsThereAsync([.. OfTheCourt, .. ids, .. OfTheArrest]);
        var destroying = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var before = await EventsAsync();

        await CarryOutAsync(destroying);

        Assert.Equal((true, false), ((await OrderInDbAsync(sealing)).IsReduced, (await OrderInDbAsync(destroying)).IsReduced));
        await EverythingRunsAgainAsync();
        await WhatWasOnItsWayArrivesAsync(before, destroying, ids);
        await EndAsync(destroying);
        await EverythingRunsAgainAsync();
        await NeitherOrderSaysAsync("both orders ended");
        if (backUpAt is null)
            return;

        await TheHostStartsOnTheBackupAsync(ids, sealing, destroying);

        await NeitherOrderSaysAsync("the host started on the backup");
        await EverythingRunsAgainAsync();
        await NeitherOrderSaysAsync("everything ran again");

        async Task NeitherOrderSaysAsync(string when)
        {
            var look = await LookAsync();
            Same([], look.Of([.. OfTheCourt, .. OfTheArrest]), when);
            Same(KeepsTheId, look.Of(ids), when);
            // The person's own record is not the order's to take, and only what is theirs says who they are.
            Assert.DoesNotContain(look.Of(Person), p => p.StartsWith("CourtOrder", StringComparison.Ordinal) || p.StartsWith("accounts", StringComparison.Ordinal));
        }
    }

    private static readonly string[] OfTheArrest = ["AR-26-ALL", "behind the shed", "Wexcombe", "Harbour", "Feather, left wrist", "Quillfeather ward", "123456789X"];

    /// <summary>
    /// A report that is somebody else's too: the person's arrest and name record go and they are taken out of the report (D14). A text that names them keeps
    /// the order open, one that is written while the order waits too; what is left says nothing of them.
    /// </summary>
    /// <param name="backUpAt">A backup to start the host on at the end, with the report's texts as they were.</param>
    protected async Task A_person_taken_out_of_a_report_that_stays_is_nowhere_once_the_order_has_ended(string? backUpAt = null)
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Quillfeather hid behind the shed. Vexley ran.");
        await CalledInAsync(r.IncidentId, "Quillfeather is on the roof.");
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await Send(new PrintIncidentReportCommand(Id: r.IncidentId));
        await PublishBlotterAsync(r.ArrestId, "AR-26-CO1", r.IncidentId);
        var file = await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        await DeliverOutboxAsync();
        object[] ids = [r.ArrestId, r.PersonId, r.Suspect, r.Witness, file];
        object[] person = ["Quillfeather", "Marlowe", "1990-04-12", "Wexcombe", "AR-26-CO1"];
        await EachIsThereAsync([.. person, .. ids]);
        At(Unknown, backUpAt);

        var orderId = await LogAsync(Today.AddDays(-5));
        foreach (var (type, id) in ((string, Guid)[])[(CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.PersonId)])
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await ConfirmAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId, file);
        await TellAsync(r.IncidentId, "Follow-up", "Quillfeather came back.");
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId)).Code);
        await ReadTextsAsync(orderId, "Quillfeather");
        At(Confirmed, backUpAt);
        var before = await EventsAsync();

        await CarryOutAsync(orderId);

        // Until it ends, the order says whom it took out, and which of the report's entries were theirs.
        string[] ofTheLine = ["CourtOrderLineInvolvements.InvolvementId", "CourtOrderScopeLines.PersonNameId"];
        async Task OnlyTheOrderAsync(string when, bool ended = false)
        {
            var look = await LookAsync();
            Same(ended ? [] : OfTheOrder, look.Of(person), when);
            Same(ended ? KeepsTheId : [.. KeepsTheId, .. ofTheLine], look.Of(ids), when);
        }
        await OnlyTheOrderAsync("carried out");
        await EverythingRunsAgainAsync();
        await OnlyTheOrderAsync("everything ran again");
        await WhatWasOnItsWayArrivesAsync(before, orderId, ids);
        await OnlyTheOrderAsync("what was on its way arrived");
        await EndAsync(orderId);
        await EverythingRunsAgainAsync();
        await OnlyTheOrderAsync("the order ended", ended: true);
        if (backUpAt is not null)
        {
            await TheHostStartsOnTheBackupAsync(ids, orderId);
            await OnlyTheOrderAsync("the host started on the backup", ended: true);
            await EverythingRunsAgainAsync();
            await OnlyTheOrderAsync("everything ran again after the restore", ended: true);
        }
        Same([], (await LookAsync()).Of(OfTheCourt), "the order ended");
        // The report is still the others', with what was written on it since but for what is later than the backup.
        await using var db = CreateDb();
        string[] first = ["[redacted] hid behind the shed. Vexley ran."];
        Assert.Equal(backUpAt == Unknown ? first : ["[redacted] came back.", .. first], await db.Narratives.Select(n => n.Content).Order().ToListAsync());
        Assert.Equal(2, await db.NameInvolvements.CountAsync(i => i.OwnerId == r.IncidentId && (i.NameId == r.OtherId || i.NameId == r.VictimId)));
    }

    /// <summary>
    /// An order that kept the report from the public before the person was taken out of it, and still does. It says no more whom it was about, nor by which court
    /// (specification 3.3, PR 10c); of the records that are gone it has nothing.
    /// </summary>
    protected async Task An_earlier_order_on_a_report_that_stays_forgets_the_person_with_the_later_one()
    {
        var r = await SharedReportAsync();
        object[] ids = [r.ArrestId, r.PersonId, r.Suspect, r.Witness];
        var earlier = await NondisclosureAsync(r.PersonId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        await EachIsThereAsync(ids);

        await ExpungedFromAsync(r);
        await EverythingRunsAgainAsync();

        var look = await LookAsync();
        Same(KeepsTheId, look.Of(ids), "the later order ended");
        Same([], look.Of(["Quillfeather", "Marlowe", "1990-04-12", "Wexcombe", "AR-26-CO1", .. OfTheCourt]), "the later order ended");
        var order = await OrderInDbAsync(earlier);
        Assert.Equal((CourtOrders.Verified, false, true), (order.Status, order.IsReduced, order.IsPersonForgotten));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.Nondisclosed));
    }

    private static readonly string[] HeldBefore =
    [
        "Arrests", "ArrestNameSnapshots", "ArrestChargeLinks", "ArrestTrackings", "ArrestCustodies", "ArrestReadModels", "ArrestFacts", "Incidents", "IncidentFacts", "IncidentArrestLinks",
        "Citations", "CitationFacts", "Cases", "CaseFacts", "CaseFilings", "CaseFilingPackets", "CaseFilingExports", "Names", "NameMatchKeyReadModels", "NameAliases", "NameIdentifiers",
        "NameAddresses", "NameMerges", "NameInvolvements", "VehiclePersonLinks", "Narratives", "Mugshots", "Attachments", "file", "ReleaseCopies", "ReleaseCopyFiles", "RecordOutputs",
        "PreparedPublicOutputs", "IssuedPublicOutputRecords", "NibrsSubmissionItems", "InterfaceLedgerEntries", "InterfaceSentContents (opened)", "InterfaceOutsideReferences",
        "CallRemarks (opened)", "PinnedRecords", "RecentRecords", "WorkNotices", "OutboxMessages", "DeadLetterMessages", "AuditTrailEntries", "AuditEntrySubjects",
    ];

    private static readonly string[] OfTheOrder = ["CourtOrders.SubjectDateOfBirth", "CourtOrders.SubjectName"];

    private async Task NothingButTheOrderNamesThemAsync(Matter m, string when)
    {
        var look = await LookAsync();
        Same(OfTheOrder, look.Of(Person), when);
        Same([], look.Of(m.Said), when);
        Same(KeepsTheId, look.Of(m.Ids), when);
        Assert.Empty(RecordFiles.Files);
        Assert.Empty(StoredFiles.Files);
    }

    private async Task NobodyNamesThemAsync(Matter m, string when)
    {
        var look = await LookAsync();
        Same([], look.Of([.. Person, .. OfTheCourt, .. m.Said]), when);
        Same(KeepsTheId, look.Of(m.Ids), when);
        Assert.Empty(RecordFiles.Files);
        Assert.Empty(StoredFiles.Files);
    }

    /// <param name="when">What had just happened, for whoever reads the failure.</param>
    private static void Same(IEnumerable<string> expected, IEnumerable<string> places, string when) =>
        Assert.Equal($"{when}: {string.Join(", ", expected.Order(StringComparer.Ordinal))}", $"{when}: {string.Join(", ", places)}");
}
