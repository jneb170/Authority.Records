using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What stands beside a record once an order has sealed it (roadmap 1.20 PR 7b-1b; amendments B9 and B15 (g) of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): the filing that names a sealed arrest, what the custodian is shown before they confirm, what another
/// agency is told of a stolen item, what a print says and which papers are not made, and what an id kept from before the seal answers.
/// </summary>
public sealed class CourtOrderSealBesideTests : CourtOrderSealHarness
{
    private const string OutwardCode = "sealed-record.outward-paper";

    /// <summary>The filing on an arrest goes with it: closed to everybody but the custodian, and out of the case's numbers for everybody.</summary>
    [Fact]
    public async Task A_filing_goes_with_its_sealed_arrest_for_everybody_but_the_custodian_and_is_out_of_the_cases_numbers()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await FileAsync(caseId, r.NameId, r.ArrestId);
        Assert.Equal(1, (await Send(new GetCaseByIdQuery(caseId)))!.Summary.FilingsAwaitingDecision);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);
        await DeliverOutboxAsync();

        AsClerk();
        Assert.Empty((await Send(new GetCaseFilingsQuery(caseId)))!.Filings);
        var summary = (await Send(new GetCaseByIdQuery(caseId)))!.Summary;
        Assert.Equal((0, 0, null), (summary.FilingDraftCount, summary.FilingsAwaitingDecision, summary.LatestFilingStatus));
        // By an id kept from before: the answer of a filing that is not there.
        var gone = await Assert.ThrowsAnyAsync<Exception>(() => Send(new ExportFilingPacketCommand(filing, 1)));
        var never = await Assert.ThrowsAnyAsync<Exception>(() => Send(new ExportFilingPacketCommand(Guid.NewGuid(), 1)));
        Assert.Equal((never.GetType(), never.Message), (gone.GetType(), gone.Message));

        AsCustodian();
        Assert.Equal(filing, Assert.Single((await Send(new GetCaseFilingsQuery(caseId)))!.Filings).Id);
        // One count for everybody, the custodian too (D25).
        summary = (await Send(new GetCaseByIdQuery(caseId)))!.Summary;
        Assert.Equal((0, 0, null), (summary.FilingDraftCount, summary.FilingsAwaitingDecision, summary.LatestFilingStatus));
        // What was sent before the seal stays the custodian's to print, as of any arrest a court closed.
        Assert.Equal(r.ArrestId, (await Send(new ExportFilingPacketCommand(filing, 1))).ExportedRecords.Single(e => e.RecordType == AuditSubjects.Arrest).RecordId);

        // The report sealed too: a packet carries its narratives and people to the prosecutor, so none is made, new or as it went (B9).
        await CarryOutAsync(await SealingAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId)));
        AsCustodian();
        foreach (var packet in new Func<Task>[]
                 {
                     () => Send(new ExportFilingPacketCommand(filing, 1)),
                     () => Send(new ExportFilingPacketCommand(filing, null)),
                 })
            Assert.Equal(OutwardCode, (await Assert.ThrowsAsync<DomainException>(packet)).Code);
    }

    /// <summary>
    /// Before the seal the custodian is shown the vehicles whose present status the report gave and the property it says was stolen: sealed, the report no
    /// longer tells anybody of either. Another agency's notice that an item was reported stolen leaves the sealed report out.
    /// </summary>
    [Fact]
    public async Task The_custodian_is_shown_the_vehicles_and_stolen_property_first_and_a_sealed_report_is_in_no_stolen_notice()
    {
        var r = await ArrestAsync();
        var laptop = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple", SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02XK7B1SEAL",
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, laptop,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput()));
        var car = (await Send(new CreateVehicleCommand(
            new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
                PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
            },
            new VehiclePlateInput("SLD7731", "TX", false, 2027, false, "PC", null, null, null, null)))).Id;
        await Send(new RecordVehicleStatusCommand(car, await RoleAsync(PicklistTypes.VehicleStatus, VehicleStatusValues.Recovered), DateTime.UtcNow.Date.AddDays(-3),
            InvolvementOwnerTypes.Incident, r.IncidentId));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.PropertyStolenNotice, PropertyStolenNoticeModes.AgencyName));
            await db.SaveChangesAsync();
        }
        async Task<int> ToldInAgencyBAsync()
        {
            ActAs(UserB, AgencyB);
            ActWith(Clerk);
            var told = (await Send(new GetPropertyItemByIdQuery(laptop)))!.ReportedStolenBy!.Count;
            AsCustodian();
            return told;
        }
        Assert.Equal(1, await ToldInAgencyBAsync());

        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var report = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(orderId)))!.Reports);
        Assert.Equal(car, Assert.Single(report.Vehicles).VehicleId);
        Assert.Equal(laptop, Assert.Single(report.StolenProperty).PropertyItemId);
        // Counted and not shown to a custodian who reads no vehicles or property.
        ActWith(Clerk.Except([Permissions.VehicleRead, Permissions.PropertyRead]).ToHashSet());
        var unread = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(orderId)))!.Reports);
        Assert.Equal((0, 0, report.NotShown + 2), (unread.Vehicles.Count, unread.StolenProperty.Count, unread.NotShown));
        AsCustodian();

        await CarryOutAsync(orderId);

        Assert.Equal(0, await ToldInAgencyBAsync());
    }

    /// <summary>
    /// A print of a sealed record says so on every page, with the law the order's kind rests on; a list that leaves the screen has no sealed row, the
    /// custodian's either; and a paper that is read outside the agency is not made.
    /// </summary>
    [Fact]
    public async Task A_print_of_a_sealed_record_says_so_a_list_export_leaves_it_out_and_a_paper_for_outside_is_refused()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-CO2", "Ottoline", "Brack", new DateTime(1971, 1, 1));
        var citation = await CitationAsync(r.NameId, "C-26-SEAL1", r.IncidentNumber);
        long citationNumber;
        await using (var db = CreateDb())
            citationNumber = await db.Citations.Where(c => c.Id == citation).Select(c => c.RecordNumber).SingleAsync();
        var before = (await Send(new PrintArrestReportCommand(r.ArrestId))).Header.Marking;
        Assert.DoesNotContain("Sealed", before);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CitationRecord, citation));

        await CarryOutAsync(orderId);

        AsCustodian();
        var law = CourtOrderKinds.FindAny(CourtOrderKinds.TexasJuvenileSealing)!.Authority!;
        foreach (var marking in new[]
                 {
                     (await Send(new PrintArrestReportCommand(r.ArrestId))).Header.Marking,
                     (await Send(new PrintIncidentReportCommand(r.IncidentId))).Header.Marking,
                 })
        {
            Assert.StartsWith(before, marking);
            Assert.EndsWith($"Sealed by court order ({law}). For the custodian of records only. Not for release.", marking);
        }
        // An arrest that is not sealed prints as before, though it is the custodian who prints it.
        Assert.DoesNotContain("Sealed", (await Send(new PrintArrestReportCommand(other.ArrestId))).Header.Marking);

        var export = await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        var csv = Encoding.UTF8.GetString(export.Content);
        Assert.Contains("AR-26-CO2", csv);
        Assert.DoesNotContain("AR-26-CO1", csv);
        Assert.DoesNotContain("Sealed", csv);
        Assert.Equal((1, 0), (export.RowCount, export.WithheldCount));
        Assert.Equal(other.ArrestId, Assert.Single(export.Records).Id);

        // The defendant's copy of the citation.
        Assert.Equal(OutwardCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new RecordCitationFormPrintCommand(citationNumber)))).Code);
        // Whoever is no custodian is told what a number nothing has would tell them.
        AsClerk();
        var closed = await Assert.ThrowsAnyAsync<Exception>(() => Send(new RecordCitationFormPrintCommand(citationNumber)));
        var never = await Assert.ThrowsAnyAsync<Exception>(() => Send(new RecordCitationFormPrintCommand(citationNumber + 7_000)));
        Assert.Equal((never.GetType(), never.Message), (closed.GetType(), closed.Message));
        Assert.DoesNotContain("AR-26-CO1", Encoding.UTF8.GetString((await Send(new ExportArrestListCommand(new GetArrestsPageQuery()))).Content));
    }

    /// <summary>An entry of a person on a sealed report, by an id kept from before the seal, answers as an id that nothing has.</summary>
    [Fact]
    public async Task A_person_on_a_sealed_report_is_by_the_id_of_their_entry_no_entry_to_anybody_but_the_custodian()
    {
        var r = await ArrestAsync();
        var witness = await CreateNameAsync("Harrowgate", "Simone", new DateTime(1984, 2, 9));
        var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, witness, role));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);

        AsClerk();
        foreach (var act in new Func<Guid, Task>[]
                 {
                     id => Send(new RefreshReportPersonCommand(id)),
                     id => Send(new UpdateReportPersonCommand(id, role, true, null, null, null)),
                 })
        {
            var closed = await Assert.ThrowsAnyAsync<Exception>(() => act(entry));
            var never = await Assert.ThrowsAnyAsync<Exception>(() => act(Guid.NewGuid()));
            Assert.Equal((never.GetType(), never.Message), (closed.GetType(), closed.Message));
        }

        // The custodian still works on the report.
        AsCustodian();
        var mine = await Xunit.Record.ExceptionAsync(() => Send(new RefreshReportPersonCommand(entry)));
        Assert.True(mine is null || !mine.Message.Contains("not found", StringComparison.OrdinalIgnoreCase), mine?.Message);
    }
}
