using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A record that names the order's subject only as who drove or owned a vehicle on it, or owned an item (roadmap 1.20, before PR 11): the search finds it, the
/// order takes the person out of it, and the check after a restored backup notices when it names them again. No list of people on it has them.
/// </summary>
public sealed class CourtOrderDriversAndOwnersTests : CourtOrderSealHarness
{
    private const string VictimName = "Odalys Harbinger";
    private const string NotOnReport = "The person named is not on this report.";

    /// <summary>How a record names somebody.</summary>
    public enum By
    {
        Driver,
        VehicleOwner,
        ItemOwner,
    }

    private readonly TestFieldKeys _keys = new();
    private int _vehicles;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    private static string ReasonOf(By by) => by == By.ItemOwner ? CourtOrders.MatchedProperty : CourtOrders.MatchedVehicle;

    private static string PermissionOf(By by) => by == By.ItemOwner ? Permissions.PropertyRead : Permissions.VehicleRead;

    /// <summary>Puts a vehicle or an item of its own on the record, which names the person as this and says nothing else of anybody.</summary>
    /// <returns>Its entry on the record.</returns>
    private async Task<Guid> NameOnAsync(string type, Guid record, By by, Guid person)
    {
        if (by == By.ItemOwner)
        {
            var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = "77", IsIdentifiable = true, Description = "Crate of tools", SerialNumberState = PropertySerialStates.Unknown,
            }))).Id;
            return await Send(new LinkPropertyInvolvementCommand(type, record, item, await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null,
                new ReportPropertyFactsInput { Value = 90, OwnerNameId = person }));
        }
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2003 + ++_vehicles, MakeCode = "HOND", Model = "Accord", StyleCode = "4D", PrimaryColorCode = "SIL",
        }))).Id;
        return await Send(new LinkVehicleInvolvementCommand(type, record, vehicle, await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null,
            by == By.Driver ? new ReportVehicleFactsInput { DriverNameId = person } : new ReportVehicleFactsInput { OwnerNameId = person }));
    }

    /// <summary>Somebody else's report: nothing on it but a suspect, no text, and what the test puts there.</summary>
    private async Task<(Guid Report, Guid Suspect)> OfAnotherAsync()
    {
        var report = await CreateIncidentAsync();
        await WithoutTextAsync(report);
        var suspect = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        await PutOnReportAsync(report, suspect, "Suspect");
        return (report, suspect);
    }

    private async Task<Guid?> NamedByAsync(Guid entry, By by)
    {
        await using var db = CreateDb();
        return by switch
        {
            By.ItemOwner => await db.PropertyInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry).Select(x => x.OwnerNameId).SingleAsync(),
            By.Driver => await db.VehicleInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry).Select(x => x.DriverNameId).SingleAsync(),
            _ => await db.VehicleInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry).Select(x => x.OwnerNameId).SingleAsync(),
        };
    }

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;

    private async Task<Guid> AboutAsync(string subject) =>
        (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), subject, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]))).Id;

    private static async Task<DomainException> NotTakenAsync(Func<Task> add)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(add);
        Assert.Equal(CourtOrders.InvolvementCode, refused.Code);
        return refused;
    }

    // ---- The search ----

    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task A_report_that_names_the_person_only_by_a_vehicle_or_an_item_is_a_candidate(By by)
    {
        var r = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, r.NameId);
        var caseId = await OpenCaseAsync(report);
        var orderId = await LogAsync(Today.AddDays(-5));

        var found = await CandidatesAsync(orderId);
        var candidate = Assert.Single(found.Candidates, c => c.RecordId == report);
        Assert.Equal((CourtOrders.IncidentRecord, GetCourtOrderCandidatesHandler.Undecided), (candidate.RecordType, candidate.Decision));
        Assert.Equal([ReasonOf(by)], candidate.Reasons);
        Assert.Equal([r.NameId], candidate.PersonNameIds!);
        Assert.Contains(ReasonOf(by), CourtOrders.MatchReasons);
        // The report is another's, so it is suggested that the person is taken out of it; and its case comes with it.
        Assert.Equal((true, CourtOrders.Obliterate), (candidate.ConcernsOthers, candidate.SuggestedDisposition));
        Assert.Equal([r.NameId], Assert.Single(found.Candidates, c => c.RecordId == caseId).PersonNameIds!);

        // The scope is not declared before somebody has decided it.
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove));
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, found.Candidates.Where(c => c.RecordId != report && c.RecordId != r.ArrestId)
            .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList(), CourtOrders.DifferentPerson));
        Assert.Equal(1, (await CandidatesAsync(orderId)).UndecidedCount);
        Assert.Equal("court-order.candidates-undecided",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, report, CourtOrders.Obliterate, r.NameId, "The report is another's too."));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
    }

    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task An_arrest_of_another_that_names_the_person_only_so_is_a_candidate_with_its_report(By by)
    {
        var r = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await NameOnAsync(InvolvementOwnerTypes.Arrest, theirs.ArrestId, by, r.NameId);

        var found = await CandidatesAsync(await LogAsync(Today.AddDays(-5)));
        var arrest = Assert.Single(found.Candidates, c => c.RecordId == theirs.ArrestId);
        Assert.Equal([ReasonOf(by)], arrest.Reasons);
        Assert.Equal([r.NameId], arrest.PersonNameIds!);
        Assert.Equal((true, null), (arrest.ConcernsOthers, arrest.SuggestedDisposition));
        Assert.Equal([CourtOrders.MatchedLinked], Assert.Single(found.Candidates, c => c.RecordId == theirs.IncidentId).Reasons);
    }

    [Fact]
    public async Task A_citation_of_another_with_an_item_of_the_persons_is_a_candidate()
    {
        var r = await ArrestAsync();
        var driver = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var citation = await CitationAsync(driver, "CT-26-1");
        await NameOnAsync(InvolvementOwnerTypes.Citation, citation, By.ItemOwner, r.NameId);

        var found = Assert.Single((await CandidatesAsync(await LogAsync(Today.AddDays(-5)))).Candidates, c => c.RecordId == citation);
        Assert.Equal([CourtOrders.MatchedProperty], found.Reasons);
        Assert.Equal([r.NameId], found.PersonNameIds!);
    }

    /// <summary>As for a person taken off a report: only what is on it now is searched. And a vehicle on it that names another says nothing of the subject.</summary>
    [Fact]
    public async Task A_vehicle_taken_off_the_report_or_one_that_names_another_makes_it_no_candidate()
    {
        var r = await ArrestAsync();
        var (report, suspect) = await OfAnotherAsync();
        var (still, _) = await OfAnotherAsync();
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, r.NameId)));
        await NameOnAsync(InvolvementOwnerTypes.Incident, still, By.Driver, suspect);

        var found = await CandidatesAsync(await LogAsync(Today.AddDays(-5)));
        Assert.DoesNotContain(found.Candidates, c => c.RecordId == report || c.RecordId == still);
    }

    /// <summary>D14: a report that names anyone else in any role is not removed on the clerk's word, and is not suggested for it.</summary>
    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task A_report_on_which_another_drove_or_owned_something_is_not_the_persons_alone(By by)
    {
        var r = await ArrestAsync();
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var (alone, shared) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        foreach (var report in new[] { alone, shared })
            await PutOnReportAsync(report, r.NameId, "Suspect");
        await NameOnAsync(InvolvementOwnerTypes.Incident, alone, by, r.NameId);
        await NameOnAsync(InvolvementOwnerTypes.Incident, shared, by, other);
        var orderId = await LogAsync(Today.AddDays(-5));

        var found = await CandidatesAsync(orderId);
        var (theirs, both) = (Assert.Single(found.Candidates, c => c.RecordId == alone), Assert.Single(found.Candidates, c => c.RecordId == shared));
        Assert.Equal((false, CourtOrders.Remove), (theirs.ConcernsOthers, theirs.SuggestedDisposition));
        Assert.Contains(ReasonOf(by), theirs.Reasons);
        Assert.Equal((true, CourtOrders.Obliterate), (both.ConcernsOthers, both.SuggestedDisposition));
        Assert.Equal([CourtOrders.MatchedPersonInvolved], both.Reasons);
        Assert.Equal("court-order.instruction", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, shared, CourtOrders.Remove)))).Code);
    }

    /// <summary>The report shows the vehicle or the item to nobody without its permission, so the search does not say by which it was found: only that it is to be decided.</summary>
    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task Whoever_may_not_read_what_names_the_person_is_told_only_that_the_report_is_to_be_decided(By by)
    {
        var r = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, r.NameId);
        var orderId = await LogAsync(Today.AddDays(-5));
        var undecided = (await CandidatesAsync(orderId)).UndecidedCount;

        ActWith(Clerk.Except([PermissionOf(by)]).ToHashSet());
        var found = await CandidatesAsync(orderId);
        Assert.Equal(undecided, found.UndecidedCount);
        var candidate = Assert.Single(found.Candidates, c => c.RecordId == report);
        Assert.Equal([CourtOrders.MatchedLinked], candidate.Reasons);
        Assert.Empty(candidate.PersonNameIds!);
        // Nor does an attempt to take them out of it, or of its case: that is answered as for anybody who is not on it.
        var caseId = await OpenCaseAsync(report);
        Assert.Equal(NotOnReport, (await NotTakenAsync(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, r.NameId))).Message);
        await NotTakenAsync(() => TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.NameId));
        // The other of the two permissions is no help, and with its own the person is taken out of both.
        ActWith(Clerk);
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, r.NameId);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.NameId);
    }

    /// <summary>Beside a reason they may be told, nothing says that there is one they may not.</summary>
    [Theory]
    [InlineData(By.Driver, By.ItemOwner)]
    [InlineData(By.ItemOwner, By.Driver)]
    public async Task Whoever_may_read_one_of_two_things_that_name_the_person_is_told_of_that_one(By hidden, By shown)
    {
        var r = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        foreach (var by in new[] { hidden, shown })
            await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, r.NameId);
        var orderId = await LogAsync(Today.AddDays(-5));

        ActWith(Clerk.Except([PermissionOf(hidden)]).ToHashSet());
        var candidate = Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == report);
        Assert.Equal([ReasonOf(shown)], candidate.Reasons);
        Assert.Equal([r.NameId], candidate.PersonNameIds!);
    }

    /// <summary>
    /// The arrest's lists of vehicles and items show a protected victim by a pseudonym, as its list of people does: whoever may not know them is told nothing of
    /// the arrest, nor of what is linked to it, whoever the order is about and whether or not they may read the vehicle.
    /// </summary>
    [Theory]
    [InlineData(By.Driver, VictimName)]
    [InlineData(By.VehicleOwner, SubjectName)]
    [InlineData(By.ItemOwner, VictimName)]
    public async Task An_arrest_whose_vehicle_or_item_names_the_victim_is_counted_and_not_shown_to_whoever_may_not_know_them(By by, string subject)
    {
        var r = await SharedReportAsync();
        await NameOnAsync(InvolvementOwnerTypes.Arrest, r.ArrestId, by, r.VictimId);
        var orderId = await AboutAsync(subject);
        var before = await CandidatesAsync(orderId);
        Assert.Contains(subject == VictimName ? r.VictimId : r.PersonId, Assert.Single(before.Candidates, c => c.RecordId == r.ArrestId).PersonNameIds!);

        foreach (var without in new string[][] { [Permissions.RecordsPseudonym], [Permissions.RecordsPseudonym, PermissionOf(by)] })
        {
            ActWith(Clerk.Except(without).ToHashSet());
            var found = await CandidatesAsync(orderId);
            Assert.DoesNotContain(r.ArrestId.ToString(), JsonSerializer.Serialize(found), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before.UndecidedCount, found.UndecidedCount);
            Assert.True(found.HiddenUndecidedCount >= 1);
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
                orderId, null, [new CourtOrderCandidateRef(CourtOrders.ArrestRecord, r.ArrestId)], CourtOrders.DifferentPerson)));
            Assert.Equal(CourtOrders.PseudonymCode, refused.Code);
        }
    }

    /// <summary>A sealed report that names the subject only so is told of to no one but a custodian, as any other (D25).</summary>
    [Fact]
    public async Task A_sealed_report_that_names_the_person_only_so_is_neither_listed_nor_counted_for_the_clerk()
    {
        var r = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        AsClerk();
        var before = (await CandidatesAsync(orderId)).UndecidedCount;
        AsCustodian();
        await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, r.NameId);
        await SealAsync(CourtOrders.IncidentRecord, report);
        Assert.True(Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == report).IsSealed);

        AsClerk();
        var found = await CandidatesAsync(orderId);
        Assert.Equal((before, 0), (found.UndecidedCount, found.HiddenCount));
        Assert.DoesNotContain(found.Candidates, c => c.RecordId == report);
    }

    /// <summary>Whoever drove or owned something on a report loses it with the seal, and the custodian is told of them; of one they may not read, that there is one.</summary>
    [Fact]
    public async Task Whoever_drove_or_owned_something_on_a_report_is_among_those_it_closes_for()
    {
        var r = await ArrestAsync();
        var (driver, owner) = (await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1)), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        await NameOnAsync(InvolvementOwnerTypes.Incident, r.IncidentId, By.Driver, driver);
        await NameOnAsync(InvolvementOwnerTypes.Incident, r.IncidentId, By.ItemOwner, owner);
        await NameOnAsync(InvolvementOwnerTypes.Incident, r.IncidentId, By.VehicleOwner, r.NameId);
        await PutOnReportAsync(r.IncidentId, owner, "Witness");
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Seal, Instruction: "Adviser: as the order says."));

        var closes = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(orderId)))!.Reports);
        Assert.Equal([owner, driver], closes.OtherPeople!.Select(p => p.NameId));
        Assert.Equal(0, closes.OtherPeopleNotShown);

        ActWith(Clerk.Except([Permissions.VehicleRead, Permissions.PropertyRead]).ToHashSet());
        closes = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(orderId)))!.Reports);
        // The owner is on its list of people as well.
        Assert.Equal([owner], closes.OtherPeople!.Select(p => p.NameId));
        Assert.Equal(1, closes.OtherPeopleNotShown);
    }

    // ---- The person taken out ----

    /// <summary>The person's own records removed, their name record among them, and they are taken out of another's report. The backup is from before that, or from before the order.</summary>
    private async Task<(Guid OrderId, Guid Report, Guid Suspect, Record Own)> TakenOutAsync(Func<Guid, Guid, Task> names, bool beforeTheOrder = false)
    {
        var own = await ArrestAsync();
        var (report, suspect) = await OfAnotherAsync();
        await names(report, own.NameId);
        await DeliverOutboxAsync();
        if (beforeTheOrder)
            BackUp();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, own.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, own.IncidentId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        if (!beforeTheOrder)
            BackUp();
        await CarryOutAsync(orderId);
        return (orderId, report, suspect, own);
    }

    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task The_person_is_taken_out_of_a_report_that_names_them_only_so_and_their_name_record_goes(By by)
    {
        var own = await ArrestAsync();
        var (report, suspect) = await OfAnotherAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, own.NameId);
        var others = await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, suspect);
        await DeliverOutboxAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        foreach (var (type, id) in new[] { (CourtOrders.ArrestRecord, own.ArrestId), (CourtOrders.IncidentRecord, own.IncidentId), (CourtOrders.NameRecord, own.NameId) })
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        var lineId = await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        Assert.Empty(Assert.Single((await GetAsync(orderId)).ScopeLines, l => l.Id == lineId).InvolvementIds ?? []);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Null(await NamedByAsync(entry, by));
        Assert.Equal(suspect, await NamedByAsync(others, by));
        await using var db = CreateDb();
        Assert.False(await db.Names.IgnoreQueryFilters().AnyAsync(n => n.Id == own.NameId));
        Assert.True(await db.Incidents.AnyAsync(i => i.Id == report));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>One that was taken off the report still says whose it was, and would keep the name record from going.</summary>
    [Fact]
    public async Task A_vehicle_taken_off_the_report_that_still_names_them_as_driver_is_reason_enough_to_take_them_out_of_it()
    {
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, own.NameId);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry));
        var orderId = await LogAsync(Today.AddDays(-5));

        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Null(await NamedByAsync(entry, By.Driver));
    }

    /// <summary>What they drove says nothing of which of their entries go: whoever has some says which.</summary>
    [Fact]
    public async Task A_victim_of_the_crime_data_whose_vehicle_or_item_is_on_the_report_is_refused_when_the_line_is_added()
    {
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        await PlantAsync("IncidentVictims", ("IncidentId", report), ("SequenceNumber", 1), ("NameId", own.NameId), ("VictimType", "I"));
        await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.ItemOwner, own.NameId);
        await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.VehicleOwner, own.NameId);
        var orderId = await LogAsync(Today.AddDays(-5));

        const string victim = "The report's crime data lists the person as a victim, and no entry of theirs does. Take them off there first.";
        Assert.Equal(victim, (await NotTakenAsync(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId))).Message);
        // Whoever may not read what is theirs is told the same.
        ActWith(Clerk.Except([Permissions.PropertyRead, Permissions.VehicleRead]).ToHashSet());
        Assert.Equal(victim, (await NotTakenAsync(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId))).Message);
        ActWith(Clerk);

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"DELETE FROM \"IncidentVictims\" WHERE \"IncidentId\" = {report}");
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
    }

    [Fact]
    public async Task A_witness_who_drove_as_well_is_not_taken_out_before_their_entry_is_named()
    {
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, own.NameId);
        var witness = await PutOnReportAsync(report, own.NameId, "Witness");
        var orderId = await LogAsync(Today.AddDays(-5));

        Task<Guid> AddAsync(IReadOnlyList<Guid>? entries) => Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, report,
            CourtOrders.Obliterate, own.NameId, "The report is another's too.", InvolvementIds: entries));
        foreach (var none in new IReadOnlyList<Guid>?[] { null, [] })
            Assert.StartsWith("The person named is on this report in no offender's role.", (await NotTakenAsync(() => AddAsync(none))).Message, StringComparison.Ordinal);
        await AddAsync([witness]);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Null(await NamedByAsync(entry, By.Driver));
        await using var db = CreateDb();
        Assert.False(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(x => x.Id == witness));
    }

    /// <summary>
    /// Whoever drove can be the offender the report lists without a name: nobody takes that on a guess. Somebody says who it is, or what the person was there.
    /// Whoever owned something is not taken for one.
    /// </summary>
    [Theory]
    [InlineData(By.Driver, true)]
    [InlineData(By.VehicleOwner, false)]
    [InlineData(By.ItemOwner, false)]
    public async Task An_offender_without_a_name_can_be_whoever_drove_and_waits_for_somebody_to_say(By by, bool waits)
    {
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, own.NameId);
        await PlantAsync("IncidentOffenders", ("IncidentId", report), ("SequenceNumber", 1), ("Age", "36"), ("Sex", "M"), ("Race", "W"));
        var orderId = await LogAsync(Today.AddDays(-5));
        var lineId = await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        if (waits)
        {
            var refused = (await RefusedAsync(orderId)).Message;
            // Word for word what is said of somebody an arrest makes an offender: whoever may not read vehicles can read this.
            Assert.Contains("lists somebody and does not say who it is: this person, or somebody else. Link that entry to their name record, or list this person there as an "
                            + "entry of their own. If they were no offender in it, put them on the report in the role they had instead", refused, StringComparison.Ordinal);
            Assert.DoesNotContain("vehicle", refused, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("drove", refused, StringComparison.OrdinalIgnoreCase);
            var witness = await PutOnReportAsync(report, own.NameId, "Witness");
            await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.Obliterate, own.NameId, "The report is another's too.",
                Instruction: "Adviser: take them out of it.", InvolvementIds: [witness]));
            await ConfirmAsync(orderId);
            await ReadTextsAsync(orderId);
        }
        await CarryOutAsync(orderId);

        Assert.Null(await NamedByAsync(entry, by));
        await using var db = CreateDb();
        Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == report)).Offenders);
    }

    [Theory]
    [InlineData(By.Driver)]
    [InlineData(By.VehicleOwner)]
    [InlineData(By.ItemOwner)]
    public async Task Somebody_mistaken_for_another_is_taken_off_an_arrest_that_names_them_only_so(By by)
    {
        var own = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await WithoutTextAsync(theirs.IncidentId);
        var orderId = await MistakenAsync();
        // Nothing on the arrest names them yet; and whoever may not read what does is told the same.
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(() => LineAsync(orderId, theirs.ArrestId, own.NameId))).Code);
        var entry = await NameOnAsync(InvolvementOwnerTypes.Arrest, theirs.ArrestId, by, own.NameId);
        ActWith(Clerk.Except([PermissionOf(by)]).ToHashSet());
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(() => LineAsync(orderId, theirs.ArrestId, own.NameId))).Code);
        ActWith(Clerk);

        await LineAsync(orderId, theirs.ArrestId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Null(await NamedByAsync(entry, by));
        await using var db = CreateDb();
        Assert.Equal(theirs.NameId, (await db.Arrests.SingleAsync(a => a.Id == theirs.ArrestId)).NameId);
    }

    // ---- After a restored backup ----

    /// <summary>No row of theirs went, so none is back: what says it is that the vehicle or the item names somebody again. Also where the backup does not have the order.</summary>
    [Theory]
    [InlineData(By.Driver, false)]
    [InlineData(By.VehicleOwner, false)]
    [InlineData(By.ItemOwner, false)]
    [InlineData(By.Driver, true)]
    [InlineData(By.ItemOwner, true)]
    public async Task A_vehicle_or_an_item_that_names_the_person_again_is_emptied_again(By by, bool beforeTheOrder)
    {
        var entry = Guid.Empty;
        var (orderId, report, _, own) = await TakenOutAsync(async (report, person) => entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, by, person), beforeTheOrder);
        // The rest stays gone, as after an earlier check: only this is back.
        await RestoreAsync();
        await CheckAsync();
        Assert.Null(await NamedByAsync(entry, by));
        Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));

        // Somebody drives it later, or it is found to be another's: that is no concern of the order's.
        var later = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        await SetAsync(entry, by, later);
        Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));
        Assert.Equal(later, await NamedByAsync(entry, by));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(report));
        if (!beforeTheOrder)
            Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var db = CreateDb();
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == own.ArrestId));
    }

    private static (int, int, int) Unfinished(CourtOrderRestoreReport report) => (report.RemovedAgain, report.Unresolved, report.Held);

    /// <summary>As the report's own screens save it: with when it was saved.</summary>
    private async Task SetAsync(Guid entry, By by, Guid name, DateTime? savedAt = null)
    {
        await using var db = CreateDb();
        var now = savedAt ?? DateTime.UtcNow;
        if (by == By.ItemOwner)
            await db.PropertyInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OwnerNameId, name).SetProperty(x => x.ModifiedAt, now));
        else if (by == By.Driver)
            await db.VehicleInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.DriverNameId, name).SetProperty(x => x.ModifiedAt, now));
        else
            await db.VehicleInvolvements.IgnoreQueryFilters().Where(x => x.Id == entry)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OwnerNameId, name).SetProperty(x => x.ModifiedAt, now));
    }

    /// <summary>Of an order that took them out of one report and did nothing else, no row is deleted twice: the check finds the name by itself, says so, and finishes the order.</summary>
    [Fact]
    public async Task An_order_of_which_only_a_name_on_a_vehicle_is_back_is_finished_and_told_of()
    {
        await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        Guid person;
        await using (var db = CreateDb())
            person = await db.Names.Where(n => n.LastOrBusinessName == "Quillfeather").Select(n => n.Id).SingleAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, person);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        BackUp();
        await CarryOutAsync(orderId);
        Assert.Null(await NamedByAsync(entry, By.Driver));
        await RestoreAsync();
        Assert.Equal(person, await NamedByAsync(entry, By.Driver));

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Null(await NamedByAsync(entry, By.Driver));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.StartsWith("Records that a court order had removed were back", Assert.Single(await RowsOfTheCheckAsync()).Message, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
        Assert.Contains("\"ownersEmptied\":1", Assert.Single(await RowsOfTheCheckAsync()).Payload, StringComparison.Ordinal);
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>
    /// The backup is from before the order was entered, and names on one of the two vehicles whoever was there before the person. That neither names anybody is how the
    /// order left them; of the one who was there before, nothing else is taken off the report: nobody is taken for the person on a guess.
    /// </summary>
    [Fact]
    public async Task A_vehicle_that_names_whoever_was_there_before_is_as_the_order_left_it_and_nothing_else_of_theirs_goes()
    {
        var other = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        var (first, second) = (Guid.Empty, Guid.Empty);
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        first = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, own.NameId);
        second = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, other);
        var theirs = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.ItemOwner, other);
        var entry = await PutOnReportAsync(report, other, "Suspect");
        await PlantAsync("IncidentOffenders", ("IncidentId", report), ("SequenceNumber", 1), ("NameId", other), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        await DeliverOutboxAsync();
        BackUp();
        await Send(new UpdateVehicleInvolvementCommand(second, new ReportVehicleFactsInput { DriverNameId = own.NameId }));
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        Assert.Equal((1, 0, 0), Unfinished(await CheckAsync()));

        Assert.Equal((null, null), (await NamedByAsync(first, By.Driver), await NamedByAsync(second, By.Driver)));
        Assert.Equal(other, await NamedByAsync(theirs, By.ItemOwner));
        await using var db = CreateDb();
        Assert.True(await db.NameInvolvements.AnyAsync(x => x.Id == entry && x.UnlinkedAtUtc == null));
        Assert.Equal(other, Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == report)).Offenders).NameId);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(report));
        Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));
    }

    /// <summary>
    /// The arrest is another's, and says so: a vehicle on it that the order emptied is no reason to ask who that is. Only where the vehicle names the one arrested does
    /// nothing say whether they are whom the order took off it, and the arrest stays hidden until somebody does.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task On_an_arrest_a_vehicle_is_emptied_again_where_it_does_not_name_the_one_arrested(bool namesArrestee)
    {
        var own = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await WithoutTextAsync(theirs.IncidentId);
        var before = namesArrestee ? theirs.NameId : own.NameId;
        var entry = await NameOnAsync(InvolvementOwnerTypes.Arrest, theirs.ArrestId, By.Driver, before);
        BackUp();
        if (namesArrestee)
            await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { DriverNameId = own.NameId }));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, theirs.ArrestId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        var found = await CheckAsync();
        Assert.Equal(namesArrestee ? (0, 1) : (1, 0), (found.RemovedAgain, found.Unresolved));

        Assert.Equal(namesArrestee ? before : null, await NamedByAsync(entry, By.Driver));
        await using var db = CreateDb();
        Assert.Equal(theirs.NameId, (await db.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == theirs.ArrestId)).NameId);
        Assert.Equal(namesArrestee, (await MarksOfAsync(theirs.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
    }

    /// <summary>
    /// One line of the order waits for somebody and the other is done: what is there to do of the one that is done is done once, and the report of the one that waits
    /// stays hidden however often the check runs.
    /// </summary>
    [Fact]
    public async Task The_line_that_is_done_again_does_not_stand_for_the_one_that_waits()
    {
        var own = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await WithoutTextAsync(theirs.IncidentId);
        var waits = await NameOnAsync(InvolvementOwnerTypes.Arrest, theirs.ArrestId, By.Driver, theirs.NameId);
        var third = await ArrestAsync("AR-26-CO3", "Brack", "Ottoline", new DateTime(1971, 1, 1));
        await WithoutTextAsync(third.IncidentId);
        var done = await NameOnAsync(InvolvementOwnerTypes.Arrest, third.ArrestId, By.Driver, own.NameId);
        BackUp();
        await Send(new UpdateVehicleInvolvementCommand(waits, new ReportVehicleFactsInput { DriverNameId = own.NameId }));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, theirs.ArrestId, own.NameId);
        await LineAsync(orderId, third.ArrestId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        for (var check = 0; check < 3; check++)
        {
            var found = await CheckAsync();
            Assert.Equal((check == 0 ? 1 : 0, 1), (found.RemovedAgain, found.Unresolved));
            // Whoever is put on it later is no concern of the order's, saved with a clock that is behind or not.
            await SetAsync(done, By.Driver, theirs.NameId, DateTime.UtcNow.AddDays(-3));
            Assert.True((await MarksOfAsync(theirs.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        }

        Assert.Equal((theirs.NameId, theirs.NameId), (await NamedByAsync(waits, By.Driver), await NamedByAsync(done, By.Driver)));
        Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
    }

    /// <summary>
    /// Who only drove has no entry on the report, so the repeat asks who was on it by an arrest that went with the order. An arrest of somebody else says nothing of the
    /// driver: nobody else is taken off the report, and somebody is told to read it.
    /// </summary>
    [Fact]
    public async Task An_arrest_of_another_that_the_order_removed_does_not_say_who_only_drove()
    {
        var own = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await WithoutTextAsync(theirs.IncidentId);
        var mine = await NameOnAsync(InvolvementOwnerTypes.Incident, theirs.IncidentId, By.Driver, own.NameId);
        var theirCar = await NameOnAsync(InvolvementOwnerTypes.Incident, theirs.IncidentId, By.Driver, theirs.NameId);
        var theirItem = await NameOnAsync(InvolvementOwnerTypes.Incident, theirs.IncidentId, By.ItemOwner, theirs.NameId);
        var witness = await PutOnReportAsync(theirs.IncidentId, theirs.NameId, "Witness");
        await PlantAsync("IncidentOffenders", ("IncidentId", theirs.IncidentId), ("SequenceNumber", 1), ("NameId", theirs.NameId), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        await DeliverOutboxAsync();
        BackUp();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, own.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, own.IncidentId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, theirs.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, theirs.IncidentId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        var found = await CheckAsync();

        Assert.Equal(0, found.Unresolved);
        Assert.Null(await NamedByAsync(mine, By.Driver));
        Assert.Equal((theirs.NameId, theirs.NameId), (await NamedByAsync(theirCar, By.Driver), await NamedByAsync(theirItem, By.ItemOwner)));
        await using var db = CreateDb();
        Assert.True(await db.NameInvolvements.AnyAsync(x => x.Id == witness && x.UnlinkedAtUtc == null));
        Assert.Equal(theirs.NameId, Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == theirs.IncidentId)).Offenders).NameId);
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == theirs.ArrestId));
        Assert.Contains("\"textsToRead\":1", Assert.Single(await RowsOfTheCheckAsync()).Payload, StringComparison.Ordinal);
    }

    /// <summary>Who was on the report by an arrest and drove as well is whom that arrest says, where the vehicle names them again: nothing is left to ask.</summary>
    [Fact]
    public async Task An_arrest_says_who_was_on_the_report_where_a_vehicle_names_them_too()
    {
        var own = await ArrestAsync();
        await WithoutTextAsync(own.IncidentId);
        var mine = await NameOnAsync(InvolvementOwnerTypes.Incident, own.IncidentId, By.Driver, own.NameId);
        await DeliverOutboxAsync();
        BackUp();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, own.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, own.IncidentId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        var found = await CheckAsync();

        Assert.Equal(0, found.Unresolved);
        Assert.Null(await NamedByAsync(mine, By.Driver));
        await using var db = CreateDb();
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == own.ArrestId));
        Assert.Contains("\"textsToRead\":0", Assert.Single(await RowsOfTheCheckAsync()).Payload, StringComparison.Ordinal);
    }

    /// <summary>And whatever was saved since the order is as whoever saved it left it, where nothing says any more whom the order was about.</summary>
    [Fact]
    public async Task A_driver_entered_after_the_restore_is_not_taken_for_whom_an_order_that_is_not_there_took_off()
    {
        var entry = Guid.Empty;
        var (_, report, _, _) = await TakenOutAsync(async (report, person) => entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, person), beforeTheOrder: true);
        await RestoreAsync();
        var later = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        await SetAsync(entry, By.Driver, later);

        await CheckAsync();
        await CheckAsync();

        Assert.Equal(later, await NamedByAsync(entry, By.Driver));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(report));
    }

    /// <summary>
    /// The backup is from when the order was entered and nothing on it was decided yet, so the check does its lines on the journal's word and the register's order never
    /// says that they were done. Whoever drives later is no concern of the order's, whether or not somebody then finishes it by hand.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task What_an_order_of_an_earlier_stage_took_is_removed_again_once(bool hasLines, bool finishedByHand)
    {
        var own = await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        var entry = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, own.NameId);
        await DeliverOutboxAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        if (!hasLines)
            BackUp();
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, own.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, own.IncidentId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, own.NameId);
        if (hasLines)
            BackUp();
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Equal((3, 0, 0), Unfinished(await CheckAsync()));
        Assert.Null(await NamedByAsync(entry, By.Driver));
        if (finishedByHand)
        {
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, own.NameId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
            await ConfirmAsync(orderId);
            await ReadTextsAsync(orderId);
            await CarryOutAsync(orderId);
            Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        }

        var later = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { DriverNameId = later }));
        for (var check = 0; check < 2; check++)
            Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));

        Assert.Equal(later, await NamedByAsync(entry, By.Driver));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(report));
        Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
    }

    /// <summary>So with an arrest that somebody was mistaken on: whoever is entered on it after the check is not taken for whom the order took off it.</summary>
    [Fact]
    public async Task Whoever_is_entered_on_an_arrest_after_an_order_of_an_earlier_stage_was_done_again_stays_on_it()
    {
        var own = await ArrestAsync();
        await WithoutTextAsync(own.IncidentId);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        BackUp();
        await LineAsync(orderId, own.ArrestId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Equal((1, 0, 0), Unfinished(await CheckAsync()));

        var later = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == own.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, later));
        for (var check = 0; check < 2; check++)
            Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));

        await using (var db = CreateDb())
            Assert.Equal(later, (await db.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == own.ArrestId)).NameId);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(own.ArrestId));
    }

    /// <summary>
    /// The line is done by the check, and by hand as well when an item of the person's is entered later, and that is restored too: the item is emptied again, and
    /// whoever drove since the first time stays. Each name is held against the entry that says it was emptied.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_line_that_was_carried_out_twice_takes_nobody_who_was_entered_in_between(bool confirmed)
    {
        await ArrestAsync();
        var (report, _) = await OfAnotherAsync();
        Guid person;
        await using (var db = CreateDb())
            person = await db.Names.Where(n => n.LastOrBusinessName == "Quillfeather").Select(n => n.Id).SingleAsync();
        var car = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.Driver, person);
        await DeliverOutboxAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, report, person);
        BackUp();
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Equal((1, 0, 0), Unfinished(await CheckAsync()));
        var later = await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1));
        await Send(new UpdateVehicleInvolvementCommand(car, new ReportVehicleFactsInput { DriverNameId = later }));
        var item = await NameOnAsync(InvolvementOwnerTypes.Incident, report, By.ItemOwner, person);
        await DeliverOutboxAsync();
        if (!confirmed)
            BackUp();
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        if (confirmed)
            BackUp();
        await CarryOutAsync(orderId);
        Assert.Equal((later, null), (await NamedByAsync(car, By.Driver), await NamedByAsync(item, By.ItemOwner)));
        await RestoreAsync();
        Assert.Equal(person, await NamedByAsync(item, By.ItemOwner));

        Assert.Equal((1, 0, 0), Unfinished(await CheckAsync()));

        Assert.Equal((later, null), (await NamedByAsync(car, By.Driver), await NamedByAsync(item, By.ItemOwner)));
        Assert.Equal((0, 0, 0), Unfinished(await CheckAsync()));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(report));
    }

    /// <summary>
    /// In the backup the vehicle still names somebody who was arrested on the report, and whom the report has as its offender. The order took that arrest, and took
    /// somebody else out of the report who only drove: a line about the one arrested would have taken the offender too, so they are not whom it was about.
    /// </summary>
    [Fact]
    public async Task Whom_a_vehicle_named_before_is_not_taken_for_the_driver_where_the_report_has_them_as_its_offender()
    {
        var own = await ArrestAsync();
        var theirs = await ArrestAsync("AR-26-CO2", "Vexley", "Orson", new DateTime(1979, 9, 1));
        await WithoutTextAsync(theirs.IncidentId);
        var car = await NameOnAsync(InvolvementOwnerTypes.Incident, theirs.IncidentId, By.Driver, theirs.NameId);
        await PlantAsync("IncidentOffenders", ("IncidentId", theirs.IncidentId), ("SequenceNumber", 1), ("NameId", theirs.NameId), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        await DeliverOutboxAsync();
        BackUp();
        await Send(new UpdateVehicleInvolvementCommand(car, new ReportVehicleFactsInput { DriverNameId = own.NameId }));
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, theirs.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, theirs.IncidentId, own.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await RestoreAsync();

        Assert.Equal(0, (await CheckAsync()).Unresolved);

        Assert.Null(await NamedByAsync(car, By.Driver));
        await using var db = CreateDb();
        Assert.Equal(theirs.NameId, Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == theirs.IncidentId)).Offenders).NameId);
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == theirs.ArrestId));
        Assert.Contains("\"textsToRead\":1", Assert.Single(await RowsOfTheCheckAsync()).Payload, StringComparison.Ordinal);
    }
}
