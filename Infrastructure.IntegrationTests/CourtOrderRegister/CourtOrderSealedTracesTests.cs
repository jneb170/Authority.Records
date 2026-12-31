using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What a sealed record leaves in other rows says nothing of it to whoever is no custodian of records, before an order removes it and after (roadmap 1.20 PR
/// 10d, items 3 and 6): the list of the copies that left the agency, and a vehicle's status.
/// </summary>
public sealed class CourtOrderSealedTracesTests : CourtOrderEndingHarness
{
    /// <summary>
    /// The list as the signed-in reader is given it, whole but for the version of the scope, which moves when the order is carried out, and the order in which a copy's
    /// lines are named, which nothing promises.
    /// </summary>
    private async Task<string> ListAsync(Guid orderId)
    {
        var list = await CopiesAsync(orderId);
        return JsonSerializer.Serialize(list with { ScopeVersion = Guid.Empty, Copies = [.. list.Copies.Select(c => c with { LineIds = [.. c.LineIds.Order()] })] });
    }

    /// <summary>What the certificate says left the agency, as its serializer writes each block by what it is.</summary>
    private async Task<string> CertificateAsync(Guid orderId) =>
        JsonSerializer.Serialize((await Send(new PrintCourtOrderCertificateCommand(orderId))).Sections.Single(s => s.Code == "copies").Blocks.Select(b => (object)b));

    private async Task<List<string?>> FiledAsync(Guid orderId) =>
        [.. (await CopiesAsync(orderId)).Copies.Where(c => c.Kind == CourtOrders.ProsecutorFilingCopy).Select(c => c.Reference).Order()];

    /// <summary>An arrest whose report has something to file, which speaks of nobody.</summary>
    private async Task<Record> ReportedArrestAsync()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        await TellAsync(r.IncidentId, "Report", "The lock was cut.");
        return r;
    }

    /// <summary>Carried out by whoever is signed in, once a custodian has read what stays.</summary>
    private async Task CarryOutReadAsync(Guid orderId)
    {
        var acting = Acting;
        AsCustodian();
        await ReadTextsAsync(orderId);
        ActAs(acting.UserId, acting.AgencyId);
        ActWith(acting.Permissions);
        await CarryOutAsync(orderId);
    }

    [Fact]
    public async Task The_copies_of_a_sealed_report_are_not_counted_and_nothing_is_said_of_them_once_the_report_is_destroyed()
    {
        // The arrest is open to everybody and its report is under a seal: the filing on the report is a copy of the arrest too.
        var r = await ReportedArrestAsync();
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        AsClerk();
        var without = await ListAsync(orderId);
        AsCustodian();
        await FileAsync(caseId, r.NameId, r.ArrestId);
        AsClerk();
        Assert.Equal(["Filing 1"], await FiledAsync(orderId));
        AsCustodian();
        await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        AsClerk();
        Assert.Equal(without, await ListAsync(orderId));
        AsCustodian();
        Assert.Equal(["Filing 1"], await FiledAsync(orderId));

        await CarryOutReadAsync(orderId);
        AsClerk();
        Assert.Equal(without, await ListAsync(orderId));
        AsCustodian();
        Assert.Equal(["Filing 1"], await FiledAsync(orderId));

        // A later order has the sealed report destroyed: no record is left to say that it was sealed.
        var later = await ConfirmedAsync((CourtOrders.CaseRecord, caseId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutReadAsync(later);
        AsClerk();
        Assert.Equal(without, await ListAsync(orderId));
        var certificate = await CertificateAsync(orderId);
        Assert.Contains("Harris County DA", certificate, StringComparison.Ordinal);
        Assert.DoesNotContain("Filing", certificate, StringComparison.Ordinal);
        Assert.DoesNotContain("whoever printed this certificate cannot open", certificate, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_copies_of_an_open_report_that_was_destroyed_are_still_counted()
    {
        var r = await ReportedArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutReadAsync(orderId);
        await CarryOutReadAsync(await ConfirmedAsync((CourtOrders.CaseRecord, caseId), (CourtOrders.IncidentRecord, r.IncidentId)));

        AsClerk();
        var seen = await CopiesAsync(orderId);
        Assert.Equal((0, 1), (seen.Copies.Count, seen.HiddenCopyCount));
    }

    /// <summary>Somebody else was arrested on the same report, and their arrest is under a seal: a filing on it is a copy of the case, whose order everybody reads.</summary>
    [Fact]
    public async Task A_filing_on_a_sealed_arrest_is_a_custodians_to_read_before_the_order_is_carried_out_after_it_and_after_a_restore()
    {
        var r = await ReportedArrestAsync();
        var other = await CreateNameAsync("Harrowgate", "Tamsin", new DateTime(1985, 1, 1));
        await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-20).AddHours(11), [r.IncidentNumber], "AR-26-CO2"));
        Guid second;
        await using (var db = CreateDb())
            second = await db.Arrests.Where(a => a.NameId == other).Select(a => a.Id).SingleAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        var orderId = await ConfirmedAsync(
            (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CaseRecord, caseId), (CourtOrders.IncidentRecord, r.IncidentId));
        AsClerk();
        var without = await ListAsync(orderId);
        AsCustodian();
        await FileAsync(caseId, other, second);
        AsClerk();
        Assert.Equal(["Filing 1", "Filing 2"], await FiledAsync(orderId));
        BackUp();
        AsCustodian();
        await SealedAsync((CourtOrders.ArrestRecord, second));

        async Task AssertKeptAsync(string when)
        {
            AsClerk();
            Assert.Equal((when, without), (when, await ListAsync(orderId)));
            AsCustodian();
            Assert.Equal(["Filing 1", "Filing 2"], await FiledAsync(orderId));
        }
        await AssertKeptAsync("before the order is carried out");
        AsClerk();
        await CarryOutReadAsync(orderId);
        await AssertKeptAsync("after it");
        AsClerk();
        var certificate = await CertificateAsync(orderId);
        Assert.Contains("Filing 1", certificate, StringComparison.Ordinal);
        Assert.DoesNotContain("Filing 2", certificate, StringComparison.Ordinal);
        AsCustodian();
        Assert.Contains("Filing 2", await CertificateAsync(orderId), StringComparison.Ordinal);

        // The backup is from before the seal: the list is stored again by what the journal says was sealed then.
        await RestoreAsync();
        await CheckAsync();
        await AssertKeptAsync("after a restore");
    }

    private async Task<Guid> CarAsync(string? vin, string plate) => (await Send(new CreateVehicleCommand(
        new VehicleDetailsInput
        {
            VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known, Vin = vin, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
            PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        },
        new VehiclePlateInput(plate, "TX", false, 2027, false, "PC", null, null, null, null)))).Id;

    /// <summary>What the signed-in reader is told of the vehicle's history, and what an officer of another agency is told.</summary>
    private async Task<(int Entries, int Notices)> StatusAsync(Guid car)
    {
        var entries = (await Send(new GetVehicleStatusHistoryQuery(car)))!.Entries.Count;
        var acting = Acting;
        ActAs(UserB, AgencyB);
        ActWith(Clerk);
        var notices = (await Send(new GetVehicleByIdQuery(car)))!.StatusNotices.Count;
        ActAs(acting.UserId, acting.AgencyId);
        ActWith(acting.Permissions);
        return (entries, notices);
    }

    [Fact]
    public async Task A_status_from_a_sealed_report_stays_the_custodians_once_the_report_is_destroyed_and_one_from_an_open_report_is_everybodys()
    {
        var closed = await QuietArrestAsync("AR-26-CO1");
        var open = await QuietArrestAsync("AR-26-CO2", "Harrowgate", "Tamsin");
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.VehicleStatusNotice, VehicleStatusValues.Stolen));
            await db.SaveChangesAsync();
        }
        var (ofClosed, ofOpen) = (await CarAsync("1HGCM82633A004352", "SLD7731"), await CarAsync(null, "SLD7732"));
        var stolen = await RoleAsync(PicklistTypes.VehicleStatus, VehicleStatusValues.Stolen);
        foreach (var (car, report) in ((Guid, Guid)[])[(ofClosed, closed.IncidentId), (ofOpen, open.IncidentId)])
            await Send(new RecordVehicleStatusCommand(car, stolen, DateTime.UtcNow.Date.AddDays(-3), InvolvementOwnerTypes.Incident, report));
        async Task AssertToldAsync((int, int) clerk, (int, int) custodian, Guid car)
        {
            AsClerk();
            Assert.Equal(clerk, await StatusAsync(car));
            AsCustodian();
            Assert.Equal(custodian, await StatusAsync(car));
        }
        await AssertToldAsync((1, 1), (1, 1), ofClosed);
        BackUp();

        await SealedAsync((CourtOrders.ArrestRecord, closed.ArrestId), (CourtOrders.IncidentRecord, closed.IncidentId));
        await AssertToldAsync((0, 0), (1, 0), ofClosed);
        var orders = new List<Guid>();
        foreach (var r in new[] { closed, open })
        {
            orders.Add(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));
            await CarryOutAsync(orders[^1]);
        }

        async Task AssertAfterwardsAsync()
        {
            await AssertToldAsync((0, 0), (1, 0), ofClosed);
            await AssertToldAsync((1, 1), (1, 1), ofOpen);
            var entry = Assert.Single((await Send(new GetVehicleStatusHistoryQuery(ofClosed)))!.Entries);
            Assert.Null(entry.SourceOwnerId);
            // One that is not in the history they are shown is not found either.
            AsClerk();
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveVehicleStatusCommand(ofClosed, entry.Id, "Entered in error")));
            Assert.Equal((await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveVehicleStatusCommand(ofClosed, Guid.NewGuid(), "Entered in error")))).Message, refused.Message);
        }
        await AssertAfterwardsAsync();
        // What the order counted says nothing of a seal: the same tables, and as many, as of the other report.
        await using (var db = CreateDb())
            Assert.Equal(2, await db.CourtOrderStoreCounts.CountAsync(c => c.Store == "VehicleStatusEntries"));

        // The backup is from before the seal.
        await CompletedAsync(orders[0], TimeSpan.FromDays(3));
        await RestoreAsync();
        await CheckAsync();
        await AssertAfterwardsAsync();

        // One that somebody was saving meanwhile, from a report they had read before the restore, is the custodian's too: no order says any more that the report was sealed.
        await PlantAsync("VehicleStatusEntries", ("VehicleId", ofClosed), ("StatusId", stolen), ("EffectiveDate", DateTime.UtcNow.Date.AddDays(-2)),
            ("SourceOwnerType", InvolvementOwnerTypes.Incident), ("SourceOwnerId", closed.IncidentId));
        AfterCommit.RemovedAgain(orders[0], [], [], [], DateTime.UtcNow - Due);
        await AfterCommit.RunAsync(null, CancellationToken.None);
        await using (var db = CreateDb())
            Assert.Equal([(null, true), (null, true)],
                (await db.VehicleStatusEntries.IgnoreQueryFilters().Where(e => e.VehicleId == ofClosed).ToListAsync()).Select(e => (e.SourceOwnerId, e.IsFromSealedReport)));
        await AssertToldAsync((0, 0), (2, 0), ofClosed);
    }
}
