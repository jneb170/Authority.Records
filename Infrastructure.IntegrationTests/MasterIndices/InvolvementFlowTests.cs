using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Involvements.Commands.LinkLocationInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;
using Modules.Records.Application.Names.Commands.RestoreName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Involvement links (master indices plan, phase 1): command → aggregate → domain event →
/// projection → query, through the real pipeline on SQLite.
/// </summary>
public sealed class InvolvementFlowTests : MasterIndexHarness
{
    [Fact]
    public async Task LinkName_IsQueryableFromTheNameAndFromTheReport()
    {
        var incidentId = await CreateIncidentAsync(number: "26-004417");
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var on = new DateTime(2026, 11, 20, 22, 15, 0);

        var involvementId = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim, on));

        var byName = Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));
        Assert.Equal(involvementId, byName.Id);
        Assert.Equal(InvolvementOwnerTypes.Incident, byName.OwnerType);
        Assert.Equal(incidentId, byName.OwnerId);
        Assert.Equal("26-004417", byName.OwnerNumber);
        Assert.NotNull(byName.OwnerRecordNumber);
        Assert.Equal("Victim", byName.RoleValue);
        Assert.Equal("Victim", byName.RoleLabel);
        Assert.Equal(1, byName.SequenceNumber);
        Assert.Equal(on, byName.InvolvedOn);

        var byReport = Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));
        Assert.Equal(nameId, byReport.IndexEntryId);
        Assert.Equal(MasterIndexTypes.Name, byReport.IndexType);

        await using var db = CreateDb();
        var stored = await db.NameInvolvements.SingleAsync(x => x.Id == involvementId);
        Assert.Equal(AgencyA, stored.AgencyId);
    }

    [Fact]
    public async Task SequenceNumbers_ArePerRole_AndNeverReused()
    {
        var incidentId = await CreateIncidentAsync();
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var first = await CreateNameAsync("Alpha", "Ann");
        var second = await CreateNameAsync("Bravo", "Ben");
        var third = await CreateNameAsync("Charlie", "Cal");

        var v1 = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, first, victim));
        var v2 = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, second, victim));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, first, witness));

        // Linking the same name in the same role again returns the existing involvement.
        Assert.Equal(v1, await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, first, victim)));

        var list = await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId, MasterIndexTypes.Name));
        Assert.Equal(3, list.Count);
        Assert.Equal(1, list.Single(x => x.Id == v1).SequenceNumber);
        Assert.Equal(2, list.Single(x => x.Id == v2).SequenceNumber);
        Assert.Equal(1, list.Single(x => x.RoleId == witness).SequenceNumber);

        // Victim 2 is unlinked; the next victim is 3, not 2.
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, v2));
        var v3 = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, third, victim));
        var after = await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Equal(3, after.Single(x => x.Id == v3).SequenceNumber);
        Assert.DoesNotContain(after, x => x.Id == v2);
    }

    [Fact]
    public async Task Unlink_KeepsTheInvolvementAsHistory()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id));

        Assert.Empty(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));
        Assert.Empty(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));

        await using var db = CreateDb();
        var row = await db.NameInvolvements.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).SingleAsync(x => x.Id == id);
        Assert.True(row.IsDeleted);
        Assert.Equal(UserA, row.UnlinkedByUserId);
        Assert.NotNull(row.UnlinkedAtUtc);
        Assert.False(await db.InvolvementReadModels.AnyAsync(x => x.Id == id));
    }

    [Fact]
    public async Task Update_ChangesRoleAndDate_AndRefusesADuplicateRole()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var other = await CreateNameAsync("Diaz", "Rosa");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, other, suspect));
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        var on = new DateTime(2026, 11, 2);

        // A date-only change keeps the involvement.
        Assert.Equal(id, await Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, id, victim, on)));

        var movedId = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, id, suspect, on));

        Assert.NotEqual(id, movedId);
        var updated = (await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId))).Single();
        Assert.Equal(movedId, updated.Id);
        Assert.Equal(suspect, updated.RoleId);
        Assert.Equal("Suspect", updated.RoleLabel);
        Assert.Equal(2, updated.SequenceNumber); // Suspect 1 is already on the report
        Assert.Equal(on, updated.InvolvedOn);

        var otherVictim = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, otherVictim, suspect, null)));
    }

    [Fact]
    public async Task RoleChange_NeverHandsTheOldNumberToSomeoneElse()
    {
        var incidentId = await CreateIncidentAsync();
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Alpha", "Ann"), victim));
        var v2 = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Bravo", "Ben"), victim));

        // Victim 2 turns out to be a witness; the next victim is Victim 3, not a second Victim 2.
        await Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, v2, witness, null));
        var next = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Charlie", "Cal"), victim));

        var list = await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Equal(3, list.Single(x => x.Id == next).SequenceNumber);
        Assert.Equal(1, list.Single(x => x.RoleId == witness).SequenceNumber);
    }

    [Fact]
    public async Task TheDatabase_RefusesADuplicateLink_AndADuplicateSequenceNumber()
    {
        // What two racing saves would write; the handlers' checks are bypassed on purpose.
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        await using (var db = CreateDb())
        {
            db.NameInvolvements.Add(new NameInvolvement(
                JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incidentId, nameId, victim, null, 2, UserA));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = CreateDb())
        {
            db.NameInvolvements.Add(new NameInvolvement(
                JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Diaz", "Rosa"),
                victim, null, 1, UserA));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        // Once unlinked, the same name can be linked again in the same role, with a new number.
        var id = Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId))).Id;
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id));
        var relinked = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        Assert.Equal(2, Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId))).SequenceNumber);
        Assert.NotEqual(id, relinked);
    }

    [Fact]
    public async Task DeletedName_DropsOutOfTheReportsList_UntilRestored()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        await Send(new SoftDeleteNameCommand(nameId));
        Assert.Empty(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));

        await Send(new RestoreNameCommand(nameId));
        Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));
    }

    [Fact]
    public async Task Link_RefusesARoleFromAnotherIndex_AndUnknownEntries()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var locationRole = await RoleAsync(PicklistTypes.LocationInvolvementRole, "OccurredAt");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, locationRole)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, Guid.NewGuid(), victim)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, Guid.NewGuid(), nameId, victim)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new LinkNameInvolvementCommand("Name", nameId, nameId, victim)));
    }

    [Fact]
    public async Task LinkLocation_FlowsThroughTheSameReadModel()
    {
        var incidentId = await CreateIncidentAsync();
        var locationId = await CreateLocationAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var occurredAt = await RoleAsync(PicklistTypes.LocationInvolvementRole, "OccurredAt");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");

        var id = await Send(new LinkLocationInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, locationId, occurredAt));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        var byLocation = Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Location, locationId)));
        Assert.Equal(id, byLocation.Id);
        Assert.Equal("Occurred At", byLocation.RoleLabel);

        var onReport = await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Equal([MasterIndexTypes.Location, MasterIndexTypes.Name], onReport.Select(x => x.IndexType));
        Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId, MasterIndexTypes.Location)));

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Location, id));
        Assert.Empty(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Location, locationId)));
    }

    [Fact]
    public async Task AnotherAgency_CannotLinkTo_OrSeeTheInvolvementsOf_ThisAgencysReports()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        ActAs(UserB, AgencyB);
        var victimB = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");

        // The name is shared by the jurisdiction; agency A's report and its involvements are not.
        Assert.Empty(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));
        Assert.Empty(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victimB)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, id, victimB, null)));

        // Agency B links the same name to its own report; each agency sees only its own.
        var incidentB = await CreateIncidentAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentB, nameId, victimB));
        Assert.Equal(incidentB, Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId))).OwnerId);

        // A role from agency A's picklist is not one of agency B's roles.
        var incidentB2 = await CreateIncidentAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentB2, nameId, victim)));

        ActAs(UserA, AgencyA);
        Assert.Equal(incidentId, Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId))).OwnerId);
    }

    [Fact]
    public async Task VoidedIncident_RefusesInvolvementChanges()
    {
        var incidentId = await CreateIncidentAsync(open: true);
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        var other = await CreateNameAsync("Diaz", "Rosa");

        await Send(new VoidIncidentCommand(incidentId, "Duplicate report"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, other, victim)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id)));

        // What the report said stays visible.
        Assert.Single(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));
    }

    [Fact]
    public async Task DeletedReport_DropsOutOfTheEntrysList_UntilRestored()
    {
        var incidentId = await CreateIncidentAsync(open: false); // only drafts can be deleted
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        await Send(new SoftDeleteIncidentCommand(incidentId));
        Assert.Empty(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));

        await Send(new RestoreIncidentCommand(incidentId));
        Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));
    }

    [Fact]
    public async Task Projection_IsIdempotent_AndAReplayedLinkNeverResurrectsAnUnlink()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));

        var linked = new InvolvementLinkedDomainEvent(
            id, MasterIndexTypes.Name, nameId, JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incidentId,
            victim, null, 1, DateTime.UtcNow, UserA);

        // The outbox redelivers what was already dispatched in-process.
        await Publish(linked);
        await Publish(linked);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InvolvementReadModels.CountAsync(x => x.Id == id));

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id));
        await Publish(linked);

        await using (var db = CreateDb())
            Assert.False(await db.InvolvementReadModels.AnyAsync(x => x.Id == id));
    }

    [Fact]
    public async Task Rebuild_RestoresEveryAgencysInvolvements_AndLeavesUnlinkedOnesOut()
    {
        var incidentA = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus");
        var locationId = await CreateLocationAsync();
        var victimA = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var occurredAt = await RoleAsync(PicklistTypes.LocationInvolvementRole, "OccurredAt");
        var keptA = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentA, nameId, victimA));
        var location = await Send(new LinkLocationInvolvementCommand(InvolvementOwnerTypes.Incident, incidentA, locationId, occurredAt));
        var unlinked = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentA, await CreateNameAsync("Diaz", "Rosa"), victimA));
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, unlinked));

        ActAs(UserB, AgencyB);
        var incidentB = await CreateIncidentAsync();
        var keptB = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentB, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        // An admin of agency A rebuilds; the rebuild is jurisdiction-wide.
        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
            await db.InvolvementReadModels.ExecuteDeleteAsync();
        var result = await Send(new RebuildReadModelsCommand());

        Assert.Equal(3, result.InvolvementsRebuilt);
        await using (var db = CreateDb())
        {
            var ids = await db.InvolvementReadModels.Select(x => x.Id).ToListAsync();
            Assert.Equal(new[] { keptA, location, keptB }.OrderBy(x => x), ids.OrderBy(x => x));
            var rebuilt = await db.InvolvementReadModels.SingleAsync(x => x.Id == keptB);
            Assert.Equal(AgencyB, rebuilt.AgencyId);
            Assert.Equal(MasterIndexTypes.Name, rebuilt.IndexType);
        }

        // And agency isolation holds on the rebuilt rows.
        Assert.Equal(incidentA, Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId))).OwnerId);
    }

    [Fact]
    public async Task InvolvementEvents_CarryNoPersonalData_IntoTheOutboxOrAuditLog()
    {
        const string ssn = "212-55-1234";
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus", new DateTime(1985, 3, 7), ssn: ssn);
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, id));

        await using var db = CreateDb();
        var payloads = await db.OutboxMessages.Where(x => x.AggregateId == id).Select(x => x.Content).ToListAsync();
        var audit = await db.AuditLogReadModels.Where(x => x.AggregateId == id).ToListAsync();

        Assert.Equal(2, payloads.Count);
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a => Assert.Equal(AgencyA, a.AgencyId));
        // The report's own copy of the person is among the old and new values, for who may open the report, their SSN as a code (1.4, "Old and new values").
        Assert.All(audit, a => IdentifierLeakAssert.NotInJson(a.Payload, IdentifierLeakAssert.SsnFragments(ssn)));
        foreach (var stored in payloads.Concat(audit.Select(a => AuditLogValues.WithoutValues(a.Payload))))
        {
            IdentifierLeakAssert.NotInJson(stored, IdentifierLeakAssert.SsnFragments(ssn));
            Assert.DoesNotContain("Carter", stored);
            Assert.DoesNotContain("Marcus", stored);
        }
    }
}
