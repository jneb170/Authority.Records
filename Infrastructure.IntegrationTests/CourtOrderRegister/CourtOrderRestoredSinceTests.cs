using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
    /// The backup has the order from before its scope was confirmed, so the register reads as if nobody carried it out, and the journal says that it
    /// was: it is not withdrawn, by a new proposal or by confirming one that the backup brought back.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_order_the_journal_says_was_carried_out_is_not_withdrawn(bool proposedInTheBackup)
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, name, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        if (proposedInTheBackup)
            await Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Reversed on appeal."));
        BackUp();
        if (proposedInTheBackup)
            await Send(new CancelCourtOrderCloseCommand(orderId, null));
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
            ? Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.Withdrawn, Guid.Parse(before.Version)))
            : Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Reversed on appeal.")));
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
        // Another outcome rests on no journal: it is proposed while nobody can read one.
        await Send(withdraw with { Outcome = CourtOrders.NoRecords });
        await Send(new CancelCourtOrderCloseCommand(never, null));
        Executor.JournalUnreadable = null;
        await Send(withdraw);
        Assert.Equal(CourtOrders.Withdrawn, (await GetAsync(never)).ProposedOutcome);
    }
}
