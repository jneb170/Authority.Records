using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.RecordFilingDecision;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.RefreshReportProperty;
using Modules.Records.Application.Involvements.Commands.RefreshReportVehicle;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.Release.Pseudonyms;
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
    /// An arrest taken off the report after it was filed on is linked to nothing that leads to the case: the filing goes with it from the case's numbers all the
    /// same. And a later order on the report lists no copy sent with that filing to somebody the seal is closed to.
    /// </summary>
    [Fact]
    public async Task A_filing_on_an_arrest_taken_off_the_report_goes_with_it_too_and_is_no_copy_that_left_to_anybody_but_the_custodian()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        await DeliverOutboxAsync();
        Assert.Equal(1, (await Send(new GetCaseByIdQuery(caseId)))!.Summary.FilingsAwaitingDecision);

        await CarryOutAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        AsCustodian();
        var summary = (await Send(new GetCaseByIdQuery(caseId)))!.Summary;
        Assert.Equal((0, 0, null), (summary.FilingDraftCount, summary.FilingsAwaitingDecision, summary.LatestFilingStatus));

        var later = await LogAsync(Today.AddDays(-4), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(later, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        async Task<int> SentToTheProsecutorAsync() => (await CopiesAsync(later)).Copies.Count(c => c.Kind == CourtOrders.ProsecutorFilingCopy);
        Assert.Equal(1, await SentToTheProsecutorAsync());
        AsClerk();
        Assert.Equal(0, await SentToTheProsecutorAsync());
    }

    /// <summary>
    /// What the product wrote on the case as a filing was sent and answered says nothing of one that went with its sealed arrest: why the status changed, the
    /// task its return gave, that it refiled another or was refiled, its rows of the audit log, and what a scope check answers of it.
    /// </summary>
    [Fact]
    public async Task What_a_filing_left_on_its_case_does_not_tell_of_it_once_it_went_with_its_sealed_arrest()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        // On the report too, so that they can be filed on without the arrest.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var caseId = await OpenCaseAsync(r.IncidentId);
        Task<Guid> RefileAsync(Guid? arrest, Guid refiled) => RefilingAsync(caseId, r.NameId, arrest, refiled);
        async Task ReturnedAsync(Guid filing, string note) => await Send(new RecordFilingDecisionCommand(filing, CaseFilings.Returned, Note: note,
            TaskTypeCode: "LabSubmission", TaskDueOn: Today.AddDays(20)));
        // The first names no arrest; the second names it, and refiles the first; the third names none, and refiles the second.
        var first = await FileAsync(caseId, r.NameId, null);
        await ReturnedAsync(first, "Zebra: the photo log.");
        var second = await RefileAsync(r.ArrestId, first);
        await Send(new FileCaseCommand(second, CaseFilings.Email, Certified: true, "CR-26-0413"));
        await ReturnedAsync(second, "Walrus: the print comparison.");
        var third = await RefileAsync(null, second);
        Assert.Equal(2, (await Send(new ExportFilingPacketCommand(third, null))).RefilesFilingNumber);
        await CarryOutAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        await DeliverOutboxAsync();

        const string sent = "Filed with the prosecutor.";
        const string returned = "The prosecutor returned the filing for more work.";
        async Task<(string?[] Reasons, string[] Tasks)> OnCaseAsync()
        {
            var shown = (await Send(new GetCaseByIdQuery(caseId)))!;
            return ([.. shown.History.Where(h => h.Kind == "Status" && h.Title.Contains('→')).Select(h => h.Reason).Order()], [.. shown.Tasks.Select(t => t.Instructions).Order(StringComparer.Ordinal)]);
        }
        async Task<HashSet<Guid>> AuditedAsync() =>
            (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest { PageSize = 200 }))).Items.Select(i => i.AggregateId).ToHashSet();
        AsCustodian();
        var whole = await OnCaseAsync();
        Assert.Equal((2, 2), (whole.Reasons.Count(x => x == sent), whole.Reasons.Count(x => x == returned)));
        Assert.Equal(["Prosecutor returned filing 1: Zebra: the photo log.", "Prosecutor returned filing 2: Walrus: the print comparison."], whole.Tasks);
        Assert.Contains(second, await AuditedAsync());

        AsClerk();
        var told = await OnCaseAsync();
        Assert.Equal((1, 1, whole.Reasons.Length), (told.Reasons.Count(x => x == sent), told.Reasons.Count(x => x == returned), told.Reasons.Length));
        Assert.Contains("Prosecutor returned filing 1: Zebra: the photo log.", told.Tasks);
        Assert.Equal(2, told.Tasks.Length); // the work stays, by what its type says
        Assert.DoesNotContain(told.Tasks, t => t.Contains("filing 2", StringComparison.Ordinal) || t.Contains("Walrus", StringComparison.Ordinal));
        ActAs(Supervisor, AgencyA); // whose tasks they are
        Assert.DoesNotContain(await Send(new GetMyCaseTasksQuery()), t => t.Task.Instructions.Contains("Walrus", StringComparison.Ordinal));
        AsClerk();
        var audited = await AuditedAsync();
        Assert.DoesNotContain(second, audited);
        Assert.Contains(first, audited);

        // The third refiled one that is not there, and its packet, which the prosecutor reads, names none, whoever prints it.
        Assert.DoesNotContain((await Send(new GetCaseFilingsQuery(caseId)))!.Filings, f => f.RefilesNumber is not null || f.RefiledByNumber is not null);
        Assert.Null((await Send(new ExportFilingPacketCommand(third, null))).RefilesFilingNumber);
        AsCustodian();
        Assert.Null((await Send(new ExportFilingPacketCommand(third, null))).RefilesFilingNumber);

        // Asked for with a permission that is not agency-wide, the scope is judged first: it answers as of a filing nobody made. (Their own, since a unit's or
        // a division's is the agency's where an agency has no units.)
        ActAs(UserB, AgencyA);
        ActWith(NoCustodian, NoCustodian.ToDictionary(p => p, _ => PermissionScope.Own));
        var closed = await Assert.ThrowsAnyAsync<Exception>(() => Send(new DiscardCaseFilingCommand(second)));
        var never = await Assert.ThrowsAnyAsync<Exception>(() => Send(new DiscardCaseFilingCommand(Guid.NewGuid())));
        Assert.Equal((never.GetType(), never.Message), (closed.GetType(), closed.Message));

        // The first can be refiled: nothing says that it once was.
        AsClerk();
        Assert.NotEqual(Guid.Empty, await RefileAsync(null, first));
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

    /// <summary>A draft that refiles another filing of the case, for the same office and charge.</summary>
    private async Task<Guid> RefilingAsync(Guid caseId, Guid defendantId, Guid? arrestId, Guid refiles)
    {
        Guid officeId, chargeId;
        await using (var db = CreateDb())
        {
            officeId = await db.CaseFilings.IgnoreQueryFilters().Where(f => f.Id == refiles).Select(f => f.ProsecutorOfficeId).SingleAsync();
            chargeId = await db.Charges.Where(c => c.AgencyId == AgencyA && c.DpsOffenseCode == "22990004").Select(c => c.Id).SingleAsync();
        }
        return await Send(new StartCaseFilingCommand(caseId, defendantId, arrestId, officeId, CaseFilings.InCustody, [new FilingChargeInput(chargeId, 1)], refiles));
    }

    /// <summary>An entry on a sealed report, of a person, of property or of a vehicle, answers by an id kept from before the seal as an id that nothing has.</summary>
    [Fact]
    public async Task An_entry_on_a_sealed_report_is_by_its_id_no_entry_to_anybody_but_the_custodian()
    {
        var r = await ArrestAsync();
        var witness = await CreateNameAsync("Harrowgate", "Simone", new DateTime(1984, 2, 9));
        var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, witness, role));
        var stolen = await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7");
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput { PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple" }))).Id;
        var property = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, item, stolen, null, new ReportPropertyFactsInput()));
        var car = (await Send(new CreateVehicleCommand(new VehicleDetailsInput { VinState = VehicleVinStates.Unknown, MakeCode = "HOND", VehicleTypeCode = VehicleTypes.Automobile }, null))).Id;
        var suspects = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        var vehicle = await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, car, suspects, null));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);

        AsClerk();
        foreach (var (of, act) in new (Guid, Func<Guid, Task>)[]
                 {
                     (entry, id => Send(new RefreshReportPersonCommand(id))),
                     (entry, id => Send(new UpdateReportPersonCommand(id, role, true, null, null, null))),
                     (entry, id => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id))),
                     (property, id => Send(new RefreshReportPropertyCommand(id))),
                     (property, id => Send(new UpdatePropertyInvolvementCommand(id, new ReportPropertyFactsInput()))),
                     (property, id => Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, id, stolen, null))),
                     (property, id => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, id))),
                     (vehicle, id => Send(new RefreshReportVehicleCommand(id))),
                     (vehicle, id => Send(new UpdateVehicleInvolvementCommand(id, new ReportVehicleFactsInput()))),
                     (vehicle, id => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, id))),
                 })
        {
            var closed = await Assert.ThrowsAnyAsync<Exception>(() => act(of));
            var never = await Assert.ThrowsAnyAsync<Exception>(() => act(Guid.NewGuid()));
            Assert.Equal((never.GetType(), never.Message), (closed.GetType(), closed.Message));
        }

        // Nor by the scope of a permission that is not agency-wide, which is judged before the entry is read.
        ActWith(NoCustodian, NoCustodian.ToDictionary(p => p, _ => PermissionScope.Own));
        Assert.Equal((await Assert.ThrowsAnyAsync<Exception>(() => Send(new RefreshReportPersonCommand(Guid.NewGuid())))).Message,
            (await Assert.ThrowsAnyAsync<Exception>(() => Send(new RefreshReportPersonCommand(entry)))).Message);

        // The custodian still works on the report.
        AsCustodian();
        var mine = await Xunit.Record.ExceptionAsync(() => Send(new RefreshReportPersonCommand(entry)));
        Assert.True(mine is null || !mine.Message.Contains("not found", StringComparison.OrdinalIgnoreCase), mine?.Message);
    }

    /// <summary>
    /// A narrative and a pseudonym of a sealed report, by an id kept from before the seal, are what an id that nothing has is, also where the scope of the
    /// permission is judged before either is read.
    /// </summary>
    [Theory]
    [InlineData(PermissionScope.Agency)]
    [InlineData(PermissionScope.Own)]
    public async Task A_narrative_and_a_pseudonym_of_a_sealed_report_answer_by_their_ids_as_what_was_never_there(PermissionScope scope)
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        Guid narrative;
        var victim = await CreateNameAsync("Harrowgate", "Simone", new DateTime(1984, 2, 9));
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        async Task AnsweredAsync(Func<Guid, Task> act, Guid of, string answer)
        {
            foreach (var id in new[] { Guid.NewGuid(), of })
                Assert.Equal(answer, (await Assert.ThrowsAnyAsync<InvalidOperationException>(() => act(id))).Message);
        }
        await using (var db = CreateDb())
        {
            narrative = await db.NarrativeLinks.Where(l => l.OwnerId == r.IncidentId).Select(l => l.NarrativeId).SingleAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(r.IncidentId, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(UserB, AgencyA);
        ActWith(NoCustodian, NoCustodian.ToDictionary(p => p, _ => scope));
        await AnsweredAsync(id => Send(new AcquireNarrativeLockCommand(id)), narrative, "Narrative record not found.");
        await AnsweredAsync(id => Send(new WithdrawVictimPseudonymCommand(id, Guid.NewGuid(), "Recorded in error.")), pseudonym, "Pseudonym not found.");
    }
}
