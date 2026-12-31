using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportVehicle;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Vehicles on reports (roadmap 1.9, PR 4) through the real pipeline: the plate seen kept by the report, vehicle numbers,
/// what the report says and its driver and owner as name links, the report status rules and the review freeze, Stolen and
/// Recovered left to property (D24), the vehicle read, agency isolation, the guards on the shared vehicle, the read model
/// and rebuild, and nothing typed in an event or audit row.
/// </summary>
public sealed class VehicleOnReportsFlowTests : MasterIndexHarness
{
    private static VehicleDetailsInput Accord(string? vin = "1HGCM82633A004352") => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = 2003,
        MakeCode = "HOND",
        Model = "Accord",
        StyleCode = "4D",
        PrimaryColorCode = "SIL",
        VehicleTypeCode = VehicleTypes.Automobile
    };

    private static VehiclePlateInput Plate(string number = "ABC1234") =>
        new(number, "TX", false, 2027, false, "PC", null, null, null, null);

    /// <summary>Today in the test agency's zone (the default zone: no zone is configured).</summary>
    private static DateTime LocalToday => IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null));

    private Task<Guid> Role(string value) => RoleAsync(PicklistTypes.VehicleInvolvementRole, value);

    private async Task<Guid> VehicleAsync(string? vin = "1HGCM82633A004352", string? plate = "ABC1234") =>
        (await Send(new CreateVehicleCommand(Accord(vin), plate is null ? null : Plate(plate)))).Id;

    private async Task<Guid> LinkAsync(Guid incident, Guid vehicle, string role = "SuspectVehicle", ReportVehicleFactsInput? facts = null,
        DateTime? on = null) =>
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incident, vehicle, await Role(role), on, facts));

    private async Task<ReportVehicleDto> OnlyVehicleAsync(Guid incident) =>
        Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles);

    private async Task SetIncidentAsync(Guid incidentId, RecordStatus? status = null, string? reviewStatus = null)
    {
        await using var db = CreateDb();
        if (status is { } s)
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, s));
        if (reviewStatus is not null)
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, reviewStatus));
    }

    private async Task<Guid> CurrentPlateIdAsync(Guid vehicleId)
    {
        await using var db = CreateDb();
        return await db.VehiclePlates.Where(p => p.VehicleId == vehicleId && p.ToDate == null && p.RemovedAtUtc == null)
            .Select(p => p.Id).SingleAsync();
    }

    [Fact]
    public async Task AVehicleOnAnIncident_KeepsThePlateSeen_AfterTheVehiclesPlateChanges()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var first = await CurrentPlateIdAsync(vehicle);

        // No plate named: the one current plate is taken as the plate seen.
        await LinkAsync(incident, vehicle);
        var onReport = await OnlyVehicleAsync(incident);
        Assert.Equal(first, onReport.PlateId);
        Assert.Equal("ABC1234", onReport.PlateNumber);
        Assert.Equal(1, onReport.VehicleNumber);
        Assert.Contains("HONDA", onReport.MakeLabel);

        await Send(new EndVehiclePlateCommand(vehicle, first, LocalToday));
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));
        await Send(new RefreshReportVehicleCommand(onReport.InvolvementId));

        Assert.Equal("ABC1234", (await OnlyVehicleAsync(incident)).PlateNumber);
        // The facts may name the new plate as the one seen.
        var second = await CurrentPlateIdAsync(vehicle);
        await Send(new UpdateVehicleInvolvementCommand(onReport.InvolvementId, new ReportVehicleFactsInput { PlateId = second }));
        Assert.Equal("XYZ9876", (await OnlyVehicleAsync(incident)).PlateNumber);
    }

    [Fact]
    public async Task NoPlateSeen_IsKept_AndAPlateOfAnotherVehicleIsRefused()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var other = await VehicleAsync(vin: null, plate: "QQQ1111");

        await LinkAsync(incident, vehicle, facts: new ReportVehicleFactsInput { NoPlateSeen = true });
        var onReport = await OnlyVehicleAsync(incident);
        Assert.Null(onReport.PlateId);

        await Assert.ThrowsAsync<DomainException>(async () => await Send(new UpdateVehicleInvolvementCommand(onReport.InvolvementId,
            new ReportVehicleFactsInput { PlateId = await CurrentPlateIdAsync(other) })));
    }

    [Fact]
    public async Task VehicleNumbers_AreOnePerVehicle_KeptThroughRolesAndUnlinks_AndNeverShared()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var first = await VehicleAsync();
        var second = await VehicleAsync(vin: null, plate: "DEF5678");

        var suspect = await LinkAsync(incident, first);
        await LinkAsync(incident, second, "VictimVehicle");
        var towed = await LinkAsync(incident, first, "Towed");
        // The same vehicle in the same role again is the existing entry.
        Assert.Equal(suspect, await LinkAsync(incident, first));

        var vehicles = (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles;
        Assert.Equal([1, 1, 2], vehicles.Select(v => v.VehicleNumber).ToList());

        // A role move keeps the number and the facts.
        await Send(new UpdateVehicleInvolvementCommand(suspect, new ReportVehicleFactsInput { Damage = "Rear bumper" }));
        var moved = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Vehicle, suspect, await Role("CrashInvolved"), null));
        var afterMove = (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles.Single(v => v.InvolvementId == moved);
        Assert.Equal(1, afterMove.VehicleNumber);
        Assert.Equal("Rear bumper", afterMove.Damage);

        // Unlinked and linked again: still Vehicle 1.
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, moved));
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, towed));
        await LinkAsync(incident, first);
        Assert.Equal(1, (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles
            .Single(v => v.VehicleId == first).VehicleNumber);
    }

    [Fact]
    public async Task StolenAndRecovered_AreNotVehicleRoles_ButPropertyNamingTheVehicle()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        await Role("SuspectVehicle"); // seeds the defaults

        await using (var db = CreateDb())
        {
            Assert.DoesNotContain(await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.VehicleInvolvementRole)
                .Select(p => p.Value).ToListAsync(), VehicleInvolvementRoles.IsPropertyLoss);
            // An agency that still holds a Stolen role, from before D24 or added by hand, is refused it.
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.VehicleInvolvementRole, "Stolen", "Stolen", 9));
            await db.SaveChangesAsync();
        }
        var refused = await Assert.ThrowsAsync<DomainException>(() => LinkAsync(incident, vehicle, "Stolen"));
        Assert.Equal("report.vehicle.role", refused.Code);
        var suspect = await LinkAsync(incident, vehicle);
        await Assert.ThrowsAsync<DomainException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Vehicle, suspect, await Role("Stolen"), null)));

        // The theft is a property entry of an item naming the vehicle, listed beside the vehicles with the property read.
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Unknown, VehicleId = vehicle
        }))).Id;
        var theft = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null));
        var onReport = (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!;
        var property = Assert.Single(onReport.PropertyVehicles!);
        Assert.Equal(theft, property.InvolvementId);
        Assert.Equal(vehicle, property.VehicleId);
        Assert.Equal("7", property.NibrsLossType);
        var reports = (await Send(new GetVehicleReportsQuery(vehicle)))!;
        Assert.Equal(suspect, Assert.Single(reports.Involvements).Id);
        Assert.Equal(theft, Assert.Single(reports.PropertyInvolvements!).Id);

        // Without the property read, the property entries are withheld, not shown as none.
        ActWith(Permissions.All.Where(p => p != Permissions.PropertyRead).ToHashSet());
        Assert.Null((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.PropertyVehicles);
        Assert.Null((await Send(new GetVehicleReportsQuery(vehicle)))!.PropertyInvolvements);
    }

    [Fact]
    public void ACitation_TakesNoVehicleInvolvement()
    {
        var validator = new LinkVehicleInvolvementCommandValidator();
        var onCitation = validator.Validate(new LinkVehicleInvolvementCommand(
            InvolvementOwnerTypes.Citation, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null));
        Assert.Contains(onCitation.Errors, e => e.PropertyName == nameof(LinkVehicleInvolvementCommand.OwnerType));
        Assert.True(validator.Validate(new LinkVehicleInvolvementCommand(
            InvolvementOwnerTypes.Arrest, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null)).IsValid);
    }

    [Fact]
    public async Task ADriverAndOwner_AreNamesInTheJurisdiction_AndAMergedAwayOneIsRefusedWithTheRecordToChoose()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(incident, vehicle,
            facts: new ReportVehicleFactsInput { DriverNameId = Guid.NewGuid() }));
        var merged = await Assert.ThrowsAsync<DomainException>(() => LinkAsync(incident, vehicle,
            facts: new ReportVehicleFactsInput { OwnerNameId = retired }));
        Assert.Contains(merge.SurvivorRecordNumber.ToString(), merged.Message);
    }

    [Fact]
    public async Task AMerge_MovesTheDriverAndOwner_AnUnmergeMovesThemBack_AndARelinkMovesOne()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Reyes", "Ana");
        var retired = await CreateNameAsync("Reyes", "Anna");
        var other = await CreateNameAsync("Okafor", "Chidi");
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle, facts: new ReportVehicleFactsInput { DriverNameId = retired, OwnerNameId = retired });
        Assert.Equal(2, (await Send(new GetNameLinksQuery(retired)))
            .Count(l => l.RecordType is NameLinkRecordTypes.VehicleDriver or NameLinkRecordTypes.VehicleOwner));

        // Another agency's report naming the same driver moves too: a merge follows every link.
        ActAs(UserB, AgencyB);
        var incidentOfB = await CreateIncidentAsync();
        var entryOfB = await LinkAsync(incidentOfB, vehicle, facts: new ReportVehicleFactsInput { DriverNameId = retired });

        ActAs(UserA, AgencyA);
        var merge = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: licence matches"));
        await using (var db = CreateDb())
        {
            var moved = await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(v => v.Id == entry);
            Assert.Equal((survivor, survivor), (moved.DriverNameId!.Value, moved.OwnerNameId!.Value));
            Assert.Equal(survivor, (await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(v => v.Id == entryOfB)).DriverNameId);
        }
        // Counted only where the reviewer can see it: agency B's driver moves, uncounted.
        Assert.Equal(2, merge.ReportLinksMoved);

        var undone = await Send(new UnmergeNameCommand(merge.MergeId, "Two people after all"));
        Assert.Equal(2, undone.ItemsMovedBack);
        await using (var db = CreateDb())
        {
            var back = await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(v => v.Id == entry);
            Assert.Equal((retired, retired), (back.DriverNameId!.Value, back.OwnerNameId!.Value));
            Assert.Equal(retired, (await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(v => v.Id == entryOfB)).DriverNameId);
        }

        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.VehicleDriver, entry, retired, other, "The driver was the neighbour"));
        Assert.Equal(other, (await OnlyVehicleAsync(incident)).DriverNameId);
        Assert.Equal(retired, (await OnlyVehicleAsync(incident)).OwnerNameId);
        // A reviewer relinks only their own agency's records.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.VehicleDriver, entryOfB, retired, other, "Not ours")));
    }

    [Fact]
    public async Task AClosedIncident_TakesFactsButKeepsItsCopy_AndAnArchivedOrVoidedOneTakesNothing()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle);
        var plate = await CurrentPlateIdAsync(vehicle);

        await SetIncidentAsync(incident, RecordStatus.Closed);
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput { PlateId = plate, Damage = "Scrape" }));
        await LinkAsync(incident, await VehicleAsync(vin: null, plate: "DEF5678"), "VictimVehicle");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RefreshReportVehicleCommand(entry)));
        // Changing the plate seen replaces the copy of the plate, which a closed incident keeps.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateVehicleInvolvementCommand(entry,
            new ReportVehicleFactsInput { NoPlateSeen = false })));

        await SetIncidentAsync(incident, RecordStatus.Archived);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateVehicleInvolvementCommand(entry,
            new ReportVehicleFactsInput { PlateId = plate })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(incident, vehicle, "Towed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Vehicle, entry, await Role("Towed"), null)));

        await SetIncidentAsync(incident, RecordStatus.Voided);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateVehicleInvolvementCommand(entry,
            new ReportVehicleFactsInput { PlateId = plate })));
        Assert.Equal("Scrape", (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles
            .Single(v => v.InvolvementId == entry).Damage);
    }

    [Fact]
    public async Task AReportWaitingForReview_TakesNoVehicleChange()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle);
        await SetIncidentAsync(incident, reviewStatus: ReviewStatuses.Pending);

        static void Pending(DomainException ex) => Assert.Equal("incident.review.pending", ex.Code);
        Pending(await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateVehicleInvolvementCommand(entry,
            new ReportVehicleFactsInput { Damage = "Scrape" }))));
        Pending(await Assert.ThrowsAsync<DomainException>(async () => await LinkAsync(incident,
            await VehicleAsync(vin: null, plate: "DEF5678"), "VictimVehicle")));
        Pending(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry))));
        Assert.Null((await OnlyVehicleAsync(incident)).Damage);
    }

    [Fact]
    public async Task TheDate_IsNeitherInTheFutureNorBeforeTheIncident()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, LocalToday.AddDays(-3)));
        var vehicle = await VehicleAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(incident, vehicle, on: LocalToday.AddDays(2)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(incident, vehicle, on: LocalToday.AddDays(-10)));
        await LinkAsync(incident, vehicle, on: LocalToday.AddDays(-1));
    }

    [Fact]
    public async Task WithoutVehicleRead_TheReportsVehiclesAreNeitherShownNorTouched()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle);
        var towed = await Role("Towed");
        await DeliverOutboxAsync();
        Assert.Contains(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incident)),
            i => i.IndexType == MasterIndexTypes.Vehicle);

        // Every other permission, the report's own included.
        ActWith(Permissions.All.Where(p => p != Permissions.VehicleRead).ToHashSet());
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkVehicleInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, vehicle, towed, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput())));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RefreshReportVehicleCommand(entry)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateInvolvementCommand(MasterIndexTypes.Vehicle, entry, towed, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry)));
        Assert.DoesNotContain(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incident)),
            i => i.IndexType == MasterIndexTypes.Vehicle);
    }

    [Fact]
    public async Task AnotherAgency_SeesTheVehicle_ButNeitherTheReportsVehiclesNorItsEntries()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle, facts: new ReportVehicleFactsInput { Remarks = "Seen leaving" });
        await DeliverOutboxAsync();
        Assert.Single((await Send(new GetVehicleReportsQuery(vehicle)))!.Involvements);

        ActAs(UserB, AgencyB);
        Assert.NotNull(await Send(new GetVehicleByIdQuery(vehicle)));
        Assert.Null(await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)));
        Assert.Empty((await Send(new GetVehicleReportsQuery(vehicle)))!.Involvements);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput())));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(incident, vehicle, "Towed"));
    }

    [Fact]
    public async Task AVehicleNothingIdentifies_BelongsToOneReport_AndIsNotFoundByAnotherAgency()
    {
        ActAs(UserA, AgencyA);
        var first = await CreateIncidentAsync();
        var second = await CreateIncidentAsync();
        var pickup = await VehicleAsync(vin: null, plate: null);

        await LinkAsync(first, pickup);
        await LinkAsync(first, pickup, "Towed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(second, pickup));

        ActAs(UserB, AgencyB);
        var ofB = await CreateIncidentAsync();
        var notFound = await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(ofB, pickup));
        Assert.Equal("Vehicle not found.", notFound.Message);
    }

    [Fact]
    public async Task TheLastIdentifier_StaysWhileTheVehicleIsOnSeveralReportsOrAnotherAgencysReport()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync(vin: null, plate: "ABC1234");
        var plate = await CurrentPlateIdAsync(vehicle);
        var first = await CreateIncidentAsync();
        var second = await CreateIncidentAsync();
        var onSecond = await LinkAsync(second, vehicle, facts: new ReportVehicleFactsInput { NoPlateSeen = true });
        await LinkAsync(first, vehicle, facts: new ReportVehicleFactsInput { NoPlateSeen = true });

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(vehicle, plate)));
        Assert.Equal("vehicle.identity", refused.Code);

        // On one report of its own agency only, it may become that report's alone.
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, onSecond));
        ActAs(UserB, AgencyB);
        var ofB = await CreateIncidentAsync();
        var entryOfB = await LinkAsync(ofB, vehicle, facts: new ReportVehicleFactsInput { NoPlateSeen = true });
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entryOfB));

        ActAs(UserA, AgencyA);
        // Agency B's entry, unlinked or not, is history another agency wrote on the vehicle.
        refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(vehicle, plate)));
        Assert.DoesNotContain("report", refused.Message.Replace("reports", string.Empty), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVehicleOnAReport_OrNamedByProperty_CannotBeDeleted()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        ActAs(UserB, AgencyB);
        var entry = await LinkAsync(await CreateIncidentAsync(), vehicle);

        ActAs(UserA, AgencyA);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicle)));
        Assert.Equal("vehicle.in-use", refused.Code);

        ActAs(UserB, AgencyB);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry));
        await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Unknown, VehicleId = vehicle
        }));

        ActAs(UserA, AgencyA);
        refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicle)));
        Assert.Equal("vehicle.in-use", refused.Code);
    }

    [Fact]
    public async Task Rebuild_RestoresVehicleEntriesForEveryAgency_AndLeavesUnlinkedOnesOut()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle);
        var gone = await LinkAsync(incident, vehicle, "Towed");
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, gone));
        await using (var lost = CreateDb())
            await lost.InvolvementReadModels.IgnoreQueryFilters().ExecuteDeleteAsync();

        await Send(new RebuildReadModelsCommand());

        await using var db = CreateDb();
        var row = await db.InvolvementReadModels.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(entry, row.Id);
        Assert.Equal(MasterIndexTypes.Vehicle, row.IndexType);
        Assert.Equal(vehicle, row.IndexEntryId);
    }

    [Fact]
    public async Task OutboxAndAudit_HoldNoDamageRemarksPlateOrVin()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle, facts: new ReportVehicleFactsInput
        {
            Damage = "Crumpled blue fender", Remarks = "Seen near the bakery"
        });
        await Send(new UpdateVehicleInvolvementCommand(entry, new ReportVehicleFactsInput
        {
            PlateId = await CurrentPlateIdAsync(vehicle), Damage = "Cracked windscreen", Remarks = "Owner phoned twice"
        }));
        await Send(new RefreshReportVehicleCommand(entry));

        await using var db = CreateDb();
        var payloads = await db.OutboxMessages.Where(o => o.AggregateId == entry).Select(o => o.Content).ToListAsync();
        Assert.NotEmpty(payloads);
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == entry).Select(a => a.Payload).ToListAsync();
        Assert.NotEmpty(audit);
        // Every audit row of the test, the requests' own (their criteria) included.
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => new { a.Payload, a.Message }).ToListAsync();
        // The plate and the VIN are nowhere; what was typed is among the old and new values, which take opening the report.
        Assert.All(rows, r => Assert.DoesNotContain("ABC1234", r.Payload + r.Message));
        Assert.All(rows, r => Assert.DoesNotContain("1HGCM82633A004352", r.Payload + r.Message));
        Assert.Contains(audit, a => a.Contains("Crumpled blue fender", StringComparison.Ordinal) && a.Contains("Cracked windscreen", StringComparison.Ordinal));
        payloads.AddRange(rows.Select(r => AuditLogValues.WithoutValues(r.Payload) + " " + r.Message));
        Assert.All(payloads, p =>
        {
            Assert.DoesNotContain("fender", p);
            Assert.DoesNotContain("bakery", p);
            Assert.DoesNotContain("windscreen", p);
            Assert.DoesNotContain("phoned", p);
            Assert.DoesNotContain("ABC1234", p);
            Assert.DoesNotContain("1HGCM82633A004352", p);
        });
    }

    [Fact]
    public async Task ASecondRole_TakesTheReportsCopyAndPlateSeen_SoAClosedIncidentKeepsIt()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var first = await CurrentPlateIdAsync(vehicle);
        await LinkAsync(incident, vehicle);

        // The vehicle changes after the report copied it.
        await Send(new EndVehiclePlateCommand(vehicle, first, LocalToday));
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));
        await SetIncidentAsync(incident, RecordStatus.Closed);

        var towed = await LinkAsync(incident, vehicle, "Towed");
        var entry = (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles.Single(v => v.InvolvementId == towed);
        Assert.Equal(1, entry.VehicleNumber);
        Assert.Equal(first, entry.PlateId);
        Assert.Equal("ABC1234", entry.PlateNumber);

        // Naming the new plate as seen in the new role would replace the closed report's copy of the plate.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await LinkAsync(incident, vehicle, "CrashInvolved",
            new ReportVehicleFactsInput { PlateId = await CurrentPlateIdAsync(vehicle) }));
    }

    [Fact]
    public async Task AnArrest_TakesAVehicle_AndItsReportsListIt()
    {
        ActAs(UserA, AgencyA);
        var person = await CreateNameAsync("Reyes", "Ana");
        var arrestId = Guid.Empty;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, person, DateTime.UtcNow.AddHours(-2), NextIncidentNumber("AR-"), null);
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }
        var vehicle = await VehicleAsync();

        var entry = await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, vehicle, await Role("SuspectVehicle"),
            null, new ReportVehicleFactsInput { DriverNameId = person }));
        var onArrest = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Arrest, arrestId)))!.Vehicles);
        Assert.Equal(person, onArrest.DriverNameId);
        Assert.Equal(InvolvementOwnerTypes.Arrest, Assert.Single((await Send(new GetVehicleReportsQuery(vehicle)))!.Involvements).OwnerType);

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry));
        Assert.Empty((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Arrest, arrestId)))!.Vehicles);
    }

    [Fact]
    public async Task APlateRemovedAsEnteredInError_IsNotChosenAsThePlateSeen()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var wrong = await CurrentPlateIdAsync(vehicle);
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));
        await Send(new RemoveVehiclePlateCommand(vehicle, wrong));

        var refused = await Assert.ThrowsAsync<DomainException>(() => LinkAsync(incident, vehicle,
            facts: new ReportVehicleFactsInput { PlateId = wrong }));
        Assert.Equal("report.vehicle.plate", refused.Code);
        // Without a plate named, the one current plate (not the removed one) is the plate seen.
        await LinkAsync(incident, vehicle);
        Assert.Equal("XYZ9876", (await OnlyVehicleAsync(incident)).PlateNumber);
    }

    [Fact]
    public async Task WithoutVehicleRead_ANamesDriverAndOwnerLinks_AreLeftOut_AndWithoutPropertyRead_TheReportsPropertyRowsAre()
    {
        ActAs(UserA, AgencyA);
        var driver = await CreateNameAsync("Reyes", "Ana");
        var incident = await CreateIncidentAsync();
        await LinkAsync(incident, await VehicleAsync(), facts: new ReportVehicleFactsInput { DriverNameId = driver, OwnerNameId = driver });
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02XK1234"
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null));
        Assert.Equal(2, (await Send(new GetNameLinksQuery(driver)))
            .Count(l => l.RecordType is NameLinkRecordTypes.VehicleDriver or NameLinkRecordTypes.VehicleOwner));

        ActWith(Permissions.All.Where(p => p != Permissions.VehicleRead).ToHashSet());
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(driver)),
            l => l.RecordType is NameLinkRecordTypes.VehicleDriver or NameLinkRecordTypes.VehicleOwner);
        Assert.Contains(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incident)),
            i => i.IndexType == MasterIndexTypes.Property);

        ActWith(Permissions.All.Where(p => p != Permissions.PropertyRead).ToHashSet());
        var rows = await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incident));
        Assert.DoesNotContain(rows, i => i.IndexType == MasterIndexTypes.Property);
        Assert.Contains(rows, i => i.IndexType == MasterIndexTypes.Vehicle);
    }

    [Fact]
    public async Task AClosedIncident_KeepsItsCopyThroughAnUnlinkAndALinkAgain()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var entry = await LinkAsync(incident, vehicle);
        await Send(new EndVehiclePlateCommand(vehicle, await CurrentPlateIdAsync(vehicle), LocalToday));
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));
        await SetIncidentAsync(incident, RecordStatus.Closed);

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, entry));
        await LinkAsync(incident, vehicle);
        Assert.Equal("ABC1234", (await OnlyVehicleAsync(incident)).PlateNumber);
    }

    [Fact]
    public async Task ThePlateSeenAndARefresh_ReachEveryRoleOfTheVehicleOnTheReport()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var suspect = await LinkAsync(incident, vehicle);
        await LinkAsync(incident, vehicle, "Towed", new ReportVehicleFactsInput { Damage = "Scrape" });
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));

        await Send(new UpdateVehicleInvolvementCommand(suspect, new ReportVehicleFactsInput { PlateId = await PlateIdAsync(vehicle, "XYZ9876") }));
        var both = (await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles;
        Assert.All(both, v => Assert.Equal("XYZ9876", v.PlateNumber));
        // The other role's own facts stay.
        Assert.Equal("Scrape", both.Single(v => v.InvolvementId != suspect).Damage);

        await Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord() with { PrimaryColorCode = "BLU" })));
        await Send(new RefreshReportVehicleCommand(suspect));
        Assert.All((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles,
            v => Assert.Equal("BLU", v.PrimaryColorCode));
    }

    [Fact]
    public async Task ALink_MovesTheVehiclesConcurrencyToken_SoADeleteAtTheSameMomentConflicts()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        byte[] before;
        await using (var db = CreateDb())
            before = await db.Vehicles.Where(v => v.Id == vehicle).Select(v => v.RowVersion).SingleAsync();

        // A delete working from the vehicle as read before the link is refused as a conflict.
        await using var stale = CreateDb();
        var deleting = await stale.Vehicles.SingleAsync(v => v.Id == vehicle);
        await LinkAsync(incident, vehicle);

        await using (var db = CreateDb())
            Assert.NotEqual(before, await db.Vehicles.Where(v => v.Id == vehicle).Select(v => v.RowVersion).SingleAsync());
        deleting.SoftDelete(UserA);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
    }

    [Fact]
    public async Task TheMergePreview_CountsTheDriverAndOwner_OnlyWithVehicleRead()
    {
        ActAs(UserA, AgencyA);
        var driver = await CreateNameAsync("Reyes", "Ana");
        var other = await CreateNameAsync("Okafor", "Chidi");
        await LinkAsync(await CreateIncidentAsync(), await VehicleAsync(),
            facts: new ReportVehicleFactsInput { DriverNameId = driver, OwnerNameId = driver });
        long driverNumber, otherNumber;
        await using (var db = CreateDb())
        {
            driverNumber = await db.Names.Where(n => n.Id == driver).Select(n => n.RecordNumber).SingleAsync();
            otherNumber = await db.Names.Where(n => n.Id == other).Select(n => n.RecordNumber).SingleAsync();
        }

        var preview = (await Send(new GetNameMergePreviewQuery(driverNumber, otherNumber)))!;
        Assert.Equal(2, preview.First.Involvements + preview.Second.Involvements);

        ActWith(Permissions.All.Where(p => p != Permissions.VehicleRead).ToHashSet());
        preview = (await Send(new GetNameMergePreviewQuery(driverNumber, otherNumber)))!;
        Assert.Equal(0, preview.First.Involvements + preview.Second.Involvements);
    }

    private async Task<Guid> PlateIdAsync(Guid vehicleId, string number)
    {
        await using var db = CreateDb();
        return await db.VehiclePlates.Where(p => p.VehicleId == vehicleId && p.Number == number).Select(p => p.Id).SingleAsync();
    }

    [Fact]
    public async Task AFurtherRole_TakesTheLinkedRolesCopy_NotAnOlderUnlinkedOne()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var suspect = await LinkAsync(incident, vehicle);
        var towed = await LinkAsync(incident, vehicle, "Towed");
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, towed));
        await Send(new RecordVehiclePlateCommand(vehicle, Plate("XYZ9876")));
        await Send(new UpdateVehicleInvolvementCommand(suspect, new ReportVehicleFactsInput { PlateId = await PlateIdAsync(vehicle, "XYZ9876") }));

        await LinkAsync(incident, vehicle, "Towed");
        Assert.All((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, incident)))!.Vehicles,
            v => Assert.Equal("XYZ9876", v.PlateNumber));
    }
}
