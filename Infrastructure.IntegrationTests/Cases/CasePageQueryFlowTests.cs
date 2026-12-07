using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetCasesPage;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// The case queries 1.25 slice D adds: a queue a page at a time, in the order the Cases page lists it, and a case by its
/// own id, read as the case on its incident is.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task A_queue_read_a_page_at_a_time_is_the_page_list_in_the_same_order()
    {
        var incidents = new List<Modules.Records.Domain.Entities.Incident>();
        for (var i = 0; i < 3; i++)
            incidents.Add(await CreateOpenIncidentAsync(author: ReportingOfficer));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        // The database orders (Unassigned, Open, All) and the one sorted after loading (Screening) page the same way.
        foreach (var queue in new[] { CaseQueue.Unassigned, CaseQueue.Open, CaseQueue.All, CaseQueue.Screening })
        {
            var listed = (await Send(new GetCasesQuery(queue))).Select(c => c.Id).ToList();
            Assert.Equal(3, listed.Count);

            var paged = new List<Guid>();
            for (var page = 1; page <= 2; page++)
            {
                var result = await Send(new GetCasesPageQuery(queue, PageNumber: page, PageSize: 2));
                Assert.Equal((3, page), (result.TotalCount, result.PageNumber));
                paged.AddRange(result.Items.Select(c => c.Id));
            }
            Assert.Equal(listed, paged);

            // A page past the last reads the last.
            Assert.Equal(2, (await Send(new GetCasesPageQuery(queue, PageNumber: 5, PageSize: 2))).PageNumber);
        }
    }

    [Fact]
    public async Task A_case_by_its_own_id_is_the_case_on_its_incident()
    {
        var incident = await CreateOpenIncidentAsync(author: ReportingOfficer);
        var caseId = await CaseIdAsync(incident.Id);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var byIncident = await Send(new GetCaseByIncidentQuery(incident.RecordNumber));
        var byId = await Send(new GetCaseByIdQuery(caseId));
        Assert.NotNull(byId);
        Assert.Equal(caseId, byId.Summary.Id);
        // Serialized, so every nested list and value is compared; "today" and the ages are the same within one test run.
        Assert.Equal(JsonSerializer.Serialize(byIncident), JsonSerializer.Serialize(byId));

        Assert.Null(await Send(new GetCaseByIdQuery(Guid.NewGuid())));
        ActAs(Guid.NewGuid(), AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Null(await Send(new GetCaseByIdQuery(caseId)));
    }
}
