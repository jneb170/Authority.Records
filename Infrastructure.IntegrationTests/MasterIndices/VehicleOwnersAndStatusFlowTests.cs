using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// A vehicle's people and its status history (roadmap 1.9, PR 3) through the real pipeline: person links (D5), name
/// merge and unmerge moving them, a name's vehicles, status entries per agency (D6), the notice (D7), supervised
/// statuses and removals (D8), and the delete and last-identifier guards (D1, D19).
/// </summary>
public sealed class VehicleOwnersAndStatusFlowTests : MasterIndexHarness
{
    private const string Vin = "1HGCM82633A004352";

    private static VehicleDetailsInput Accord(string? vin = Vin) => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = 2003,
        MakeCode = "HOND",
        Model = "Accord"
    };

    private async Task<Guid> VehicleAsync(string? vin = Vin) => (await Send(new CreateVehicleCommand(Accord(vin)))).Id;

    private Task<Guid> OwnerAsync(Guid vehicleId, Guid nameId, string role = VehiclePersonRoles.RegisteredOwner) =>
        Send(new LinkVehiclePersonCommand(vehicleId, nameId, role, VehiclePersonBases.Registration, DateTime.UtcNow.Date.AddYears(-1)));

    /// <summary>The agency's VehicleStatus item for a value, seeded on first use as the picklist page seeds it.</summary>
    private async Task<Guid> StatusAsync(Guid agencyId, string value)
    {
        await using var db = CreateDb();
        var existing = await db.PicklistItems.IgnoreQueryFilters()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.VehicleStatus && p.Value == value)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync();
        if (existing is { } id)
            return id;
        var item = new PicklistItem(JurisdictionId, agencyId, PicklistTypes.VehicleStatus, value, value, 1, isSystemDefault: true);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task SetAsync(Guid agencyId, string key, string value, Guid? jurisdictionId = null)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId ?? JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> RecordStatusAsync(Guid vehicleId, Guid agencyId, string value, int daysAgo = 1, string? remarks = null) =>
        await Send(new RecordVehicleStatusCommand(vehicleId, await StatusAsync(agencyId, value), DateTime.UtcNow.Date.AddDays(-daysAgo),
            Remarks: remarks));

    [Fact]
    public async Task AnotherAgency_SeesTheOwners_ButNotWhoRecordedThemOrTheirReport()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var owner = await CreateNameAsync("Garcia", "Maria");
        var incident = await CreateIncidentAsync();
        await Send(new LinkVehiclePersonCommand(vehicle, owner, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.Report,
            SourceOwnerType: InvolvementOwnerTypes.Incident, SourceOwnerId: incident));

        var own = Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!);
        Assert.Equal("Garcia", own.LastOrBusinessName);
        Assert.Equal("Registered Owner", own.RoleLabel);
        Assert.True(own.RecordedByYourAgency);
        Assert.Equal(incident, own.SourceOwnerId);

        ActAs(UserB, AgencyB);
        var seen = Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!);
        Assert.Equal(owner, seen.NameId);
        Assert.Equal("Garcia", seen.LastOrBusinessName);
        Assert.False(seen.RecordedByYourAgency);
        Assert.Null(seen.RecordedByUserId);
        Assert.Null(seen.SourceOwnerType);
        Assert.Null(seen.SourceOwnerId);
    }

    [Fact]
    public async Task PersonLinks_NeedNameRead_AndAreWithheldWithoutIt()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var owner = await CreateNameAsync("Garcia", "Maria");
        var link = await OwnerAsync(vehicle, owner);

        ActWith(Permissions.All.Where(p => p != Permissions.NameRead).ToHashSet());
        Assert.Null((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OwnerAsync(vehicle, owner, VehiclePersonRoles.KnownUser));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new EndVehiclePersonLinkCommand(vehicle, link, DateTime.UtcNow.Date)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveVehiclePersonLinkCommand(vehicle, link)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetVehiclesPageQuery(PersonNameId: owner)));

        ActWith(null);
        Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!);
    }

    [Fact]
    public async Task APersonLink_RefusesAMergedName_AndARemovedOneIsItsAgencysOnly()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var survivor = await CreateNameAsync("Garcia", "Maria", dob: new DateTime(1980, 1, 2));
        var retired = await CreateNameAsync("Garcia", "Mary", dob: new DateTime(1980, 1, 2));
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));

        var refused = await Assert.ThrowsAsync<DomainException>(() => OwnerAsync(vehicle, retired));
        Assert.Equal("vehicle.person.merged", refused.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerAsync(vehicle, Guid.NewGuid()));

        var link = await OwnerAsync(vehicle, survivor);
        await Send(new RemoveVehiclePersonLinkCommand(vehicle, link));
        Assert.True(Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!).IsRemoved);

        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new EndVehiclePersonLinkCommand(vehicle, link, DateTime.UtcNow.Date)));
    }

    [Fact]
    public async Task ANamesVehicles_AreListed_EndedOnesIncluded_RemovedOnesNot()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Garcia", "Maria");
        var current = await VehicleAsync();
        var sold = await VehicleAsync("1M8GDM9AXKP042788");
        var wrong = await VehicleAsync("2T1BURHE8JC123456");
        await OwnerAsync(current, owner);
        await Send(new EndVehiclePersonLinkCommand(sold, await OwnerAsync(sold, owner), DateTime.UtcNow.Date.AddDays(-1)));
        await Send(new RemoveVehiclePersonLinkCommand(wrong, await OwnerAsync(wrong, owner)));
        await VehicleAsync(null);

        ActAs(UserB, AgencyB);
        var page = await Send(new GetVehiclesPageQuery(PersonNameId: owner));
        Assert.Equal(new[] { current, sold }.Order(), page.Items.Select(i => i.Id).Order());
    }

    [Fact]
    public async Task NameMerge_MovesThePersonLinks_AndUnmergeMovesThemBack()
    {
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Garcia", "Maria", dob: new DateTime(1980, 1, 2));
        var retired = await CreateNameAsync("Garcia", "Mary", dob: new DateTime(1980, 1, 2));
        var owned = await VehicleAsync();
        await OwnerAsync(owned, retired);

        // Another agency's unidentified vehicle moves too, though the reviewer cannot see it, and is not counted.
        ActAs(UserB, AgencyB);
        var hidden = (await Send(new CreateVehicleCommand(Accord(null)))).Id;
        await OwnerAsync(hidden, retired, VehiclePersonRoles.KnownUser);
        // Where the survivor already holds the role now, the retired name's current link stays, so nobody is listed twice.
        var both = await VehicleAsync("1M8GDM9AXKP042788");
        await OwnerAsync(both, survivor);
        await OwnerAsync(both, retired);

        ActAs(UserA, AgencyA);
        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        Assert.Equal(0, merged.ReportLinksMoved);

        await using (var db = CreateDb())
        {
            var links = await db.VehiclePersonLinks.AsNoTracking().ToListAsync();
            Assert.Equal(survivor, links.Single(l => l.VehicleId == owned).NameId);
            Assert.Equal(survivor, links.Single(l => l.VehicleId == hidden).NameId);
            Assert.Equal(new[] { retired, survivor }.Order(), links.Where(l => l.VehicleId == both).Select(l => l.NameId).Order());
        }
        Assert.Equal(new[] { owned, both }.Order(),
            (await Send(new GetVehiclesPageQuery(PersonNameId: survivor))).Items.Select(i => i.Id).Order());
        // The link left on the merged-away name says which record it now is.
        var bothLinks = (await Send(new GetVehicleByIdQuery(both)))!.PersonLinks!;
        Assert.Null(bothLinks.Single(l => l.NameId == survivor).MergedIntoNameRecordNumber);
        Assert.Equal(bothLinks.Single(l => l.NameId == survivor).NameRecordNumber,
            bothLinks.Single(l => l.NameId == retired).MergedIntoNameRecordNumber);

        await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));
        await using (var db = CreateDb())
        {
            var links = await db.VehiclePersonLinks.AsNoTracking().ToListAsync();
            Assert.Equal(retired, links.Single(l => l.VehicleId == owned).NameId);
            Assert.Equal(retired, links.Single(l => l.VehicleId == hidden).NameId);
        }
    }

    [Fact]
    public async Task StatusEntries_AreTheRecordingAgencysOwn()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Stolen, daysAgo: 3, remarks: "Taken from the driveway");
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Recovered, daysAgo: 1);

        var history = (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!;
        Assert.Equal([VehicleStatusValues.Recovered, VehicleStatusValues.Stolen], history.Entries.Select(e => e.Status));
        Assert.Equal("Taken from the driveway", history.Entries[1].Remarks);
        Assert.Empty(history.Notices);

        ActAs(UserB, AgencyB);
        var other = (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!;
        Assert.Empty(other.Entries);
        Assert.Empty(other.Notices);

        // Another agency's status item is refused, and so is a date after today.
        await Assert.ThrowsAsync<DomainException>(async () =>
            await Send(new RecordVehicleStatusCommand(vehicle, await StatusAsync(AgencyA, VehicleStatusValues.Towed), DateTime.UtcNow.Date)));
        await Assert.ThrowsAsync<DomainException>(async () =>
            await Send(new RecordVehicleStatusCommand(vehicle, await StatusAsync(AgencyB, VehicleStatusValues.Towed), DateTime.UtcNow.Date.AddDays(2))));
    }

    [Fact]
    public async Task TheNotice_TellsOtherAgenciesTheStatusAndAgencyOnly_WhileTheLatestEntryIsListed()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var plate = new VehiclePlateInput("ABC1234", null, true, null, false, null, null, null, null, null);
        var other = (await Send(new CreateVehicleCommand(Accord(null), plate))).Id;
        await Send(new RecordVehiclePlateCommand(vehicle, plate));
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Stolen, daysAgo: 2, remarks: "Taken from the driveway");

        // Off by default, and a choice stored in another jurisdiction does not switch it on here.
        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusNotice, VehicleStatusValues.Stolen, jurisdictionId: Guid.NewGuid());
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices);

        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusNotice, VehicleStatusValues.Stolen);
        var notice = Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices);
        Assert.Equal(VehicleStatusValues.Stolen, notice.Status);
        Assert.Equal("Another agency", notice.AgencyName);
        Assert.Single((await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Notices);
        Assert.Single(Assert.Single((await Send(new GetVehicleCrossReferencesQuery(other)))!, c => c.VehicleId == vehicle).StatusNotices);
        var json = JsonSerializer.Serialize(await Send(new GetVehicleStatusHistoryQuery(vehicle)));
        Assert.DoesNotContain("driveway", json);

        // The recording agency never sees a notice about itself, and a later entry it does not list ends the notice.
        ActAs(UserA, AgencyA);
        Assert.Empty((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices);
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Recovered, daysAgo: 1);
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices);

        // With the default (None), nothing is told.
        await RecordStatusAsync(vehicle, AgencyB, VehicleStatusValues.Stolen);
        ActAs(UserA, AgencyA);
        Assert.Empty((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices);
    }

    /// <summary>
    /// Roadmap 1.20 (3.3 D25): an entry learned from a sealed report is told to that agency's custodian of records alone, whole: the status shown as
    /// the present one, what may be removed, and what other agencies are told follow from the entries that are left.
    /// </summary>
    [Fact]
    public async Task AStatusFromASealedReport_IsNobodysButTheCustodians()
    {
        ActAs(UserA, AgencyA);
        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusNotice, $"{VehicleStatusValues.Stolen},{VehicleStatusValues.Impounded}");
        var vehicle = await VehicleAsync();
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Stolen, daysAgo: 3);
        var incident = await CreateIncidentAsync();
        var impounded = await Send(new RecordVehicleStatusCommand(vehicle, await StatusAsync(AgencyA, VehicleStatusValues.Impounded), DateTime.UtcNow.Date.AddDays(-1),
            InvolvementOwnerTypes.Incident, incident, "Impounded at the arrest of a Mr. Petitionerson"));
        async Task<string?[]> StatusesAsync() => [.. (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Entries.Select(e => e.Status)];
        async Task<string> NoticeAsync() => Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.StatusNotices).Status;
        var allButTheCustodians = Permissions.All.Except([Permissions.RestrictedSealed, Permissions.RestrictedSensitive]).ToHashSet();

        // Restricted for another reason, the entry stays, without its report: that a car is impounded is told to every officer.
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(allButTheCustodians);
        var shown = (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Entries[0];
        Assert.Equal((impounded, VehicleStatusValues.Impounded, (Guid?)null), (shown.Id, shown.Status, shown.SourceOwnerId));

        await SealAsync(RestrictableRecordTypes.Incident, incident);
        Assert.Equal([VehicleStatusValues.Stolen], await StatusesAsync());
        Assert.Equal("Status entry not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveVehicleStatusCommand(vehicle, impounded, "Entered in error")))).Message);
        ActWith(Permissions.All.ToHashSet()); // the custodian of records
        Assert.Equal([VehicleStatusValues.Impounded, VehicleStatusValues.Stolen], await StatusesAsync());

        // Another agency is told of the newest one left, its own custodian of records too.
        ActAs(UserB, AgencyB);
        Assert.Equal(VehicleStatusValues.Stolen, await NoticeAsync());
        await SealAsync(RestrictableRecordTypes.Incident, incident, sealedNow: false);
        Assert.Equal(VehicleStatusValues.Impounded, await NoticeAsync());

        ActAs(UserA, AgencyA);
        await Send(new RemoveVehicleStatusCommand(vehicle, impounded, "Entered in error"));
    }

    [Fact]
    public async Task ARelease_AndAnyRemoval_NeedVehicleSupervise_ByDefault()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var impounded = await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Impounded, daysAgo: 2);

        ActWith(Permissions.All.Where(p => p != Permissions.VehicleSupervise).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Released));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RemoveVehicleStatusCommand(vehicle, impounded, "Wrong car")));
        var towed = await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Towed);

        ActWith(null);
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Released);
        await Send(new RemoveVehicleStatusCommand(vehicle, towed, "Entered on the wrong vehicle"));
        var removed = (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Entries.Single(e => e.Id == towed);
        Assert.True(removed.IsRemoved);
        Assert.Equal("Entered on the wrong vehicle", removed.RemovedReason);

        // The agency chooses: with None, a release needs no supervisor.
        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusSupervised, VehicleStatusValues.None);
        ActWith(Permissions.All.Where(p => p != Permissions.VehicleSupervise).ToHashSet());
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Released);

        // Another agency's entry is not found, even by a supervisor.
        ActWith(null);
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveVehicleStatusCommand(vehicle, impounded, "Not ours")));
    }

    [Fact]
    public async Task AVehicleWithAStatus_IsNotDeleted_AndKeepsItsIdentifierWhileAnotherAgencyRecordedOnIt()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var owner = await CreateNameAsync("Garcia", "Maria");

        ActAs(UserB, AgencyB);
        var entry = await RecordStatusAsync(vehicle, AgencyB, VehicleStatusValues.Towed);

        // The refusal names no agency or report.
        ActAs(UserA, AgencyA);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicle)));
        Assert.Equal("vehicle.in-use", refused.Code);
        var identity = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord(null)))));
        Assert.Equal("vehicle.identity", identity.Code);

        // Once B's entry is removed it no longer holds the delete, but it is still B's history: the identifier stays.
        ActAs(UserB, AgencyB);
        await Send(new RemoveVehicleStatusCommand(vehicle, entry, "Wrong car"));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord(null)))));
        await Send(new SoftDeleteVehicleCommand(vehicle));

        // A person link another agency recorded also keeps the identifier.
        var second = await VehicleAsync("1M8GDM9AXKP042788");
        ActAs(UserB, AgencyB);
        await OwnerAsync(second, owner);
        ActAs(UserA, AgencyA);
        Assert.Equal("vehicle.identity",
            (await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(second, Accord(null)))))).Code);
    }

    [Fact]
    public async Task NoRemarksOrNameReachTheEventsOrAudit_ButARemovalsReasonStaysReadableInItsAgencysTrail()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        // The name's own create carries the name; a link to it carries only its id.
        var owner = await CreateNameAsync("Zebulon", "Quigley");
        await OwnerAsync(vehicle, owner);
        var entry = await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Evidence, remarks: "Held for the lab, bay four");
        // Kept readable, so the reason may not hold the vehicle's VIN (D21).
        Assert.Equal("vehicle.reason.number", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new RemoveVehicleStatusCommand(vehicle, entry, $"Was {Vin}, not this one")))).Code);
        await Send(new RemoveVehicleStatusCommand(vehicle, entry, "Logged against the wrong case"));

        await using var db = CreateDb();
        var outbox = string.Join("\n", await db.OutboxMessages.Select(o => o.Content).ToListAsync());
        // What was typed is among the values alone, in the recording agency's trail; the VIN is a code there too (1.4, "Old and new values").
        var entries = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => new { a.AgencyId, a.Payload, a.Message }).ToListAsync();
        var audit = string.Join("\n", entries.Select(a => AuditLogValues.WithoutValues(a.Payload) + " " + a.Message));
        Assert.All(entries.Where(a => a.Payload.Contains("bay four")), a => Assert.Equal(AgencyA, a.AgencyId));
        Assert.DoesNotContain(entries, a => a.Payload.Contains(Vin));
        Assert.DoesNotContain(await db.OutboxMessages.Select(o => o.Content).ToListAsync(),
            c => c.Contains("VehiclePerson") && c.Contains("Zebulon"));
        foreach (var secret in new[] { "bay four", Vin })
        {
            Assert.DoesNotContain(secret, outbox);
            Assert.DoesNotContain(secret, audit);
        }

        // A removal's reason is record content (as a void's is): readable in the change row, in the recording agency's
        // own trail only, and never in the request's criteria.
        var removed = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.RecordType == "VehicleStatus" && a.ActionType == "Removed");
        Assert.Contains("Logged against the wrong case", removed.Message);
        Assert.Equal(AgencyA, removed.AgencyId);
        Assert.DoesNotContain(await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.Id != removed.Id).Select(a => a.Payload + " " + a.Message).ToListAsync(),
            row => row.Contains("wrong case"));
    }

    [Fact]
    public async Task TheNotice_ComesWithEveryListOfMatches_ASavesAPlateRecordsAndARefusals()
    {
        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusNotice, VehicleStatusValues.Stolen);
        ActAs(UserA, AgencyA);
        var stolen = await VehicleAsync();
        var plate = new VehiclePlateInput("ABC1234", null, true, null, false, null, null, null, null, null);
        await Send(new RecordVehiclePlateCommand(stolen, plate));
        await RecordStatusAsync(stolen, AgencyA, VehicleStatusValues.Stolen);

        ActAs(UserB, AgencyB);
        // Create and save details: their cross-references.
        var created = await Send(new CreateVehicleCommand(Accord(null), plate));
        AssertStolenNotice(created.CrossReferences, stolen);
        AssertStolenNotice((await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(null))))).CrossReferences, stolen);

        // A plate record: the other vehicles with that plate.
        var another = (await Send(new CreateVehicleCommand(Accord(null)))).Id;
        AssertStolenNotice((await Send(new RecordVehiclePlateCommand(another, plate))).CrossReferences, stolen);

        // A refusal: the vehicle that already has the VIN.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new CreateVehicleCommand(Accord())));
        AssertStolenNotice(refused.Matches, stolen);
    }

    private static void AssertStolenNotice(IEnumerable<VehicleMatchCandidateDto> matches, Guid vehicleId) =>
        Assert.Equal(VehicleStatusValues.Stolen,
            Assert.Single(Assert.Single(matches, m => m.VehicleId == vehicleId).StatusNotices).Status);

    [Fact]
    public async Task TheSupervisedStatuses_AreTheRecordingAgencys_NotTheVehicleOwners()
    {
        await SetAsync(AgencyA, ConfigurationKeys.VehicleStatusSupervised, "None");
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();

        // Agency B keeps the default (Released supervised), on agency A's vehicle too.
        ActAs(UserB, AgencyB);
        ActWith(Permissions.All.Where(p => p != Permissions.VehicleSupervise).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RecordStatusAsync(vehicle, AgencyB, VehicleStatusValues.Released));

        // Agency A supervises nothing, so its own non-supervisor may record a release.
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.Where(p => p != Permissions.VehicleSupervise).ToHashSet());
        await RecordStatusAsync(vehicle, AgencyA, VehicleStatusValues.Released);
    }

    [Fact]
    public async Task AnotherAgencysReport_IsNoSource_ForAPersonLinkOrAStatus()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var vehicle = await VehicleAsync();
        var owner = await CreateNameAsync("Garcia", "Maria");

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkVehiclePersonCommand(
            vehicle, owner, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.Report,
            SourceOwnerType: InvolvementOwnerTypes.Incident, SourceOwnerId: incident)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new RecordVehicleStatusCommand(
            vehicle, await StatusAsync(AgencyB, VehicleStatusValues.Towed), DateTime.UtcNow.Date.AddDays(-1),
            SourceOwnerType: InvolvementOwnerTypes.Incident, SourceOwnerId: incident)));
    }

    [Fact]
    public async Task ANamesVehicles_LeaveOutAnotherAgencysUnidentifiedVehicle_EvenWhenUnidentifiedAreListed()
    {
        ActAs(UserA, AgencyA);
        var owner = await CreateNameAsync("Garcia", "Maria");
        var unidentified = await VehicleAsync(null);
        await OwnerAsync(unidentified, owner);

        Assert.Contains(unidentified,
            (await Send(new GetVehiclesPageQuery(IdentifiedOnly: false, PersonNameId: owner))).Items.Select(i => i.Id));
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetVehiclesPageQuery(IdentifiedOnly: false, PersonNameId: owner))).Items);
    }
}
