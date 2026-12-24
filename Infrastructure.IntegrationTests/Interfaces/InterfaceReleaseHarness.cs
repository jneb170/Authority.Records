using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Arrests bound for a jail, and a jail to send them to (roadmap 1G.0 PR 12a): records made through the real requests, and
/// connectors of each kind of destination that only a test has. Nothing leaves the test; a connector here is what it declares.
/// </summary>
public abstract class InterfaceReleaseHarness : InterfaceMessageHarness
{
    protected const string JailKey = "jail-of-a-test", ApartKey = "own-system-apart", CountyJail = "Example County Jail";

    /// <summary>What the arrested person, the reports and the charges hold that no list, count or ledger row may.</summary>
    protected const string Last = "Quillfeather", License = "41235678", Born = "1990-04-12", Narrated = "Thistledown Lane";

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        services.AddSingleton<IInterfaceConnector>(new Declares(LoopbackConnector.Declared with
        {
            Key = JailKey, Name = "A jail of a test", DestinationKind = InterfaceDestinationKind.Jail,
        }));
        services.AddSingleton<IInterfaceConnector>(new Declares(LoopbackConnector.Declared with
        {
            Key = ApartKey, Name = "A system that keeps children's records apart", KeepsChildrensRecordsApart = true,
        }));
    }

    protected static InterfaceMessageType Booking => InterfaceMessageTypes.ArrestForBooking;

    protected static readonly ArrestForBookingConditions Any = new();

    /// <summary>The day the arrests are made on, by the agency's calendar.</summary>
    protected static readonly DateOnly Day = new(2026, 12, 20);

    /// <summary>An arrest of one person with one charge, on the way to the county's jail unless <paramref name="answer"/> says otherwise.</summary>
    protected async Task<Guid> ArrestAsync(
        string number, DateTime? born = null, string? answer = ArrestCustodyAnswers.Jail, bool charged = true, Guid? facility = null,
        string last = Last, bool bornKnown = true, DateOnly? on = null, Guid? nameId = null, Guid? locationId = null, string? incident = null)
    {
        var incidentId = await CreateIncidentAsync(number: incident);
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var person = nameId ?? await CreateNameAsync(last, "Marlowe", bornKnown ? born ?? new DateTime(1990, 4, 12) : null, dl: License);
        IReadOnlyList<ArrestChargeInput> charges = charged ? [new ArrestChargeInput(await ChargeAsync(), Counts: 2, OffenseDate: on ?? Day, FamilyViolence: true)] : [];
        var recordNumber = await Send(new CreateArrestCommand(
            person, (on ?? Day).ToDateTime(new TimeOnly(9, 30)), [incidentNumber], number, LocationId: locationId, Charges: charges));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.RecordNumber == recordNumber).Select(a => a.Id).SingleAsync();
        Guid? jail = answer == ArrestCustodyAnswers.Jail ? facility ?? await JailAsync() : null;
        if (jail is not null && born > new DateTime(2010, 1, 1))
        {
            // A child is not newly recorded at a jail (juvenile custody, D3). One is where the answer was given before their date of birth was
            // known, and stands (D4): written here as that save wrote it.
            await using var db = CreateDb();
            var arrestedAt = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.ArrestedAtUtc).SingleAsync();
            var custody = new ArrestCustody(JurisdictionId, AgencyA, arrestId);
            custody.Set(new ArrestCustodyEntry(answer, jail), arrestedAt!.Value, DateTime.UtcNow, UserA);
            db.ArrestCustodies.Add(custody);
            await db.SaveChangesAsync();
        }
        else if (answer is not null)
            await Send(new SaveArrestCustodyCommand(arrestId, null, answer, jail));
        return arrestId;
    }

    /// <summary>The county's jail on the agency's list, or another by name.</summary>
    protected async Task<Guid> JailAsync(string label = CountyJail)
    {
        await using var db = CreateDb();
        var jail = await db.PicklistItems.SingleOrDefaultAsync(p => p.PicklistType == PicklistTypes.BookingFacility && p.Label == label);
        if (jail is null)
        {
            db.PicklistItems.Add(jail = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.BookingFacility, label.Replace(" ", ""), label, 0, isSystemDefault: false));
            await db.SaveChangesAsync();
        }
        return jail.Id;
    }

    private async Task<Guid> ChargeAsync()
    {
        await using var db = CreateDb();
        var charge = await db.Charges.SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.DpsOffenseCode == "22990004");
        if (charge is null)
        {
            db.Charges.Add(charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004"));
            await db.SaveChangesAsync();
        }
        return charge.Id;
    }

    /// <summary>Marks an arrest as its own process does: a court's seal, a supervisor's restriction, a hold after a restore.</summary>
    protected async Task MarkAsync(Guid arrestId, RecordRestrictions mark)
    {
        await using var db = CreateDb();
        if (await db.Set<RestrictedRecord>().IgnoreQueryFilters().SingleOrDefaultAsync(r => r.RecordId == arrestId) is { } kept)
            kept.Set(kept.Flags | mark, Now);
        else
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrestId, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, mark, Now));
        await db.SaveChangesAsync();
    }

    /// <summary>Moves the arrest's version and nothing it says, as opening it to edit it does.</summary>
    protected async Task MoveVersionAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version + 1));
    }

    /// <summary>The agency's name is asked for after the arrest was read and before the facts are: where something can come between.</summary>
    protected sealed class Meanwhile(Func<Task> change) : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
        {
            await change();
            return "Example Police Department";
        }
    }

    /// <summary>An order in the register that names the arrest, logged by a clerk who may. It puts no mark on the arrest.</summary>
    protected async Task<Guid> LogOrderAsync(string kind, string disposition, Guid arrestId, bool? retainClosed = null)
    {
        ActWith(new HashSet<string>(Permissions.Agency));
        var order = await Send(new LogCourtOrderCommand(
            kind, "County Court at Law No. 9 of Example County", "CR-2025-00417", "Example", new DateOnly(2026, 11, 2), null, "Marlowe Quillfeather",
            new DateOnly(1990, 4, 12), ReceivedOn: new DateOnly(2026, 12, 1), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail));
        await Send(new AddCourtOrderScopeLineCommand(order.Id, null, CourtOrders.ArrestRecord, arrestId, disposition,
            Note: disposition == CourtOrders.Retain ? "The order's retention clause." : null, RetainClosed: retainClosed, Instruction: "Adviser: as ordered."));
        return order.Id;
    }

    protected async Task SetSettingAsync(string key, string value)
    {
        await using var db = CreateDb();
        if (await db.AgencyConfigurations.SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == key) is { } stored)
            db.AgencyConfigurations.Remove(stored);
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>What becomes of one arrest on a connection, asked by the host with no signed-in user, as the delivery worker does.</summary>
    protected Task<InterfacePrepared?> PrepareAsync(InterfaceConnection connection, Guid arrestId, ArrestForBookingConditions? conditions = null) =>
        AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            return await InterfaceOutbound.PrepareAsync(
                scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), scope.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>(),
                connection, ConnectorOf(connection), Booking, conditions ?? Any, arrestId, CancellationToken.None);
        });

    protected IInterfaceConnector ConnectorOf(InterfaceConnection connection) =>
        Provider.GetRequiredService<IInterfaceConnectorRegistry>().Find(connection.ConnectorKey)!;

    /// <summary>Asks about an arrest and writes the ledger's line for one held back, as the delivery worker does. Returns whether it wrote one.</summary>
    protected Task<bool> HoldBackAsync(InterfaceConnection connection, Guid arrestId) =>
        AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            using var system = SystemAccess.Begin();
            using var engine = InterfaceEngineWork.Begin();
            var prepared = await InterfaceOutbound.PrepareAsync(db, scope.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>(),
                connection, ConnectorOf(connection), Booking, Any, arrestId, CancellationToken.None);
            var entry = await InterfaceLedger.AddWithheldAsync(db, connection, ConnectorOf(connection).Descriptor, prepared!, Now, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
            return entry is not null;
        });

    /// <summary>The ledger as stored, oldest first, whatever the filters.</summary>
    protected async Task<List<InterfaceLedgerEntry>> LedgerAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Include(e => e.People).OrderBy(e => e.AtUtc).ToListAsync();
    }

    /// <summary>A line for a message that left, as the delivery worker writes it once the other system has answered.</summary>
    protected async Task<InterfaceLedgerEntry> SentAsync(InterfaceConnection connection, Guid arrestId, params Guid[] people)
    {
        var entry = InterfaceLedgerEntry.HandedOver(connection, InterfaceLedger.DestinationOf(connection, ConnectorOf(connection).Descriptor),
            Booking.Key, Booking.Version, Guid.NewGuid(), RestrictableRecordTypes.Arrest, arrestId, 1, "TX-1", [],
            [ArrestForBookingMessage.LastName, ArrestForBookingMessage.Offense], people, Now);
        entry.Answered(InterfaceLedgerOutcome.Sent);
        await using var db = CreateDb();
        db.InterfaceLedgerEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>
    /// A monthly report to the state (roadmap 1.15) of the agency acted in, with its file made now unless <paramref name="made"/> says not: it asks the state to delete one report and
    /// holds one that was kept out of the file. <paramref name="also"/> is written to the file too. <paramref name="then"/> is what became of it.
    /// </summary>
    protected async Task<Guid> StateReportAsync(int sequence, Action<NibrsSubmission>? then = null, int month = 11, bool made = true, NibrsSubmissionEntry? also = null)
    {
        var (_, agency, _) = Acting;
        var report = new NibrsSubmissionFactory().Prepare(JurisdictionId, agency, 2026, month, sequence, NibrsSubmissionFormat.TexasDpsFlatFile,
            "TX0000000", reportsCargoTheft: true, zeroReportRequested: also?.Action == NibrsSubmissionAction.ZeroReport, DateOnly.FromDateTime(Now), UserA);
        NibrsSubmissionStoredFile? file = null;
        if (made)
        {
            report.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Delete, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 7,
                DeleteKeys = new NibrsReportKeys("TX0000000", DeletedReport, new DateOnly(2026, 10, 2)), DeleteLine = 1,
            });
            report.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 100,
                HoldReasons = ["The NIBRS check finds errors in this report."], HeldRules = ["101"],
            });
            if (also is not null)
                report.AddItem(also);
            file = report.MarkPrepared(new NibrsSubmissionFileContent($"TX0000000-2026{month:00}-{sequence}.txt", "D\r\n"u8.ToArray(), LineCount: also is null ? 1 : 2), Now);
        }
        then?.Invoke(report);
        await using var db = CreateDb();
        db.NibrsSubmissions.Add(report);
        if (file is not null)
            db.NibrsSubmissionFiles.Add(file);
        await db.SaveChangesAsync();
        return report.Id;
    }

    /// <summary>A second report that a submission asks the state to delete.</summary>
    protected static NibrsSubmissionEntry AnotherDeletion() => new()
    {
        Action = NibrsSubmissionAction.Delete, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 8,
        DeleteKeys = new NibrsReportKeys("TX0000000", "26-000418", new DateOnly(2026, 10, 3)), DeleteLine = 2,
    };

    /// <summary>The word that there was nothing to report for the month.</summary>
    protected static NibrsSubmissionEntry NothingToReport() => new() { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 2, LastLine = 2 };

    /// <summary>The number of the report that <see cref="StateReportAsync"/> asks the state to delete.</summary>
    protected const string DeletedReport = "26-000417";

    /// <summary>A connector that only declares what it is.</summary>
    private sealed record Declares(InterfaceConnectorDescriptor Descriptor) : IInterfaceConnector;
}
