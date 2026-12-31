using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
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
        Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, last, first, null, null, null, Dob,
            null, null, null, weight, null, null, null, null, null, null, null, false, null,
            PrimaryLocationId: primaryLocationId)));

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

    private async Task SetOccurredOnAsync(Guid incidentId, DateTime? occurredUtc)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredUtc, new UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }

    private async Task<int?> AgeOfOnlyPersonAsync(Guid incidentId) =>
        Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People).AgeAtTime;

    [Fact]
    public async Task Age_FollowsTheIncidentsDateOnTheAgencysCalendar_AsItIsFilledInAndCorrected()
    {
        // A draft with no occurred date yet: no age, and no date is copied onto the person.
        var incidentId = await CreateIncidentAsync(open: false);
        var nameId = await CreateNameAsync("Diaz", "Rosa", new DateTime(2000, 5, 5));
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        Assert.Null(await AgeOfOnlyPersonAsync(incidentId));

        // 01:30 UTC on 5 May is the evening of 4 May in Central time (the default agency zone):
        // the day before her 26th birthday.
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 5, 5, 1, 30, 0, DateTimeKind.Utc));
        Assert.Equal(25, await AgeOfOnlyPersonAsync(incidentId));

        // The occurred date is corrected: the age follows.
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 5, 6, 15, 0, 0, DateTimeKind.Utc));
        Assert.Equal(26, await AgeOfOnlyPersonAsync(incidentId));

        await using var db = CreateDb();
        Assert.Null((await db.NameInvolvements.AsNoTracking().SingleAsync(x => x.Id == id)).InvolvedOn);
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
        var (incidentId, _, victim, id) = await VictimOnIncidentAsync();
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.Close(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RefreshReportPersonCommand(id)));
        Assert.Contains("closed", ex.Message);

        await Send(new UpdateReportPersonCommand(id, victim, true, null, null, null));
        Assert.True(Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People).StatementTaken);
    }

    [Fact]
    public async Task RoleAndDetails_AreSavedTogether()
    {
        var incidentId = await CreateIncidentAsync();
        var unknown = await CreateNameAsync("Doe", "John");
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, unknown, victim));

        var movedId = await Send(new UpdateReportPersonCommand(id, witness, true, 30, 40, "Grey hoodie, black jeans"));

        Assert.NotEqual(id, movedId);
        var p = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(movedId, p.InvolvementId);
        Assert.Equal("Witness", p.RoleLabel);
        Assert.True(p.StatementTaken);
        Assert.Equal(30, p.EstimatedAgeLow);
        Assert.Equal(40, p.EstimatedAgeHigh);
        Assert.Equal("Grey hoodie, black jeans", p.DescriptionAtTime);
        Assert.Equal("Doe, John", p.Snapshot!.DisplayName);

        // Details only: the same involvement.
        Assert.Equal(movedId, await Send(new UpdateReportPersonCommand(movedId, witness, false, 30, 40, null)));
    }

    [Fact]
    public async Task ARefusedDetail_LeavesTheRoleAsItWas_AndTheRowCanBeSavedAgain()
    {
        var (incidentId, _, _, id) = await VictimOnIncidentAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");

        // The report has his date of birth, so an estimate is refused, and the role change with it.
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateReportPersonCommand(id, witness, true, 30, 40, null)));
        Assert.Equal("report.person.age", ex.Code);

        var unchanged = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(id, unchanged.InvolvementId);
        Assert.Equal("Victim", unchanged.RoleLabel);
        Assert.Null(unchanged.StatementTaken);

        var movedId = await Send(new UpdateReportPersonCommand(id, witness, true, null, null, null));
        var moved = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(movedId, moved.InvolvementId);
        Assert.Equal("Witness", moved.RoleLabel);
        Assert.Equal(1, moved.SequenceNumber);
        Assert.True(moved.StatementTaken);
    }

    [Fact]
    public async Task APersonWhoseNameRecordIsDeleted_StaysOnTheReport_FromItsCopy()
    {
        var (incidentId, nameId, _, id) = await VictimOnIncidentAsync();

        await Send(new SoftDeleteNameCommand(nameId));

        var p = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal(id, p.InvolvementId);
        Assert.True(p.NameRecordDeleted);
        Assert.False(p.NameRecordDiffers);
        Assert.Equal("Carter, Marcus", p.Snapshot!.DisplayName);
        Assert.Equal("Victim", p.RoleLabel);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RefreshReportPersonCommand(id)));
        Assert.Contains("deleted", ex.Message);
    }

    [Fact]
    public async Task Details_AreValidated_AndABusinessHasNoAge()
    {
        var incidentId = await CreateIncidentAsync();
        var store = await CreateNameAsync("Acme Hardware", null, nameType: NameTypes.Business);
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var id = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, store, victim));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateReportPersonCommand(id, victim, null, 40, 30, null)));
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateReportPersonCommand(id, victim, null, 30, 40, null)));
        Assert.Equal("report.person.age", ex.Code);
    }

    [Fact]
    public async Task TheDescriptionAndTheSsn_StayOutOfTheOutbox_AndOfTheAuditTrailButForTheDescriptionAmongItsValues()
    {
        var (_, _, victim, id) = await VictimOnIncidentAsync();

        await Send(new UpdateReportPersonCommand(id, victim, false, null, null, "Tattoo of a lion on the left forearm"));
        await Send(new RefreshReportPersonCommand(id));

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Select(o => o.Content).ToListAsync();
        var audit = await db.AuditLogReadModels.Select(a => new { a.Payload, a.Message }).ToListAsync();
        // The description is in the entry of its change alone, among the old and new values, which take opening the report. The SSN is nowhere.
        Assert.Single(audit, a => a.Payload.Contains("Tattoo of a lion", StringComparison.Ordinal));
        foreach (var text in outbox.Concat(audit.Select(a => AuditLogValues.WithoutValues(a.Payload) + " " + a.Message)))
            Assert.DoesNotContain("lion", text);
        foreach (var text in outbox.Concat(audit.Select(a => a.Payload + " " + a.Message)))
        {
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
        Assert.All(persons.Arrestees, a => Assert.False(a.NameNotInIndex));
        Assert.All(persons.Arrestees, a => Assert.Equal(NameTypes.Person, a.NameType));

        // Nothing was copied onto the incident: the arrest and citation stay the only source.
        await using var check = CreateDb();
        Assert.False(await check.NameInvolvements.AnyAsync(x => x.OwnerId == incidentId));
    }

    [Fact]
    public async Task ALinkedArrestWhoseNameRecordIsDeleted_ShowsItsCopy_AndSaysTheNameIsNotInTheIndex()
    {
        var incidentId = await CreateIncidentAsync(number: "26-007002");
        var arrested = await CreateNameAsync("Diaz", "Rosa", Dob);
        await Send(new CreateArrestCommand(arrested, new DateTime(2026, 6, 1, 10, 0, 0), [await RecordNumberOfIncidentAsync(incidentId)], "AR-26-002"));

        await Send(new SoftDeleteNameCommand(arrested));

        // The arrest's own copy still names the person, but the name cannot be linked as a NIBRS offender (usability item 6).
        var arrest = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).Arrestees);
        Assert.Equal("Diaz, Rosa", arrest.DisplayName);
        Assert.Equal(arrested, arrest.NameId);
        Assert.True(arrest.NameNotInIndex);

        // A reader without name.read links no name, and is told nothing of the name record.
        ActWith(Permissions.All.Where(p => p != Permissions.NameRead).ToHashSet());
        Assert.False(Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).Arrestees).NameNotInIndex);
    }

    [Fact]
    public async Task ACitationToABusiness_SaysItsDefendantIsABusiness()
    {
        var incidentId = await CreateIncidentAsync(number: "26-007003");
        var store = await CreateNameAsync("Acme Hardware", null, nameType: NameTypes.Business);
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Sale to a minor", new DateTime(2026, 6, 2), "CT-26-003");
            citation.UpdateDetails("Sale to a minor", new DateTime(2026, 6, 2), null, "CT-26-003", store, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
        }

        // A business is never a NIBRS offender, so the screen offers it to none (usability item 6).
        var cited = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).Arrestees);
        Assert.Equal("Acme Hardware", cited.DisplayName);
        Assert.Equal(NameTypes.Business, cited.NameType);
    }

    [Fact]
    public async Task AnotherAgency_SeesNoneOfTheReportsPeople_AndCannotChangeThem()
    {
        var (incidentId, _, victim, id) = await VictimOnIncidentAsync();

        ActAs(UserB, AgencyB);

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Empty(persons.People);
        Assert.Empty(persons.Arrestees);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateReportPersonCommand(id, victim, true, null, null, null)));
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
