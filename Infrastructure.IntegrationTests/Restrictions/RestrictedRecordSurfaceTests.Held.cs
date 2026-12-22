using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.20, D29 (PR 4c): a record held for a court order, on the same surfaces. Neither its author, a contributor, a holder of
/// every other restricted permission nor its assignee sees it anywhere; whoever carries court orders out sees what they saw before.
/// </summary>
public sealed partial class RestrictedRecordSurfaceTests
{
    private void AlsoCarriesOrdersOut() => ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.CourtOrderCarryOut });

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task A_report_held_for_a_court_order_shows_on_no_surface_but_to_those_who_carry_orders_out(Reader reader, bool qualifiesOtherwise)
    {
        var report = await ReportAsync();
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, report.IncidentId);

        ActAsReader(reader);
        AssertEverywhere(await IncidentSurfacesAsync(report), false, reader);

        // The mark opens to them; what else the report carries still needs its own permission or part.
        AlsoCarriesOrdersOut();
        AssertEverywhere(await IncidentSurfacesAsync(report), qualifiesOtherwise, reader);
    }

    [Theory]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Holder)]
    public async Task An_arrest_held_for_a_court_order_is_hidden_while_its_report_stays(Reader reader)
    {
        var report = await ReportAsync();
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, report.ArrestId);

        ActAsReader(reader);
        AssertEverywhere(await ArrestSurfacesAsync(report), false, reader);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));

        AlsoCarriesOrdersOut();
        AssertEverywhere(await ArrestSurfacesAsync(report), true, reader);
    }

    [Theory]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Holder)]
    public async Task A_case_held_for_a_court_order_is_hidden_while_its_report_stays(Reader reader)
    {
        var report = await ReportAsync();
        await HoldForCourtOrderAsync(CourtOrders.CaseRecord, report.CaseId);

        async Task<IReadOnlyDictionary<string, bool>> SurfacesAsync() => new Dictionary<string, bool>
        {
            ["case by id"] = await Send(new GetCaseByIdQuery(report.CaseId)) is not null,
            ["case by incident"] = await Send(new GetCaseByIncidentQuery(report.IncidentNumber)) is not null,
            ["cases queue"] = (await Send(new GetCasesQuery(CaseQueue.Open))).Any(c => c.Id == report.CaseId),
        };

        ActAsReader(reader);
        AssertEverywhere(await SurfacesAsync(), false, reader);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(report.ArrestId)));

        AlsoCarriesOrdersOut();
        AssertEverywhere(await SurfacesAsync(), true, reader);
    }

    [Fact]
    public async Task A_citation_held_for_a_court_order_is_hidden_from_the_officer_who_wrote_it()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var number = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        Guid id;
        await using (var db = CreateDb())
            id = await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();

        async Task<IReadOnlyDictionary<string, bool>> SurfacesAsync() => new Dictionary<string, bool>
        {
            ["citation by id"] = await Send(new GetCitationByIdQuery(id)) is not null,
            ["citation by number"] = await Send(new GetCitationByRecordNumberQuery(number)) is not null,
            ["citation list"] = (await Send(new GetCitationsPageQuery())) is { TotalCount: 1 } page && page.Items.Any(c => c.Id == id),
        };
        AssertEverywhere(await SurfacesAsync(), true, Reader.Author);

        await HoldForCourtOrderAsync(RestrictableRecordTypes.Citation, id);
        AssertEverywhere(await SurfacesAsync(), false, Reader.Author);

        AlsoCarriesOrdersOut();
        AssertEverywhere(await SurfacesAsync(), true, Reader.Author);
    }
}
