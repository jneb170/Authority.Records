using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Common.Queries.GetDashboardCounts;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.SoftDelete;

/// <summary>
/// Roadmap 1.3, D30: a deleted record is visible only to holders of its type's delete permission, and absent for
/// everyone else wherever it could surface: by id and by number (not found, like an id that does not exist), lists,
/// counts, related records and everything that hangs off it. A live record that still points to a deleted one keeps
/// its own read and says the linked record was deleted, without its number, to a user without the permission.
/// Runs the real pipeline as an officer (no delete permissions) and a supervisor (who holds them).
/// </summary>
public sealed class DeletedRecordVisibilityTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);

    [Fact]
    public async Task A_deleted_incident_and_everything_on_it_are_not_found_without_incident_delete()
    {
        var (incidentId, recordNumber) = await DeletedIncidentWithChildrenAsync();

        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(recordNumber)));
        Assert.Empty(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId)));
        Assert.Empty(await Send(new GetChargesByIncidentQuery(incidentId)));
        Assert.Empty(await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId)));
        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Empty(persons.People);
        Assert.Empty(await Send(new GetArrestsByIncidentQuery(incidentId)));
        Assert.Null(await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, recordNumber)));
        Assert.DoesNotContain((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incidentId);
        Assert.Equal(0, (await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-7)))).NewIncidents);
        // The deleted list is for those who can restore.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetDeletedIncidentsQuery(JurisdictionId)));

        ActWith(Supervisor);
        var seen = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.True(seen!.IsDeleted);
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(recordNumber)));
        Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId)));
        Assert.Single(await Send(new GetChargesByIncidentQuery(incidentId)));
        Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Contains(await Send(new GetDeletedIncidentsQuery(JurisdictionId)), i => i.Id == incidentId);
    }

    [Fact]
    public async Task A_live_report_naming_a_deleted_name_keeps_the_person_but_not_the_deleted_records_number()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("DELETED", "DANA", new DateTime(1985, 3, 3));
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, victim));
        long nameNumber;
        await using (var db = CreateDb())
            nameNumber = await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
        await Send(new SoftDeleteNameCommand(nameId));

        ActWith(Officer);
        var person = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.True(person.NameRecordDeleted);
        Assert.Null(person.NameRecordNumber);
        Assert.Null(person.Snapshot?.SourceNameRecordNumber);
        Assert.Equal("DELETED, DANA", person.Snapshot?.DisplayName); // the report's own copy
        // The deleted name's own list of reports is not found.
        Assert.Empty(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));

        ActWith(Supervisor);
        person = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
        Assert.Equal((true, (long?)nameNumber, (long?)nameNumber), (person.NameRecordDeleted, person.NameRecordNumber, person.Snapshot?.SourceNameRecordNumber));
        Assert.Single(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)));
    }

    [Fact]
    public async Task A_live_arrest_keeps_a_deleted_primary_incident_without_its_number()
    {
        var incidentId = await CreateIncidentAsync(open: false, number: "26-000901");
        long incidentNumber;
        Guid arrestId;
        await using (var db = CreateDb())
        {
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
            var arrest = new Arrest(JurisdictionId, AgencyA, null,
                DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified), "A26-0901", incidentId);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrest.Id, UserA));
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }
        await Send(new SoftDeleteIncidentCommand(incidentId));

        ActWith(Officer);
        var arrestDto = (await Send(new GetArrestByIdQuery(arrestId)))!;
        Assert.Equal(((long?)null, (string?)null), (arrestDto.PrimaryIncidentRecordNumber, arrestDto.PrimaryIncidentNum));
        Assert.Empty(await Send(new GetIncidentsByArrestQuery(arrestId)));

        ActWith(Supervisor);
        arrestDto = (await Send(new GetArrestByIdQuery(arrestId)))!;
        Assert.Equal(incidentNumber, arrestDto.PrimaryIncidentRecordNumber);
        Assert.Single(await Send(new GetIncidentsByArrestQuery(arrestId)));
    }

    [Fact]
    public async Task A_case_follows_its_deleted_incident()
    {
        var incidentId = await CreateIncidentAsync(number: "26-000902");
        var caseId = await Send(new OpenCaseCommand(incidentId));
        long incidentNumber;
        await using (var db = CreateDb())
        {
            // Only a draft can be deleted now; a case on an incident deleted before that rule, or by maintenance, still
            // follows it.
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incidentNumber = incident.RecordNumber;
            incident.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        ActWith(RolePermissions.For(RoleNames.Investigator));
        Assert.Null(await Send(new GetCaseByIncidentQuery(incidentNumber)));
        Assert.Null(await Send(new GetCaseFilingsQuery(caseId)));

        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetCaseByIncidentQuery(incidentNumber)));
        Assert.NotNull(await Send(new GetCaseFilingsQuery(caseId)));
    }

    [Fact]
    public async Task The_audit_trail_keeps_a_deleted_incidents_rows_but_names_and_links_it_only_for_holders()
    {
        // D30: the audit trail is never filtered by deletion, but a deleted incident's number and link are withheld from
        // an audit reader without incident.delete, who is told the record was deleted; its number finds nothing for them.
        var (incidentId, recordNumber) = await DeletedIncidentWithChildrenAsync();
        var auditor = new HashSet<string>(Officer) { Permissions.AuditRead };

        ActWith(auditor);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(x => x.AggregateId == incidentId)
            .ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, x => Assert.Equal(((long?)null, (string?)null, true), (x.RecordNumber, x.NavigationUrl, x.RecordDeleted)));
        // Record numbers are per type, so the search may find another type's record of the same number, not this one.
        Assert.DoesNotContain((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: recordNumber, PageSize: 200)))).Items,
            x => x.AggregateId == incidentId);

        ActWith(Supervisor.Append(Permissions.AuditRead).ToHashSet());
        rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(x => x.AggregateId == incidentId)
            .ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, x => Assert.Equal(((long?)recordNumber, $"/incidents/{recordNumber}", true), (x.RecordNumber, x.NavigationUrl, x.RecordDeleted)));
        Assert.Contains((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: recordNumber, PageSize: 200)))).Items,
            x => x.AggregateId == incidentId);

        // Its text goes with its number: a search of the messages finds its rows for the holder, and never for the auditor,
        // whom the page tells only that the record was deleted (roadmap 1.4 PR 6b2).
        GetJurisdictionAuditLogsQuery ByMessage(string text) => new(new AuditLogSearchRequest(
            SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200));
        foreach (var row in rows)
            Assert.Contains((await Send(ByMessage(row.Message))).Items, x => x.Id == row.Id);
        ActWith(auditor);
        foreach (var row in rows)
            Assert.DoesNotContain((await Send(ByMessage(row.Message))).Items, x => x.Id == row.Id);
    }

    [Fact]
    public async Task A_deleted_incidents_number_and_text_are_withheld_from_rows_that_name_it_by_number_too()
    {
        // D30 with D17: an access row may name its incident by number only, so it never links; a deleted incident's
        // number, and the row's text, are withheld from it too, and the number's search finds none of them.
        var (_, recordNumber) = await DeletedIncidentWithChildrenAsync();
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(recordNumber))); // read by number, as its page does

        ActWith(Supervisor.Append(Permissions.AuditRead).ToHashSet());
        var byNumber = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(x => x.RecordType == "Incident" && x.AggregateId == Guid.Empty && x.RecordNumber == recordNumber)
            .Select(x => x.Id)
            .ToHashSet();
        Assert.NotEmpty(byNumber);

        ActWith(new HashSet<string>(Officer) { Permissions.AuditRead });
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(x => byNumber.Contains(x.Id))
            .ToList();
        Assert.Equal(byNumber.Count, rows.Count);
        Assert.All(rows, x =>
        {
            Assert.Equal(((long?)null, (string?)null, true), (x.RecordNumber, x.NavigationUrl, x.RecordDeleted));
            Assert.Equal(AuditLogQueryExecutor.WithheldMessage, x.Message);
            Assert.Empty(x.Payload);
        });
        Assert.DoesNotContain((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: recordNumber, PageSize: 200)))).Items,
            x => byNumber.Contains(x.Id));
    }

    /// <summary>A draft incident with a narrative, a charge and a person on it, then deleted.</summary>
    private async Task<(Guid IncidentId, long RecordNumber)> DeletedIncidentWithChildrenAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false, number: "26-000900");
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", "Window broken."));
        var nameId = await CreateNameAsync("WITNESS", "WREN", new DateTime(1990, 5, 5));
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, witness));

        long recordNumber;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "CRIMINAL MISCHIEF", "Vandalism", "A", "Property", "290",
                OffenseLevel.ClassCMisdemeanor, isCitationEligible: true, "PC", "28.03");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            await Send(new LinkChargeToIncidentCommand(incidentId, charge.Id));
            recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        }

        await Send(new SoftDeleteIncidentCommand(incidentId));
        return (incidentId, recordNumber);
    }
}
