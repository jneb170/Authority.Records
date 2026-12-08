using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Citations.Commands.RestoreCitation;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Roadmap 1.3, D30: deleting a draft arrest or citation keeps its link to the incident, so a restore brings it back,
/// but meanwhile it does not count on the live incident (the list and the incident's own counts, as projected and as
/// rebuilt) and is not an arrest the incident's case can be cleared by.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task A_deleted_draft_arrest_or_citation_leaves_its_incidents_counts_and_clears_nothing_until_restored()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var (arrestId, citationId) = await LinkDraftArrestAndCitationAsync(incident);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await AssertLinkedCountsAsync(incident, arrests: 1, citations: 1);

        await Send(new SoftDeleteArrestCommand(arrestId));
        await Send(new SoftDeleteCitationCommand(citationId));

        // The links stay; the deleted records do not count, for the supervisor who may restore them too.
        await using (var db = CreateDb())
        {
            Assert.True(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
            Assert.True(await db.IncidentCitationLinks.AnyAsync(l => l.CitationId == citationId));
        }
        await AssertLinkedCountsAsync(incident, arrests: 0, citations: 0);
        Assert.False((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.IncidentHasLinkedArrest);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested")));
        Assert.Equal("case.close.no-arrest", refused.Code);

        // A replayed event changes nothing (the counts are set from the links, not stepped).
        await Publish(new Modules.Records.Domain.DomainEvents.ArrestSoftDeletedDomainEvent(arrestId, Sergeant));
        await AssertLinkedCountsAsync(incident, arrests: 0, citations: 0);

        // The rebuild counts live records only.
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await AssertLinkedCountsAsync(incident, arrests: 0, citations: 0);

        // Restored, they count again, as projected and as rebuilt.
        await Send(new RestoreArrestCommand(arrestId));
        await Send(new RestoreCitationCommand(citationId));
        await AssertLinkedCountsAsync(incident, arrests: 1, citations: 1);
        Assert.True((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.IncidentHasLinkedArrest);

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await AssertLinkedCountsAsync(incident, arrests: 1, citations: 1);

        await Send(new CloseCaseCommand(caseId, CaseDispositions.ClearedByArrest, "Arrested"));
    }

    private async Task Publish(INotification notification)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(notification);
    }

    /// <summary>The counts on the incident list and on the incident itself.</summary>
    private async Task AssertLinkedCountsAsync(Incident incident, int arrests, int citations)
    {
        var listed = Assert.Single((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incident.Id);
        Assert.Equal(((int?)arrests, (int?)citations), (listed.ArrestCount, listed.CitationCount));

        var dto = (await Send(new GetIncidentByIdQuery(incident.Id)))!;
        Assert.Equal(((int?)arrests, (int?)citations), (dto.ArrestCount, dto.CitationCount));
    }

    /// <summary>A draft arrest of a new person and a draft citation, linked to the incident.</summary>
    private async Task<(Guid ArrestId, Guid CitationId)> LinkDraftArrestAndCitationAsync(Incident incident)
    {
        await using var db = CreateDb();
        var suspect = new Name(JurisdictionId, AgencyA, NameTypes.Person, "QUINN", "ROWAN", null, null, null,
            new DateTime(1991, 6, 3), null, null, 70, 180, null, null, null, null, null, null, null, true, null);
        db.Names.Add(suspect);
        var arrest = new Arrest(JurisdictionId, AgencyA, suspect.Id, DateTime.UtcNow.AddDays(-1), "A26-0303", incident.Id);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-0303");
        db.Arrests.Add(arrest);
        db.Citations.Add(citation);
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, ReportingOfficer));
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident.Id, citation.Id, ReportingOfficer));
        await db.SaveChangesAsync();
        return (arrest.Id, citation.Id);
    }
}
