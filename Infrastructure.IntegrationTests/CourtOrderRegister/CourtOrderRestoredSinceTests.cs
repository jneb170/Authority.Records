using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What somebody wrote on a record that a restored backup had brought back, before the check hid it, and that the journal therefore does not
/// name (roadmap 1.20 PR 4d-2; the owner's answers of 28 December 2026): a case opened on the incident goes with it, and another agency's own
/// log of a print of the name record stays. Each is told of in an alert on the log of the agency it concerns.
/// </summary>
public sealed class CourtOrderRestoredSinceTests : CourtOrderRestoreHarness
{
    private static readonly AgencyUserDto Opener = new(Guid.NewGuid(), "Imogen Thackeray", null, true, []);

    /// <summary>Whether the directory has the name of whoever acts here.</summary>
    private bool _openerIsKnown = true;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IUserDirectory>(new OneUser(() => _openerIsKnown ? Opener with { UserId = Acting.UserId } : Opener));
    }

    private sealed class OneUser(Func<AgencyUserDto> user) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>([user()]);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private async Task<List<AuditAlert>> AlertsOfAsync(string kind)
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.AuditAlerts.AsNoTracking().Where(a => a.Kind == kind).ToListAsync();
    }

    private string LogOf(Guid agencyId) => AuditChains.For(AuditCategories.AuditRead, JurisdictionId, agencyId);

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a user who is gone from the directory: the alert says when alone
    public async Task A_case_opened_on_the_restored_incident_goes_with_it_and_the_alert_names_it(bool openerIsKnown)
    {
        _openerIsKnown = openerIsKnown;
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, incidentId));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        DateTime opened;
        await using (var db = CreateDb())
            opened = (await db.Cases.IgnoreQueryFilters().SingleAsync(c => c.Id == caseId)).OpenedAtUtc;

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        await using (var db = CreateDb())
        {
            Assert.Empty(await db.Cases.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await db.Incidents.IgnoreQueryFilters().ToListAsync());
        }
        Assert.Empty(await TracesAsync([caseId, incidentId], MayNameIt));

        // On the agency's own log, which another agency's administrators do not read: by when it was opened and by whom, never by the
        // report's number, which is what the order removed.
        var alert = Assert.Single(await AlertsOfAsync(AuditAlertKinds.RestoredCaseRemoved));
        Assert.Equal(LogOf(AgencyA), alert.ChainId);
        var zone = Provider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(AgencyA);
        var at = TimeZoneInfo.ConvertTimeFromUtc(opened, zone).ToString("MMMM d, yyyy 'at' h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"the case opened on {at} {AgencyTimeZone.Abbreviation(zone, opened)}{(openerIsKnown ? " by Imogen Thackeray" : string.Empty)}.", alert.Detail, StringComparison.Ordinal);
        Assert.Contains("Whoever worked on it has to be told.", alert.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(alert.Detail!.Split(' ', '.', ',', ';'), word => Guid.TryParse(word, out _));

        var row = Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
        Assert.Contains("A case was opened on a report after a backup had brought it back", row.Message, StringComparison.Ordinal);
        Assert.Contains("\"casesOpenedSince\":1", row.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(new[] { caseId, incidentId }, id => $"{row.Message}{row.Payload}".Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));

        // Nothing is left to do, and the look after it finds nothing of the case either.
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Single(await AlertsOfAsync(AuditAlertKinds.RestoredCaseRemoved));
    }

    [Fact]
    public async Task Another_agencys_log_of_a_print_of_the_restored_name_stays_and_its_administrator_is_told()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        // Printed by the other agency while the record was back: by itself, and as one of several on one print. And printed by this agency.
        var theirs = await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("SubjectId", name), ("Year", 2026), ("Number", 41L));
        var several = await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("Year", 2026), ("Number", 42L));
        var listed = await PlantAsync("RecordOutputSubjects", ("AgencyId", AgencyB), ("RecordOutputId", several), ("RecordId", name));
        var ours = await PlantAsync("RecordOutputs", ("SubjectId", name), ("Year", 2026), ("Number", 7L));

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        await AssertLeftAsync();
        var alert = Assert.Single(await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog));
        Assert.Equal(LogOf(AgencyB), alert.ChainId);
        Assert.Contains($"({RecordOutputs.FormatNumber(2026, 41)}, {RecordOutputs.FormatNumber(2026, 42)})", alert.Detail, StringComparison.Ordinal);
        Assert.Contains("Somebody has to say what becomes of the printed copy.", alert.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Quillfeather", alert.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(name.ToString(), alert.Detail, StringComparison.OrdinalIgnoreCase);
        var row = Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
        Assert.Contains("Another agency's own log of a print of one of them stays", row.Message, StringComparison.Ordinal);
        Assert.Contains("\"leftToOtherAgencies\":2", row.Payload, StringComparison.Ordinal);

        // The look that follows a removal clears what still names a removed record: not this, and the next check finds nothing back.
        await AfterCommit.RunAsync(orderId, CancellationToken.None);
        await AssertLeftAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        await AssertLeftAsync();
        Assert.Single(await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog));

        // A process that started since has forgotten whom it told, and finds the rows as those of an order carried out for the first time.
        await SweepAfterARestartAsync();
        await AssertLeftAsync();
        Assert.Equal((alert.Id, 1), Assert.Single((await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog)).Select(a => (a.Id, a.Count))));

        async Task AssertLeftAsync()
        {
            await using var db = CreateDb();
            Assert.Empty(await db.Names.IgnoreQueryFilters().Where(n => n.Id == name).ToListAsync());
            Assert.Equal(
                new[] { theirs, several }.Order(),
                (await db.RecordOutputs.IgnoreQueryFilters().Select(o => o.Id).ToListAsync()).Where(id => id == theirs || id == several || id == ours).Order());
            Assert.Single(await db.RecordOutputSubjects.IgnoreQueryFilters().Where(s => s.Id == listed).ToListAsync());
        }
    }

    /// <summary>
    /// Two orders of one check, each with a name the other agency printed: both prints' numbers are on that agency's log, though the first alert is still
    /// open when the second is told.
    /// </summary>
    [Fact]
    public async Task Each_print_that_stays_is_told_while_an_earlier_alert_is_still_open()
    {
        var names = new[] { await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12)), await CreateNameAsync("Thackeray", "Imogen", new DateTime(1988, 2, 3)) };
        var orders = new[] { await ConfirmedAsync((CourtOrders.NameRecord, names[0])), await ConfirmedAsync((CourtOrders.NameRecord, names[1])) };
        BackUp();
        foreach (var order in orders)
            await CarryOutAsync(order);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        for (var i = 0; i < names.Length; i++)
            await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("SubjectId", names[i]), ("Year", 2026), ("Number", 41L + i));

        Assert.Equal(2, (await CheckAsync()).RemovedAgain);

        await AssertToldAsync();
        // Neither the look after the removals nor the next check tells either again.
        foreach (var order in orders)
            await AfterCommit.RunAsync(order, CancellationToken.None);
        await CheckAsync();
        await AssertToldAsync();

        async Task AssertToldAsync()
        {
            var alerts = await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog);
            Assert.All(alerts, a => Assert.Equal((LogOf(AgencyB), 1), (a.ChainId, a.Count)));
            Assert.Equal(["41", "42"], alerts.Select(a => new[] { 41, 42 }.Single(n => a.Detail!.Contains(RecordOutputs.FormatNumber(2026, n), StringComparison.Ordinal)).ToString(System.Globalization.CultureInfo.InvariantCulture)).Order());
        }
    }

    /// <summary>
    /// A print the other agency was making while the order was carried out: the order did not see it, so it was not refused, and the entry of it stays in
    /// that agency's log as after a restore. Its administrator is told once, however often the look that finds it runs.
    /// </summary>
    [Fact]
    public async Task Another_agencys_print_written_while_the_order_was_carried_out_stays_and_its_administrator_is_told_once()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        await CarryOutAsync(orderId);
        Assert.Empty(await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog));
        var theirs = await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("SubjectId", name), ("Year", 2026), ("Number", 41L));
        var several = await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("Year", 2026), ("Number", 42L));
        var listed = await PlantAsync("RecordOutputSubjects", ("AgencyId", AgencyB), ("RecordOutputId", several), ("RecordId", name));

        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc,
                DateTime.UtcNow - CourtOrderAfterCommit.SweepAgainAfter - TimeSpan.FromMinutes(1)));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        await AfterCommit.RunAsync(null, CancellationToken.None);

        await using var db = CreateDb();
        Assert.Equal(2, await db.RecordOutputs.IgnoreQueryFilters().CountAsync(o => o.Id == theirs || o.Id == several));
        Assert.Single(await db.RecordOutputSubjects.IgnoreQueryFilters().Where(s => s.Id == listed).ToListAsync());
        var alert = Assert.Single(await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog));
        Assert.Equal((LogOf(AgencyB), 1), (alert.ChainId, alert.Count));
        Assert.Contains("while the order was being carried out", alert.Detail, StringComparison.Ordinal);
        Assert.Contains($"({RecordOutputs.FormatNumber(2026, 41)}, {RecordOutputs.FormatNumber(2026, 42)})", alert.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("backup", alert.Detail, StringComparison.Ordinal);

        // Somebody has dealt with it, and the process has started again: the rows are there for good, and are not told of a second time.
        await using (var accounts = CreateAccountsDb())
        {
            var found = await accounts.AuditAlerts.SingleAsync(a => a.Id == alert.Id);
            found.ReleaseOpenKey();
            await accounts.SaveChangesAsync();
        }
        await SweepAfterARestartAsync();
        Assert.Equal((alert.Id, 1), Assert.Single((await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog)).Select(a => (a.Id, a.Count))));

        // A print found since is news, whatever was told before.
        await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("SubjectId", name), ("Year", 2026), ("Number", 43L));
        await SweepAfterARestartAsync();
        Assert.Equal(2, (await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog)).Count);
    }

    /// <summary>The look after a removal, by a process that has just started, of an order that was carried out long enough ago for it.</summary>
    private async Task SweepAfterARestartAsync()
    {
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc,
                DateTime.UtcNow - CourtOrderAfterCommit.SweepAgainAfter - TimeSpan.FromMinutes(1)));
        await ActivatorUtilities.CreateInstance<CourtOrderAfterCommit>(Provider).RunAsync(null, CancellationToken.None);
    }

    /// <summary>The ruling is of what was written after a restore. An order being carried out for the first time is refused as it was.</summary>
    [Fact]
    public async Task Another_agencys_print_still_refuses_an_order_carried_out_for_the_first_time()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var theirs = await PlantAsync("RecordOutputs", ("AgencyId", AgencyB), ("SubjectId", name), ("Year", 2026), ("Number", 41L));

        await RefusedAsync(await ConfirmedAsync((CourtOrders.NameRecord, name)));

        await using var db = CreateDb();
        Assert.Single(await db.Names.IgnoreQueryFilters().Where(n => n.Id == name).ToListAsync());
        Assert.Single(await db.RecordOutputs.IgnoreQueryFilters().Where(o => o.Id == theirs).ToListAsync());
        Assert.Empty(await AlertsOfAsync(AuditAlertKinds.RemovedRecordInPrintLog));
    }

    /// <summary>
    /// Whoever may read the log's state reads which kinds of alert are open: neither of the two says that a court order was behind it. And the host's own log, which
    /// its operator reads, does not repeat what an alert says of a member of the agency's staff, or of what the agency printed.
    /// </summary>
    [Fact]
    public async Task Neither_the_kind_of_alert_nor_the_hosts_log_says_what_is_the_agencys_to_know()
    {
        string[] kinds = [AuditAlertKinds.RestoredCaseRemoved, AuditAlertKinds.RemovedRecordInPrintLog];
        Assert.All(kinds.Select(AuditAlertKinds.Describe), d => Assert.DoesNotContain("order", d, StringComparison.OrdinalIgnoreCase));

        var logged = new List<(LogLevel Level, string Message)>();
        var alerts = ActivatorUtilities.CreateInstance<AuditAlertBook>(Provider, new CourtOrderExecutorServices.RecordingLogger<AuditAlertBook>(logged));
        foreach (var kind in kinds.Append(AuditAlertKinds.RestoredRecords))
            await alerts.OpenOrRaiseAsync(kind, LogOf(AgencyA), $"{kind}: opened by Imogen Thackeray.", CancellationToken.None);

        var critical = logged.Where(l => l.Level == LogLevel.Critical).Select(l => l.Message).ToList();
        Assert.Equal(3, critical.Count);
        Assert.Equal("RestoredRecords: opened by Imogen Thackeray.", Assert.Single(critical, m => m.Contains("Thackeray", StringComparison.Ordinal)).Split(". ").Single(p => p.Contains("Thackeray", StringComparison.Ordinal)) + ".");
        foreach (var kind in kinds)
            Assert.Equal($"{kind}: opened by Imogen Thackeray.", Assert.Single(await AlertsOfAsync(kind)).Detail);
    }

    /// <summary>
    /// The backup has the order from before its scope was confirmed, so the register reads as if nobody carried it out, and the journal says that it
    /// was: it is not withdrawn, by a new proposal or by confirming one that the backup brought back. Nor is it closed as one with no records, where the
    /// backup is from before anything was in its scope: a search finds none because the order was carried out.
    /// </summary>
    [Theory]
    [InlineData(false, CourtOrders.Withdrawn)]
    [InlineData(true, CourtOrders.Withdrawn)]
    [InlineData(false, CourtOrders.NoRecords)]
    [InlineData(true, CourtOrders.NoRecords)]
    public async Task An_order_the_journal_says_was_carried_out_is_not_closed_for_good(bool proposedInTheBackup, string outcome)
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await LogAsync(Today.AddDays(-5));
        Task ScopedAsync() => Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, name, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        if (outcome == CourtOrders.Withdrawn)
            await ScopedAsync();
        if (proposedInTheBackup)
            await Send(new ProposeCourtOrderCloseCommand(orderId, null, outcome, "Reversed on appeal."));
        BackUp();
        if (proposedInTheBackup)
            await Send(new CancelCourtOrderCloseCommand(orderId, null));
        if (outcome == CourtOrders.NoRecords)
            await ScopedAsync();
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        await CheckAsync();
        var before = await GetAsync(orderId);
        Assert.NotEqual(CourtOrders.CarriedOut, before.Status);

        var clerk = Acting;
        if (proposedInTheBackup)
            ActAs(Supervisor, clerk.AgencyId);
        var refused = await Assert.ThrowsAsync<DomainException>(() => proposedInTheBackup
            ? Send(new ConfirmCourtOrderCloseCommand(orderId, outcome, Guid.Parse(before.Version)))
            : Send(new ProposeCourtOrderCloseCommand(orderId, null, outcome, "Reversed on appeal.")));
        ActAs(clerk.UserId, clerk.AgencyId);

        Assert.Equal("court-order.status", refused.Code);
        Assert.Contains("the journal of carried-out orders says that it was carried out", refused.Message, StringComparison.Ordinal);
        var after = await GetAsync(orderId);
        Assert.Equal((before.Status, before.Version), (after.Status, after.Version));
    }

    /// <summary>
    /// The accounts database can be from a backup too: then the entry's other home, its file, says that the order was carried out. Where the journal cannot be read
    /// nobody can tell, so an order that nobody carried out waits, and is withdrawn once it can be read.
    /// </summary>
    [Fact]
    public async Task A_withdrawal_asks_both_homes_of_the_journal_and_waits_while_it_cannot_be_read()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, name, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        BackUp();
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await using (var accounts = CreateAccountsDb())
            Assert.Equal(1, await accounts.CourtOrderJournalEntries.ExecuteDeleteAsync());
        var withdraw = new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Reversed on appeal.");
        Assert.Contains("says that it was carried out", (await Assert.ThrowsAsync<DomainException>(() => Send(withdraw))).Message, StringComparison.Ordinal);

        var never = await LogAsync(Today.AddDays(-5));
        withdraw = withdraw with { Id = never };
        Executor.JournalUnreadable = new UnauthorizedAccessException("The volume is somebody else's.");
        var waits = await Assert.ThrowsAsync<DomainException>(() => Send(withdraw));
        Assert.Equal("court-order.status", waits.Code);
        Assert.Contains("cannot be told now", waits.Message, StringComparison.Ordinal);
        // That nothing was found is as final, and is not said of an order whose records are gone because it was carried out.
        waits = await Assert.ThrowsAsync<DomainException>(() => Send(withdraw with { Outcome = CourtOrders.NoRecords }));
        Assert.Equal("court-order.status", waits.Code);
        // One that nobody could match is not at its end: it can be taken up again, and rests on no journal.
        await Send(withdraw with { Outcome = CourtOrders.CannotIdentify });
        await Send(new CancelCourtOrderCloseCommand(never, null));
        Executor.JournalUnreadable = null;
        await Send(withdraw);
        Assert.Equal(CourtOrders.Withdrawn, (await GetAsync(never)).ProposedOutcome);
    }

    /// <summary>
    /// A file of the journal that cannot be read, or has lost its other half, is no empty journal: it can be of any order the accounts do not tie it to.
    /// One they tie to another order holds nobody up, and one they tie to this order says that it was carried out.
    /// </summary>
    [Theory]
    [InlineData(false)] // the intent cannot be read
    [InlineData(true)]  // only the completion is left
    public async Task A_withdrawal_waits_while_a_file_of_the_journal_may_be_of_the_order(bool intentIsGone)
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await LogAsync(Today.AddDays(-5));
        var never = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, name, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        BackUp();
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        CourtOrderJournalEntry entry;
        await using (var accounts = CreateAccountsDb())
            entry = await accounts.CourtOrderJournalEntries.AsNoTracking().SingleAsync();
        var intent = IntentPath(entry.Id);
        if (intentIsGone)
            File.Delete(intent);
        else
            await File.WriteAllTextAsync(intent, "{ cut");
        var withdraw = new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Reversed on appeal.");

        // The accounts have the entry without its completion, as a backup made while the order was carried out does: the files say the rest.
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null));
        Assert.Contains("says that it was carried out", (await Assert.ThrowsAsync<DomainException>(() => Send(withdraw))).Message, StringComparison.Ordinal);
        await Send(withdraw with { Id = never });
        await Send(new CancelCourtOrderCloseCommand(never, null));

        await using (var accounts = CreateAccountsDb())
            Assert.Equal(1, await accounts.CourtOrderJournalEntries.ExecuteDeleteAsync());
        foreach (var id in new[] { orderId, never })
            Assert.Contains("cannot be told now", (await Assert.ThrowsAsync<DomainException>(() => Send(withdraw with { Id = id }))).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A case that another order took on a line of its own, before this one took its report, is not one opened on the restored report: the journal of this
    /// order does not name it, and nobody is told that it was opened since. It stops the removal, as any record does that did not go with the order.
    /// </summary>
    [Fact]
    public async Task A_case_that_another_order_had_taken_is_not_said_to_be_opened_since()
    {
        var incidentId = await CreateIncidentAsync();
        await WithoutTextAsync(incidentId);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        BackUp();
        await CarryOutAsync(await ConfirmedAsync((CourtOrders.CaseRecord, caseId)));
        Guid first;
        await using (var accounts = CreateAccountsDb())
            first = (await accounts.CourtOrderJournalEntries.SingleAsync()).Id;
        await CarryOutAsync(await ConfirmedAsync((CourtOrders.IncidentRecord, incidentId)));
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        // The first order cannot be repeated: nothing says any more what it took.
        await using (var accounts = CreateAccountsDb())
            Assert.Equal(1, await accounts.CourtOrderJournalEntries.Where(e => e.Id == first).ExecuteDeleteAsync());
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(IntentPath(first))!, $"{first:D}*"))
            File.Delete(path);

        Assert.Equal(0, (await CheckAsync()).RemovedAgain);

        await using var db = CreateDb();
        Assert.Single(await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId).ToListAsync());
        Assert.Single(await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ToListAsync());
        Assert.Empty(await AlertsOfAsync(AuditAlertKinds.RestoredCaseRemoved));
    }
}
