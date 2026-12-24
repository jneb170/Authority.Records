using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemReports;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The vehicle of a victim who has a pseudonym (the owner's ruling of 23 December 2026): on the field contact and the report that show the
/// pseudonym its record, plate and VIN are withheld from whoever may not see the name, and kept when they save; nothing about the vehicle leads
/// them back to that report or contact; no print gives its numbers to anyone; and whoever may see the name sees all of it.
/// </summary>
public sealed class VictimVehicleTests : FieldContactHarness
{
    private const string Plate = "ABC1234";
    private const string Vin = "1HGCM82633A004352";

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    private void AsHolder() => ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
    private void AsReader() => ActWith(OfficerWithout(Permissions.RecordsPseudonym));

    private static string Said(object? answer) => JsonSerializer.Serialize(answer, answer?.GetType() ?? typeof(object));

    private static void NamesNoVehicle(object? answer, Guid vehicle)
    {
        var said = Said(answer);
        foreach (var told in new[] { Plate, Vin, vehicle.ToString(), "Pseudovictim" })
            Assert.DoesNotContain(told, said, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Case(Guid Incident, Guid Victim, Guid Other, Guid Vehicle, Guid Pseudonym);

    /// <summary>
    /// An open report with a victim who has the pseudonym A.B., someone else on it, and a vehicle that nothing ties to the victim yet.
    /// </summary>
    private async Task<Case> CaseAsync()
    {
        var (_, incident, victim, other, pseudonym) = await VictimAsync();
        await using var db = CreateDb();
        var vehicle = (await db.Vehicles.SingleAsync()).Id;
        AsHolder();
        return new(incident, victim, other, vehicle, pseudonym);
    }

    /// <summary>A stop linked to the report, with the victim driving the vehicle and someone else in one known by its plate only.</summary>
    private async Task<Guid> StopAsync(Case held)
    {
        var contact = await CreateAsync(await EntryAsync(FieldContactKind.Consensual, null,
            Named(held.Victim, FieldContactPersonRole.Driver) with { VehicleNumber = 1 },
            Named(held.Other, FieldContactPersonRole.Driver) with { VehicleNumber = 2 }) with
        {
            Narrative = "ABC-1234 was parked behind XYZ9876",
            Vehicles = [new() { VehicleId = held.Vehicle, Description = "Dent in the left door" }, new() { PlateNumber = "XYZ9876", PlateStateCode = "TX" }],
        });
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, held.Incident);
        return contact.Id;
    }

    private async Task<FieldContactDto> ViewAsync(Guid contact) =>
        await Send(new GetFieldContactByIdQuery(contact)) ?? throw new InvalidOperationException("The contact is not shown.");

    private static FieldContactEntry SentBack(FieldContactDto view) => new()
    {
        Kind = view.Kind, ReasonId = view.ReasonId, ContactedAt = view.ContactedAt, EndedAt = view.EndedAt, LocationId = view.LocationId,
        LocationDetail = view.LocationDetail, LegalBasis = view.LegalBasis, Narrative = view.Narrative,
        Persons = view.Persons.Select(p => new FieldContactPersonEntry
        {
            LineId = p.LineId, Role = p.Role, NameId = p.NameId, EstimatedAgeLow = p.EstimatedAgeLow, EstimatedAgeHigh = p.EstimatedAgeHigh,
            DescriptionAtTime = p.DescriptionAtTime, VehicleNumber = p.VehicleNumber,
        }).ToList(),
        Vehicles = view.Vehicles.Select(v => new FieldContactVehicleEntry
        {
            LineId = v.LineId, VehicleId = v.VehicleId, PlateNumber = v.PlateNumber, PlateStateCode = v.PlateStateCode, Description = v.Description,
            VehicleWithheld = v.VehicleWithheld,
        }).ToList(),
    };

    private async Task<Guid> OnReportAsync(
        Guid report, Guid vehicle, ReportVehicleFactsInput? facts = null, string role = "SuspectVehicle", string type = InvolvementOwnerTypes.Incident) =>
        await Send(new LinkVehicleInvolvementCommand(type, report, vehicle, await RoleAsync(PicklistTypes.VehicleInvolvementRole, role), null, facts));

    private async Task<ReportVehiclesDto> VehiclesAsync(Guid incident) => (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!;

    private bool Recorded(string request, Guid pseudonym) =>
        _audit.Entries.Last(e => e.RequestName == request).Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym));

    // ---- A field contact ----

    [Fact]
    public async Task A_contact_shows_the_victims_vehicle_without_its_record_plate_or_vin_and_the_other_whole()
    {
        var held = await CaseAsync();
        var contact = await StopAsync(held);

        AsReader();
        var view = await ViewAsync(contact);
        var (theirs, other) = (view.Vehicles[0], view.Vehicles[1]);
        Assert.Equal((true, true, null, null, null), (theirs.VehicleWithheld, theirs.VehicleHidden, theirs.VehicleId, theirs.PlateNumber, theirs.PlateStateCode));
        Assert.Equal((null, 2003, "Accord", null, "Dent in the left door"),
            (theirs.Snapshot!.Vin, theirs.Snapshot.ModelYear, theirs.Snapshot.Model, theirs.Snapshot.SourceRecordNumber, theirs.Description));
        Assert.Equal((false, "XYZ9876", "TX"), (other.VehicleWithheld, other.PlateNumber, other.PlateStateCode));
        Assert.Equal(($"{PseudonymText.Withheld} was parked behind XYZ9876", true), (view.Narrative, view.TextWithheld));
        NamesNoVehicle(view, held.Vehicle);

        AsHolder();
        view = await ViewAsync(contact);
        Assert.Equal((false, (Guid?)held.Vehicle, Plate, Vin), (view.Vehicles[0].VehicleWithheld, view.Vehicles[0].VehicleId, view.Vehicles[0].PlateNumber, view.Vehicles[0].Snapshot!.Vin));
        Assert.Equal("ABC-1234 was parked behind XYZ9876", view.Narrative);
        Assert.True(Recorded(nameof(GetFieldContactByIdQuery), held.Pseudonym));
    }

    [Fact]
    public async Task A_save_keeps_the_vehicle_that_was_withheld_and_refuses_every_change_of_it_alike()
    {
        var held = await CaseAsync();
        var contact = await StopAsync(held);
        var stranger = await VehicleWithAsync("QRS4567", null);

        AsReader();
        var view = await ViewAsync(contact);
        await SaveAsync(contact, SentBack(view) with { LocationDetail = "Back lot" });
        var stored = await StoredAsync(contact);
        var line = stored.Vehicles.Single(v => v.Sequence == 1);
        Assert.Equal(("Back lot", (Guid?)held.Vehicle, Plate, "TX", Vin), (stored.LocationDetail, line.VehicleId, line.PlateNumber, line.PlateStateCode, line.Snapshot!.Vin));
        Assert.Equal(line.Id, stored.Persons.Single(p => p.NameId == held.Victim).InVehicleLineId);

        async Task RefusedAsync(string field, string message, Func<FieldContactEntry, FieldContactEntry> change)
        {
            var error = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, change(SentBack(view))))).Errors);
            Assert.Equal(($"Details.{field}", message), (error.PropertyName, error.ErrorMessage));
        }
        const string Vehicles = FieldContactPseudonyms.VehiclesWithheldMessage, Lines = FieldContactPseudonyms.LineHeldMessage;
        FieldContactEntry First(FieldContactEntry e, Func<FieldContactVehicleEntry, FieldContactVehicleEntry> of) => e with { Vehicles = [of(e.Vehicles[0]), e.Vehicles[1]] };
        // The right guess and a wrong one are the same answer, on its line, on another's and on a new one.
        foreach (var guess in new[] { held.Vehicle, stranger })
        {
            await RefusedAsync("Vehicles[0].VehicleId", Vehicles, e => First(e, v => v with { VehicleId = guess }));
            await RefusedAsync("Vehicles[1].VehicleId", Vehicles, e => e with { Vehicles = [e.Vehicles[0], e.Vehicles[1] with { VehicleId = guess }] });
            await RefusedAsync("Vehicles[2].VehicleId", Vehicles, e => e with { Vehicles = [.. e.Vehicles, new() { VehicleId = guess }] });
        }
        foreach (var plate in new[] { Plate, "QRS4567" })
            await RefusedAsync("Vehicles[0].PlateNumber", Vehicles, e => First(e, v => v with { PlateNumber = plate, PlateStateCode = "TX" }));
        // The line is not left out, nor is the victim taken out of it: that may be all that hides it.
        await RefusedAsync("Persons", Lines, e => e with { Vehicles = [e.Vehicles[1]], Persons = [e.Persons[0] with { VehicleNumber = null }, e.Persons[1] with { VehicleNumber = 1 }] });
        await RefusedAsync("Persons", Lines, e => e with { Persons = [e.Persons[0] with { VehicleNumber = null }, e.Persons[1]] });
        await RefusedAsync("Persons", Lines, e => e with { Persons = [e.Persons[0] with { VehicleNumber = 2 }, e.Persons[1]] });

        // Whoever may see the name may change all of it.
        AsHolder();
        var whole = SentBack(await ViewAsync(contact));
        await SaveAsync(contact, whole with { Vehicles = [whole.Vehicles[1]], Persons = [whole.Persons[0] with { VehicleNumber = null }, whole.Persons[1] with { VehicleNumber = 1 }] });
        Assert.Equal("XYZ9876", Assert.Single((await StoredAsync(contact)).Vehicles).PlateNumber);
    }

    [Fact]
    public async Task A_vehicle_that_came_withheld_is_kept_though_the_pseudonym_was_withdrawn_before_the_save()
    {
        var held = await CaseAsync();
        var contact = await StopAsync(held);
        var entry = await OnReportAsync(held.Incident, held.Vehicle);
        var plate = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles).PlateId;
        Assert.NotNull(plate);
        AsReader();
        var opened = SentBack(await ViewAsync(contact));

        ActInRole(RoleNames.Records);
        await Send(new WithdrawVictimPseudonymCommand(held.Pseudonym, null, "At the victim's request"));

        // Nothing hides the vehicle now, so only the form can say that its blanks are not the officer's.
        AsReader();
        var persons = SentBack(await ViewAsync(contact)).Persons;
        await SaveAsync(contact, opened with { Persons = persons, LocationDetail = "Back lot" });
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { Damage = "Broken lamp", PlateWithheld = true }));
        var line = (await StoredAsync(contact)).Vehicles.Single(v => v.Sequence == 1);
        Assert.Equal(((Guid?)held.Vehicle, Plate, "TX", Vin), (line.VehicleId, line.PlateNumber, line.PlateStateCode, line.Snapshot!.Vin));
        var now = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles);
        Assert.Equal((plate, Plate, "Broken lamp"), (now.PlateId, now.PlateNumber, now.Damage));

        // One that did not come withheld is emptied when it is sent empty.
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { NoPlateSeen = true }));
        Assert.Null(Assert.Single((await VehiclesAsync(held.Incident)).Vehicles).PlateId);
    }

    private async Task<Guid> VehicleWithAsync(string? plate, string? vin, Guid? notTheSameAs = null) => (await Send(new CreateVehicleCommand(new VehicleDetailsInput
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known, Vin = vin, ModelYear = 2015, MakeCode = "FORD", Model = "Focus",
        PrimaryColorCode = "BLU", VehicleTypeCode = VehicleTypes.Automobile,
    }, plate is null ? null : new VehiclePlateInput(plate, "TX", false, 2027, false, "PC", null, null, null, null),
        ReviewedMatchVehicleIds: notTheSameAs is { } other ? [other] : null, NotDuplicateReason: notTheSameAs is null ? null : "Another car"))).Id;

    [Fact]
    public async Task Nobody_is_told_of_the_contact_by_the_vehicle_or_its_plate_when_the_victim_is_not_on_it()
    {
        var held = await CaseAsync();
        await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        // The victim's own vehicle, stopped with someone else in it, on their report: it hides the vehicle and nobody.
        var borrowed = await CreateAsync(await EntryAsync(persons: Named(held.Other, FieldContactPersonRole.Driver) with { VehicleNumber = 1 }) with
        {
            Vehicles = [new() { PlateNumber = "abc 1234", PlateStateCode = "OK" }],
        });
        await LinkAsync(borrowed.Id, InvolvementOwnerTypes.Incident, held.Incident);

        AsReader();
        var view = await ViewAsync(borrowed.Id);
        Assert.Equal((true, null, false), (view.Vehicles[0].VehicleWithheld, view.Vehicles[0].PlateNumber, view.Persons[0].NameWithheld));
        // Nor is its line left out by someone who was not told what it holds, though nobody is hidden in it.
        var left = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(borrowed.Id, SentBack(view) with
        {
            Vehicles = [], Persons = [SentBack(view).Persons[0] with { VehicleNumber = null }],
        }))).Errors);
        Assert.Equal(("Details.Vehicles", FieldContactPseudonyms.LineHeldMessage), (left.PropertyName, left.ErrorMessage));
        async Task<List<Guid>> FoundAsync(SearchFieldContactsQuery query) => (await Send(query)).Items.Select(i => i.Id).ToList();
        Assert.Empty(await FoundAsync(new(PlatePattern: Plate)));
        Assert.Empty(await FoundAsync(new(VehicleId: held.Vehicle)));
        Assert.Empty(await FoundAsync(new(NameId: held.Other, PlatePattern: Plate)));
        Assert.Equal(0, (await Send(new GetFieldContactsForVehicleQuery(held.Vehicle)))!.TotalCount);
        // Who was in it is shown, so they find it.
        Assert.Contains(borrowed.Id, await FoundAsync(new(NameId: held.Other)));

        AsHolder();
        Assert.Contains(borrowed.Id, await FoundAsync(new(PlatePattern: Plate)));
        Assert.True(Recorded(nameof(SearchFieldContactsQuery), held.Pseudonym));
    }

    // ---- What ties a vehicle to a victim ----

    public static TheoryData<string> Ties => ["link", "removed link", "driver", "owner", "contact", "property owner", "duplicate name", "merged name",
        "citation plate", "citation link", "role", "role on a linked arrest", "role on another report with a pseudonym", "role on an arrest of another report",
        "role on another report of theirs", "role on a report whose NIBRS victim they are", "same vin"];

    [Theory]
    [MemberData(nameof(Ties))]
    public async Task A_vehicle_on_the_report_is_withheld_whichever_record_ties_it_to_the_victim(string tie)
    {
        var held = await CaseAsync();
        var elsewhere = await CreateIncidentAsync();
        var onReport = held.Vehicle;
        switch (tie)
        {
            case "link":
                await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
                break;
            case "removed link":
                var link = await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.KnownUser, VehiclePersonBases.OwnerStatement));
                await Send(new RemoveVehiclePersonLinkCommand(held.Vehicle, link));
                break;
            case "driver":
                await OnReportAsync(elsewhere, held.Vehicle, new ReportVehicleFactsInput { DriverNameId = held.Victim });
                break;
            case "owner":
                await OnReportAsync(elsewhere, held.Vehicle, new ReportVehicleFactsInput { OwnerNameId = held.Victim });
                break;
            case "contact":
                await CreateAsync(await EntryAsync(persons: Named(held.Victim) with { VehicleNumber = 1 }) with { Vehicles = [new() { VehicleId = held.Vehicle }] });
                break;
            case "property owner":
                await PropertyAsync(elsewhere, held.Vehicle, held.Victim);
                break;
            case "duplicate name":
                var duplicate = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
                await Send(new LinkVehiclePersonCommand(held.Vehicle, duplicate, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
                break;
            case "merged name":
                // Its own name, so that what ties it is the merge and not a duplicate's name.
                var merged = await CreateNameAsync("Formername", "Alma");
                await Send(new LinkVehiclePersonCommand(held.Vehicle, merged, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
                await using (var db = CreateDb())
                    await db.Names.Where(n => n.Id == merged).ExecuteUpdateAsync(s => s.SetProperty(n => n.MergedIntoNameId, held.Victim));
                break;
            case "citation plate" or "citation link":
                await using (var db = CreateDb())
                {
                    var issued = TestAgencyTime.Now.Date.AddDays(-3);
                    var citation = new Citation(JurisdictionId, AgencyA, "Speeding", issued, "CT-26-VV1");
                    citation.UpdateDetails("Speeding", issued, null, "CT-26-VV1", held.Victim, new UserModificationContext(UserA));
                    db.Citations.Add(citation);
                    if (tie == "citation plate")
                        db.CitationVehicles.Add(new CitationVehicle(JurisdictionId, AgencyA, citation.Id, "ABC 1234", null, null, 2003, "HOND", "4D", "SIL", false, false));
                    else
                        db.CitationVehicleLinks.Add(CitationVehicleLink.ByUser(
                            JurisdictionId, AgencyA, citation.Id, new CitationVehicleValues(null, null, "HOND", 2003), held.Vehicle, UserA));
                    await db.SaveChangesAsync();
                }
                break;
            case "role":
                await OnReportAsync(held.Incident, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle);
                break;
            case "role on a linked arrest":
                var arrest = await ArrestAsync(held.Other);
                await Send(new LinkArrestToIncidentCommand(arrest, held.Incident));
                await OnReportAsync(arrest, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle, type: InvolvementOwnerTypes.Arrest);
                break;
            case "role on another report with a pseudonym":
                // Their pseudonym there is another record of its own; this report says nothing of whose the vehicle is.
                var (another, _) = await ReportOfVictimAsync(SecondSupervisor, held.Victim);
                await OnReportAsync(another, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle);
                break;
            case "role on an arrest of another report":
                var (arrested, _) = await ReportOfVictimAsync(SecondSupervisor, held.Victim);
                var onIt = await ArrestAsync(held.Other);
                await Send(new LinkArrestToIncidentCommand(onIt, arrested));
                await OnReportAsync(onIt, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle, type: InvolvementOwnerTypes.Arrest);
                break;
            case "role on another report of theirs":
                // A report that shows them by name, as its victim.
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, elsewhere, held.Victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
                await OnReportAsync(elsewhere, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle);
                break;
            case "role on a report whose NIBRS victim they are":
                // A report that has them as its complainant, and as the victim in its NIBRS section only.
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, elsewhere, held.Victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "ReportingParty")));
                await Send(new SaveIncidentOffenseCommand(elsewhere, null, "240", new IncidentOffenseDetails { AttemptedCompleted = "C", LocationType = "18", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"] }));
                await Send(new SaveIncidentVictimCommand(elsewhere, null, new IncidentVictimDetails { VictimType = "I", NameId = held.Victim, OffenseCodes = ["240"], Age = "36", Sex = "F", Race = "W" }));
                await OnReportAsync(elsewhere, held.Vehicle, role: VehicleInvolvementRoles.VictimVehicle);
                break;
            case "same vin":
                // Another record of the same vehicle, which the VIN tells.
                await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
                await using (var db = CreateDb())
                {
                    var copy = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails
                    {
                        VinState = VehicleVinStates.Known, Vin = Vin, ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
                    });
                    db.Vehicles.Add(copy);
                    await db.SaveChangesAsync();
                    onReport = copy.Id;
                }
                break;
        }
        ActAs(UserA, AgencyA);
        AsHolder();
        var ordinary = await VehicleWithAsync("QRS4567", null);
        // Somebody else's: listed as a victim's on a report the protected one is only a witness on.
        var witnessed = await CreateIncidentAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, witnessed, held.Victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await OnReportAsync(witnessed, ordinary, role: VehicleInvolvementRoles.VictimVehicle);
        await OnReportAsync(held.Incident, onReport);
        await OnReportAsync(held.Incident, ordinary);

        AsReader();
        var vehicles = (await VehiclesAsync(held.Incident)).Vehicles;
        Assert.Equal(tie == "role" ? 2 : 1, vehicles.Count(v => v.VehicleWithheld));
        var theirs = vehicles.First(v => v.VehicleWithheld);
        Assert.Equal((null, 0L, null, null, null, VehicleVinStates.Unknown), (theirs.VehicleId, theirs.VehicleRecordNumber, theirs.Vin, theirs.PlateId, theirs.PlateNumber, theirs.VinState));
        Assert.Equal((2003, "Accord"), (theirs.ModelYear!.Value, theirs.Model));
        Assert.Equal(((Guid?)ordinary, "QRS4567"), vehicles.Where(v => !v.VehicleWithheld).Select(v => (v.VehicleId, v.PlateNumber)).Single());
        NamesNoVehicle(theirs, onReport);

        AsHolder();
        Assert.Contains(onReport, (await VehiclesAsync(held.Incident)).Vehicles.Select(v => v.VehicleId!.Value));
        Assert.True(Recorded(nameof(GetReportVehiclesQuery), held.Pseudonym));
    }

    [Theory]
    [InlineData("None")]
    [InlineData("NO PLATE")]
    [InlineData("X1")]
    public async Task What_is_typed_where_there_was_no_plate_ties_no_other_vehicle_to_the_victim(string plate)
    {
        var held = await CaseAsync();
        await CreateAsync(await EntryAsync(persons: Named(held.Victim) with { VehicleNumber = 1 }) with { Vehicles = [new() { PlateNumber = plate }] });
        var seen = await CreateAsync(await EntryAsync(persons: Named(held.Other) with { VehicleNumber = 1 }) with
        {
            Narrative = $"Plate: {plate}", Vehicles = [new() { PlateNumber = plate, Description = "Blue van" }],
        });
        await LinkAsync(seen.Id, InvolvementOwnerTypes.Incident, held.Incident);

        AsReader();
        var view = await ViewAsync(seen.Id);
        Assert.Equal((false, $"Plate: {plate}"), (view.Vehicles[0].VehicleWithheld, view.Narrative));
        Assert.NotNull(view.Vehicles[0].PlateNumber);
    }

    [Fact]
    public async Task A_placeholder_in_two_vehicle_records_does_not_make_the_one_the_other()
    {
        var held = await CaseAsync();
        var theirs = await VehicleWithAsync("TEMP", null);
        await Send(new LinkVehiclePersonCommand(theirs, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        await OnReportAsync(held.Incident, theirs);
        var suspects = await VehicleWithAsync("TEMP", null, notTheSameAs: theirs);
        await OnReportAsync(held.Incident, suspects);

        AsReader();
        var vehicles = (await VehiclesAsync(held.Incident)).Vehicles;
        Assert.Equal([((Guid?)null, null), (suspects, "TEMP")], vehicles.OrderBy(v => v.VehicleNumber).Select(v => (v.VehicleId, v.PlateNumber)));
    }

    [Theory]
    [InlineData("2003", "Call 972-555-2003 about a 2003 Honda", "Call 972-555-2003 about a 2003 Honda")]
    [InlineData("TX 1234567", "Engraved TX1234567 on the door", "Engraved [Withheld] on the door")]
    [InlineData("AB12", "Engraved AB-12 on the door", "Engraved [Withheld] on the door")]
    public async Task An_owner_applied_number_is_withheld_from_text_unless_it_could_be_any_other_number(string number, string written, string shown)
    {
        var held = await CaseAsync();
        await using (var db = CreateDb())
            await db.Vehicles.Where(v => v.Id == held.Vehicle).ExecuteUpdateAsync(s => s.SetProperty(v => v.OwnerAppliedNumber, PropertyNumbers.Normalize(number)));
        await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        await OnReportAsync(held.Incident, held.Vehicle, new ReportVehicleFactsInput { Remarks = written });

        AsReader();
        Assert.Equal((true, shown), (await VehiclesAsync(held.Incident)).Vehicles.Select(v => (v.VehicleWithheld, v.Remarks)).Single());
    }

    [Fact]
    public async Task A_vehicle_listed_as_the_victims_stays_so_for_whoever_is_not_shown_it()
    {
        var held = await CaseAsync();
        var entry = await OnReportAsync(held.Incident, held.Vehicle, new ReportVehicleFactsInput { Remarks = $"Parked: {Plate}" }, VehicleInvolvementRoles.VictimVehicle);
        var suspects = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        var same = await RoleAsync(PicklistTypes.VehicleInvolvementRole, VehicleInvolvementRoles.VictimVehicle);
        UpdateInvolvementCommand Move(Guid role, DateTime? on = null) => new(MasterIndexTypes.Vehicle, entry, role, on);

        AsReader();
        foreach (var taken in new IBaseRequest[] { Move(suspects), new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry) })
            Assert.Equal(PseudonymScreens.VehicleRoleHeldCode, (await Assert.ThrowsAsync<DomainException>(() =>
                taken is UpdateInvolvementCommand move ? Send(move) : Send((UnlinkInvolvementCommand)taken))).Code);
        await Send(Move(same, TestAgencyTime.Now.Date));
        Assert.Equal((true, $"Parked: {PseudonymText.Withheld}"), (await VehiclesAsync(held.Incident)).Vehicles.Select(v => (v.VehicleWithheld, v.Remarks)).Single());

        // Entered in the wrong role: whoever may see the name puts it right, and it is anybody's again.
        AsHolder();
        await Send(Move(suspects));
        AsReader();
        Assert.Equal((false, Plate), (await VehiclesAsync(held.Incident)).Vehicles.Select(v => (v.VehicleWithheld, v.PlateNumber)).Single());
    }

    [Fact]
    public async Task A_vehicle_no_record_ties_to_the_victim_is_shown_on_their_report()
    {
        var held = await CaseAsync();
        await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Other, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        await OnReportAsync(held.Incident, held.Vehicle);
        AsReader();
        var shown = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles);
        Assert.Equal((false, (Guid?)held.Vehicle, Plate, Vin), (shown.VehicleWithheld, shown.VehicleId, shown.PlateNumber, shown.Vin));
    }

    // ---- The report ----

    private async Task<(Guid Item, Guid Entry)> PropertyAsync(Guid incident, Guid vehicle, Guid? owner = null)
    {
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03", IsIdentifiable = true, VehicleId = vehicle, SerialNumberState = PropertySerialStates.Unknown,
        }))).Id;
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null, new ReportPropertyFactsInput { Value = 9000, OwnerNameId = owner }));
        return (item, entry);
    }

    [Fact]
    public async Task An_edit_of_a_withheld_vehicle_keeps_its_plate_and_refuses_any_plate_sent()
    {
        var held = await CaseAsync();
        await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        var entry = await OnReportAsync(held.Incident, held.Vehicle);
        var plate = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles).PlateId!.Value;

        AsReader();
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { Damage = "Broken lamp" }));
        foreach (var sent in new[] { plate, Guid.NewGuid() })
        {
            var error = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() =>
                Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { PlateId = sent })))).Errors);
            Assert.Equal(("Facts.PlateId", PseudonymScreens.VehicleWithheldMessage), (error.PropertyName, error.ErrorMessage));
        }

        // Nor by putting the vehicle on the report again in another role, which would change the plate of every role.
        var again = new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, held.Incident, held.Vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "VictimVehicle"), null, new ReportVehicleFactsInput { NoPlateSeen = true });
        var refused = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => Send(again))).Errors);
        Assert.Equal(("Facts.PlateId", PseudonymScreens.VehicleWithheldMessage), (refused.PropertyName, refused.ErrorMessage));

        AsHolder();
        var now = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles);
        Assert.Equal(((Guid?)plate, Plate, "Broken lamp"), (now.PlateId, now.PlateNumber, now.Damage));
    }

    [Fact]
    public async Task The_vehicle_listed_as_property_is_not_identified_either()
    {
        var held = await CaseAsync();
        var (item, entry) = await PropertyAsync(held.Incident, held.Vehicle, held.Victim);
        var (_, plain) = await PropertyAsync(held.Incident, await VehicleWithAsync("QRS4567", "1FADP3F23FL201234"));

        AsReader();
        var rows = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, held.Incident)))!;
        var theirs = rows.Single(r => r.InvolvementId == entry);
        Assert.Equal((true, null, 0L, null, PropertySerialStates.Unknown, "HOND", "Accord"),
            (theirs.ItemWithheld, theirs.PropertyItemId, theirs.ItemRecordNumber, theirs.SerialNumberAsMarked, theirs.SerialNumberState, theirs.Make, theirs.Model));
        Assert.Equal((false, "1FADP3F23FL201234"), rows.Where(r => r.InvolvementId == plain).Select(r => (r.ItemWithheld, r.SerialNumberAsMarked)).Single());
        var vehicles = await VehiclesAsync(held.Incident);
        Assert.Equal((true, null, null), vehicles.PropertyVehicles!.Where(v => v.InvolvementId == entry).Select(v => (v.VehicleWithheld, v.VehicleId, v.PropertyItemId)).Single());
        Assert.False(vehicles.PropertyVehicles!.Single(v => v.InvolvementId == plain).VehicleWithheld);
        foreach (var said in new object[] { rows, vehicles })
        {
            NamesNoVehicle(said, held.Vehicle);
            Assert.DoesNotContain(item.ToString(), Said(said), StringComparison.OrdinalIgnoreCase);
        }

        AsHolder();
        Assert.Equal((Guid?)item, (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, held.Incident)))!.Single(r => r.InvolvementId == entry).PropertyItemId);
        Assert.True(Recorded(nameof(GetReportPropertyQuery), held.Pseudonym));
    }

    [Fact]
    public async Task A_recovery_of_the_withheld_vehicle_is_put_on_the_item_the_report_already_lists()
    {
        var held = await CaseAsync();
        var (item, _) = await PropertyAsync(held.Incident, held.Vehicle, held.Victim);
        var ordinary = await VehicleWithAsync("QRS4567", "1FADP3F23FL201234");
        var (plain, _) = await PropertyAsync(held.Incident, ordinary);
        var recovered = await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossRecovered);

        // The caller is not told that the vehicle is listed, so the form makes an item for it, as for one that is not.
        async Task<Guid> RecoverAsync(Guid vehicle)
        {
            var made = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = "03", IsIdentifiable = false, VehicleId = vehicle, SerialNumberState = PropertySerialStates.Unknown,
            }))).Id;
            var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, held.Incident, made, recovered, TestAgencyTime.Now.Date,
                new ReportPropertyFactsInput { Value = 7000 }));
            await using var db = CreateDb();
            var used = await db.PropertyInvolvements.Where(x => x.Id == entry).Select(x => x.PropertyItemId).SingleAsync();
            Assert.Contains(used, new[] { made, item, plain });
            return used;
        }
        AsReader();
        Assert.Equal(item, await RecoverAsync(held.Vehicle));
        // A vehicle they are shown is as the form chose, which had the item to use again.
        Assert.NotEqual(plain, await RecoverAsync(ordinary));
        var rows = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, held.Incident)))!.Where(r => r.ItemWithheld).ToList();
        Assert.Equal([NibrsCodes.LossRecovered, NibrsCodes.LossStolen], rows.Select(r => r.RoleValue).Order());
        Assert.Single(rows.Select(r => r.ItemNumber).Distinct());

        // Nor is a holder's choice changed: they see the item.
        AsHolder();
        await using (var db = CreateDb())
            await db.PropertyInvolvements.Where(x => x.PropertyItemId == item && x.RoleId == recovered).ExecuteDeleteAsync();
        Assert.NotEqual(item, await RecoverAsync(held.Vehicle));
    }

    [Fact]
    public async Task A_text_shown_with_the_plate_withheld_is_not_saved_over_it_once_nothing_ties_the_vehicle_to_the_victim()
    {
        var held = await CaseAsync();
        var elsewhere = await CreateIncidentAsync();
        var tie = await OnReportAsync(elsewhere, held.Vehicle, new ReportVehicleFactsInput { DriverNameId = held.Victim });
        var entry = await OnReportAsync(held.Incident, held.Vehicle, new ReportVehicleFactsInput { Remarks = $"Seen {Plate} at the gate" });

        AsReader();
        var shown = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles);
        Assert.Equal($"Seen {PseudonymText.Withheld} at the gate", shown.Remarks);
        AsHolder();
        await Send(new UpdateVehicleInvolvementCommand(tie, new ReportVehicleFactsInput()));

        AsReader();
        UpdateVehicleInvolvementCommand Save(string? remarks) =>
            new(entry, new ReportVehicleFactsInput { PlateWithheld = true, Remarks = remarks }, shown.IncidentVersion);
        foreach (var sent in new[] { shown.Remarks, $"{shown.Remarks}, twice" })
        {
            var error = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => Send(Save(sent)))).Errors);
            Assert.Equal(("Facts.Remarks", PseudonymScreens.TextOutdatedMessage), (error.PropertyName, error.ErrorMessage));
        }
        var now = Assert.Single((await VehiclesAsync(held.Incident)).Vehicles);
        Assert.Equal((false, Plate, $"Seen {Plate} at the gate"), (now.VehicleWithheld, now.PlateNumber, now.Remarks));

        // Loaded again, it is theirs to change.
        await Send(Save($"Seen {Plate} by the gate"));
        Assert.Equal($"Seen {Plate} by the gate", Assert.Single((await VehiclesAsync(held.Incident)).Vehicles).Remarks);
    }

    // ---- From the vehicle's side ----

    [Fact]
    public async Task The_vehicles_own_page_and_its_items_say_nothing_of_the_report_that_hides_it()
    {
        var held = await CaseAsync();
        var elsewhere = await CreateIncidentAsync();
        await Send(new LinkVehiclePersonCommand(held.Vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement,
            SourceOwnerType: InvolvementOwnerTypes.Incident, SourceOwnerId: held.Incident));
        await OnReportAsync(held.Incident, held.Vehicle);
        await OnReportAsync(elsewhere, held.Vehicle);
        var (item, _) = await PropertyAsync(held.Incident, held.Vehicle, held.Victim);

        AsReader();
        var reports = (await Send(new GetVehicleReportsQuery(held.Vehicle)))!;
        Assert.Equal([elsewhere], reports.Involvements!.Select(i => i.OwnerId));
        Assert.Empty(reports.PropertyInvolvements!);
        Assert.Empty(reports.WithheldReportTypes);
        var page = (await Send(new GetVehicleByIdQuery(held.Vehicle)))!;
        // The vehicle's page still says whose it is, but not which report said so.
        Assert.Equal((held.Victim, null, null), page.PersonLinks!.Select(l => (l.NameId, l.SourceOwnerType, l.SourceOwnerId)).Single());
        var onItem = (await Send(new GetPropertyItemReportsQuery(item)))!;
        Assert.Empty(onItem.Involvements!);
        foreach (var said in new object[] { reports, page, onItem })
            Assert.DoesNotContain(held.Incident.ToString(), Said(said), StringComparison.OrdinalIgnoreCase);

        // Whoever may see the name is told of it, and the vehicle's row in the trail does not tie the two.
        AsHolder();
        Assert.Contains(held.Incident, (await Send(new GetVehicleReportsQuery(held.Vehicle)))!.Involvements!.Select(i => i.OwnerId));
        Assert.Contains(held.Incident, (await Send(new GetVehicleByIdQuery(held.Vehicle)))!.PersonLinks!.Select(l => l.SourceOwnerId!.Value));
        Assert.Contains(held.Incident, (await Send(new GetPropertyItemReportsQuery(item)))!.Involvements!.Select(i => i.OwnerId));
        foreach (var request in new[] { nameof(GetVehicleReportsQuery), nameof(GetVehicleByIdQuery), nameof(GetPropertyItemReportsQuery) })
            Assert.False(Recorded(request, held.Pseudonym));
    }

    [Fact]
    public async Task What_the_vehicles_page_was_recorded_from_names_the_report_that_hides_it_to_holders_only()
    {
        var held = await CaseAsync();
        const string source = InvolvementOwnerTypes.Incident;
        var vehicle = (await Send(new CreateVehicleCommand(
            new VehicleDetailsInput { VinState = VehicleVinStates.Unknown, ModelYear = 2015, MakeCode = "FORD", Model = "Focus", PrimaryColorCode = "BLU" },
            new VehiclePlateInput("QRS4567", "TX", false, 2027, false, "PC", null, null, source, held.Incident),
            CreatedFromOwnerType: source, CreatedFromOwnerId: held.Incident))).Id;
        Guid towed;
        await using (var db = CreateDb())
        {
            var status = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.VehicleStatus, VehicleStatusValues.Towed, "Towed", 1, isSystemDefault: true);
            db.PicklistItems.Add(status);
            await db.SaveChangesAsync();
            towed = status.Id;
        }
        await Send(new RecordVehicleStatusCommand(vehicle, towed, TestAgencyTime.Now.Date.AddDays(-1), source, held.Incident));
        async Task<(Guid? Created, Guid? Plate, Guid? Status)> SourcesAsync()
        {
            var page = (await Send(new GetVehicleByIdQuery(vehicle)))!;
            var history = (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!;
            return (page.CreatedFromOwnerId, Assert.Single(page.Plates).SourceOwnerId, Assert.Single(history.Entries).SourceOwnerId);
        }

        // Until something ties the vehicle to the victim, the reader is told, as of any report they may read.
        AsReader();
        Assert.Equal((held.Incident, held.Incident, held.Incident), await SourcesAsync());
        AsHolder();
        await Send(new LinkVehiclePersonCommand(vehicle, held.Victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        Assert.Equal((held.Incident, held.Incident, held.Incident), await SourcesAsync());
        AsReader();
        Assert.Equal((null, null, null), await SourcesAsync());
    }

    [Fact]
    public async Task Property_found_by_its_owner_says_nothing_of_a_report_that_shows_the_owner_by_a_pseudonym()
    {
        var held = await CaseAsync();
        var (vehicles, _) = await PropertyAsync(held.Incident, held.Vehicle, held.Victim);
        var elsewhere = await CreateIncidentAsync();
        async Task<Guid> BicycleAsync(Guid incident, Guid owner)
        {
            var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = "04", IsIdentifiable = false, SerialNumberState = PropertySerialStates.Unknown, Description = "Red bicycle",
            }))).Id;
            await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
                await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null, new ReportPropertyFactsInput { Value = 200, OwnerNameId = owner }));
            return item;
        }
        var protectedBicycle = await BicycleAsync(held.Incident, held.Victim);
        var otherBicycle = await BicycleAsync(elsewhere, held.Victim);
        var others = await BicycleAsync(held.Incident, held.Other);
        async Task<List<Guid>> OwnedByAsync(Guid owner)
        {
            var page = await Send(new GetPropertyItemsPageQuery(OwnerNameId: owner));
            Assert.Equal(page.Items.Count, page.TotalCount);
            return page.Items.Select(i => i.Id).Order().ToList();
        }

        AsReader();
        Assert.Equal([otherBicycle], await OwnedByAsync(held.Victim));
        Assert.Equal([others], await OwnedByAsync(held.Other));
        AsHolder();
        Assert.Equal(new[] { vehicles, protectedBicycle, otherBicycle }.Order(), await OwnedByAsync(held.Victim));
    }

    // ---- Prints ----

    [Fact]
    public async Task A_printed_report_gives_the_vehicles_numbers_to_nobody()
    {
        var held = await CaseAsync();
        await OnReportAsync(held.Incident, held.Vehicle, new ReportVehicleFactsInput { OwnerNameId = held.Victim });
        await PropertyAsync(held.Incident, held.Vehicle, held.Victim);
        foreach (var act in new[] { AsReader, (Action)AsHolder })
        {
            act();
            ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.RecordsPrint });
            var print = await Send(new PrintIncidentReportCommand(held.Incident));
            var words = JsonSerializer.Serialize(print.Sections.SelectMany(s => s.Blocks).Select(b => (object)b));
            Assert.Contains("Accord", words);
            Assert.Contains(PseudonymSubstitution.WithheldCell, words);
            foreach (var told in new[] { Plate, Vin, "Pseudovictim" })
                Assert.DoesNotContain(told, words, StringComparison.OrdinalIgnoreCase);
        }
    }
}
