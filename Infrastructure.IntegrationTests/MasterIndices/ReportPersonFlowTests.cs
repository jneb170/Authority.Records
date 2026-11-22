using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Persons on incidents (master indices plan, phase 2d): the report's copy of each person, what
/// the report says about them, and the people its linked arrests and citations name, through
/// the real pipeline on SQLite.
/// </summary>
public sealed class ReportPersonFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1990, 5, 20);

    private async Task<long> RecordNumberOfIncidentAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
    }

    private Task ChangeWeightAsync(Guid nameId, string last, string first, int weight, Guid? primaryLocationId = null) =>
        Send(new UpdateNameDetailsCommand(nameId, NameTypes.Person, last, first, null, null, null, Dob,
            null, null, null, weight, null, null, null, null, null, null, null, false, null,
            PrimaryLocationId: primaryLocationId));

    private async Task<(Guid IncidentId, Guid NameId, Guid VictimRole, Guid InvolvementId)> VictimOnIncidentAsync(DateTime? on = null)
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob, ssn: "234-56-7891", phone: "512-555-0100");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim, on));
        return (incidentId, nameId, victim, id);
    }

    [Fact]
    public async Task Link_CopiesThePerson_AndTheListShowsTheCopyWithTheAgeAtTheTime()
    {
        var (incidentId, nameId, _, id) = await VictimOnIncidentAsync(new DateTime(2026, 5, 19));

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId));

        var p = Assert.Single(persons.People);
        Assert.Equal(id, p.InvolvementId);
        Assert.Equal(nameId, p.NameId);
        Assert.Equal("Victim", p.RoleLabel);
        Assert.Equal(1, p.SequenceNumber);
        Assert.Equal("Carter, Marcus", p.Snapshot!.DisplayName);
        Assert.Equal(Dob, p.Snapshot.DateOfBirth);
        Assert.Equal("512-555-0100", p.Snapshot.Phone);
        Assert.Equal(35, p.AgeAtTime);
        Assert.False(p.NameRecordDiffers);
        Assert.Empty(persons.Arrestees);

        await using var db = CreateDb();
        var stored = await db.NameInvolvements.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("Carter", stored.Snapshot!.LastOrBusinessName);
        Assert.Equal(UserA, stored.Snapshot.CapturedByUserId);
    }

    [Fact]
    public async Task Link_DatesTheInvolvementByTheReport_WhenNoDateIsGiven()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        var arrestee = await RoleAsync(PicklistTypes.NameInvolvementRole, "Arrestee");
        var arrestedAt = new DateTime(2026, 6, 1, 14, 0, 0);
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, nameId, arrestedAt, "AR-100200", null);
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }

        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, nameId, arrestee));

        await using var check = CreateDb();
        var stored = await check.NameInvolvements.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(arrestedAt, stored.InvolvedOn);
        Assert.Equal(36, stored.AgeAtTime);
    }

    [Fact]
    public async Task LaterChangesToTheName_LeaveTheReport_UntilItIsRefreshed()
    {
        var (incidentId, nameId, _, id) = await VictimOnIncidentAsync();
        var locationId = await CreateLocationAsync("Oak Ave");

        await ChangeWeightAsync(nameId, "Carter", "Marcus", 190, locationId);

        var before = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Null(before.Snapshot!.WeightLbs);
        Assert.Null(before.Snapshot.Address);
        Assert.True(before.NameRecordDiffers);

        await Send(new RefreshReportPersonCommand(id));

        var after = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(190, after.Snapshot!.WeightLbs);
        Assert.Contains("Oak Ave", after.Snapshot.Address);
        Assert.False(after.NameRecordDiffers);
    }

    [Fact]
    public async Task Refresh_IsRefusedOnAClosedIncident_ButDetailsCanStillBeRecorded()
    {
        var (incidentId, _, _, id) = await VictimOnIncidentAsync();
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.Close(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RefreshReportPersonCommand(id)));
        Assert.Contains("closed", ex.Message);

        await Send(new UpdateReportPersonCommand(id, true, null, null, null));
        Assert.True(Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People).StatementTaken);
    }

    [Fact]
    public async Task Details_AreSaved_AndFollowThePersonIntoANewRole()
    {
        var (incidentId, _, _, id) = await VictimOnIncidentAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");

        await Send(new UpdateReportPersonCommand(id, true, 30, 40, "Grey hoodie, black jeans"));
        var movedId = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Name, id, witness, null));

        var p = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(movedId, p.InvolvementId);
        Assert.Equal("Witness", p.RoleLabel);
        Assert.True(p.StatementTaken);
        Assert.Equal(30, p.EstimatedAgeLow);
        Assert.Equal(40, p.EstimatedAgeHigh);
        Assert.Equal("Grey hoodie, black jeans", p.DescriptionAtTime);
        Assert.Equal("Carter, Marcus", p.Snapshot!.DisplayName);
    }

    [Fact]
    public async Task Details_AreValidated_AndABusinessHasNoAge()
    {
        var incidentId = await CreateIncidentAsync();
        var store = await CreateNameAsync("Acme Hardware", null, nameType: NameTypes.Business);
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, store, victim));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateReportPersonCommand(id, null, 40, 30, null)));
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateReportPersonCommand(id, null, 30, 40, null)));
        Assert.Equal("report.person.age", ex.Code);
    }

    [Fact]
    public async Task TheDescriptionAndTheSsn_StayOutOfTheOutboxAndTheAuditTrail()
    {
        var (_, _, _, id) = await VictimOnIncidentAsync();

        await Send(new UpdateReportPersonCommand(id, false, null, null, "Tattoo of a lion on the left forearm"));
        await Send(new RefreshReportPersonCommand(id));

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Select(o => o.Content).ToListAsync();
        var audit = await db.AuditLogReadModels.Select(a => a.Payload + " " + a.Message).ToListAsync();
        foreach (var text in outbox.Concat(audit))
        {
            Assert.DoesNotContain("lion", text);
            Assert.DoesNotContain("234-56-7891", text);
            Assert.DoesNotContain("234567891", text);
            Assert.DoesNotContain("512-555-0100", text);
        }
        Assert.Contains(await db.AuditLogReadModels.Select(a => a.ActionType).ToListAsync(), t => t == "PersonDetailsUpdated");
        Assert.Contains(await db.AuditLogReadModels.Select(a => a.ActionType).ToListAsync(), t => t == "PersonSnapshotRefreshed");
    }

    [Fact]
    public async Task LinkedArrestsAndCitations_ShowTheirPeopleLive()
    {
        var incidentId = await CreateIncidentAsync(number: "26-007001");
        var arrested = await CreateNameAsync("Diaz", "Rosa", Dob);
        var cited = await CreateNameAsync("Evans", "Tom", new DateTime(2000, 1, 1));

        await Send(new CreateArrestCommand(arrested, new DateTime(2026, 6, 1, 10, 0, 0), [await RecordNumberOfIncidentAsync(incidentId)], "AR-26-001"));

        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 6, 2), "CT-26-001");
            citation.UpdateDetails("Speeding", new DateTime(2026, 6, 2), null, "CT-26-001", cited, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
        }

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId));

        Assert.Empty(persons.People);
        Assert.Equal(2, persons.Arrestees.Count);
        var arrest = persons.Arrestees.Single(a => a.RecordType == "Arrest");
        Assert.Equal("AR-26-001", arrest.RecordNum);
        Assert.Equal("Diaz, Rosa", arrest.DisplayName);
        Assert.Equal(arrested, arrest.NameId);
        Assert.Equal(36, arrest.AgeAtTime);
        var citationRow = persons.Arrestees.Single(a => a.RecordType == "Citation");
        Assert.Equal("Evans, Tom", citationRow.DisplayName);
        Assert.Equal(26, citationRow.AgeAtTime);

        // Nothing was copied onto the incident: the arrest and citation stay the only source.
        await using var check = CreateDb();
        Assert.False(await check.NameInvolvements.AnyAsync(x => x.OwnerId == incidentId));
    }

    [Fact]
    public async Task AnotherAgency_SeesNoneOfTheReportsPeople_AndCannotChangeThem()
    {
        var (incidentId, _, _, id) = await VictimOnIncidentAsync();

        ActAs(UserB, AgencyB);

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Empty(persons.People);
        Assert.Empty(persons.Arrestees);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateReportPersonCommand(id, true, null, null, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RefreshReportPersonCommand(id)));
    }

    [Fact]
    public async Task Merge_MovesThePersonToTheSurvivor_AndTheReportKeepsItsCopy()
    {
        var incidentId = await CreateIncidentAsync();
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, retired, victim));

        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

        var p = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(survivor, p.NameId);
        Assert.Equal("Karter, Marcus", p.Snapshot!.DisplayName);
        Assert.True(p.NameRecordDiffers);
        await using var db = CreateDb();
        var survivorNumber = await db.Names.Where(n => n.Id == survivor).Select(n => n.RecordNumber).SingleAsync();
        Assert.Equal(survivorNumber, p.NameRecordNumber);
        Assert.NotEqual(survivorNumber, p.Snapshot.SourceNameRecordNumber);
    }
}
