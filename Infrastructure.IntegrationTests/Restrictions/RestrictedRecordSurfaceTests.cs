using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Common.Queries.GetDashboardCounts;
using Modules.Records.Application.Common.Queries.GetRecentActivity;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, "Where it is enforced" (PR 4b, second part): each surface a juvenile report could show on, as each of the
/// four kinds of reader the specification names. An officer who took no part sees it nowhere: not by id or number, not
/// in a list or its count, a search, a person's or the incident's related records, the dashboard, recent activity, the
/// cases queue, nor after a rebuild. Its author, a contributor (who saved it before it became Juvenile) and a holder of
/// <c>restricted.juvenile</c> see it everywhere. The arrest of the juvenile is a record of its own: the contributor to
/// the incident took no part in it, so for them it is hidden as for the outsider, while its incident stays visible.
/// </summary>
public sealed class RestrictedRecordSurfaceTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Contributor = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    public enum Reader { Outsider, Author, Contributor, Holder }

    private sealed record Report(
        Guid IncidentId, long IncidentNumber, string IncidentNum, Guid ArrestId, long ArrestNumber, Guid JuvenileNameId, Guid CaseId);

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    /// <summary>
    /// UserA's report: a contributor links an adult witness while it is unrestricted, then UserA links a juvenile suspect
    /// (the report becomes Juvenile), writes a narrative, arrests the suspect on the report, and an administrator opens
    /// its case.
    /// </summary>
    private async Task<Report> ReportAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentNum = "26-" + Random.Shared.Next(100000, 999999);
        var incidentId = await CreateIncidentAsync(number: incidentNum);

        ActAs(Contributor, AgencyA);
        var witness = await CreateNameAsync("ADULT", "WIT" + Guid.NewGuid().ToString("N")[..6], YearsAgo(40));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, witness,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        ActAs(UserA, AgencyA);
        var juvenile = await CreateNameAsync("YOUNG", "KID" + Guid.NewGuid().ToString("N")[..6], YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Report", "The suspect was found at the scene."));
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1);
        var arrestNumber = await Send(new CreateArrestCommand(juvenile, arrestedAt, [], "AR-" + Random.Shared.Next(100000, 999999), incidentId));
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));

        await using var db = CreateDb();
        Assert.Equal(2, await db.RestrictedRecords.CountAsync(r => r.Restrictions == (int)RecordRestrictions.Juvenile));
        return new Report(
            incidentId,
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync(),
            incidentNum,
            await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync(),
            arrestNumber,
            juvenile,
            caseId);
    }

    private void ActAsReader(Reader reader)
    {
        switch (reader)
        {
            case Reader.Outsider: ActAs(Outsider, AgencyA); ActWith(Officer); break;
            case Reader.Author: ActAs(UserA, AgencyA); ActWith(Officer); break;
            case Reader.Contributor: ActAs(Contributor, AgencyA); ActWith(Officer); break;
            case Reader.Holder: ActAs(Holder, AgencyA); ActWith(Supervisor); break;
        }
    }

    /// <summary>Every incident surface, each answering whether it showed the report (or its case) to the reader.</summary>
    private async Task<IReadOnlyDictionary<string, bool>> IncidentSurfacesAsync(Report report)
    {
        var page = (await Send(new GetIncidentsPageQuery())).Page;
        var search = (await Send(new SearchIncidentsQuery(report.IncidentNum))).Page;
        var counts = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-1)));
        var cases = await Send(new GetCasesQuery(CaseQueue.Open));
        var relationships = await Send(new GetRecordRelationshipsQuery("Incident", report.IncidentNumber));
        var recent = await Send(new GetRecentActivityQuery(Acting.UserId, JurisdictionId, IncludeAllUsers: true));

        return new Dictionary<string, bool>
        {
            ["incident by id"] = await Send(new GetIncidentByIdQuery(report.IncidentId)) is not null,
            ["incident by number"] = await Send(new GetIncidentByRecordNumberQuery(report.IncidentNumber)) is not null,
            ["incident list"] = page.Items.Any(i => i.Id == report.IncidentId),
            // The count and the pager agree with what the list shows: a hidden report is not counted.
            ["incident list count"] = page.TotalCount == 1,
            ["incident search"] = search.Items.Any(i => i.Id == report.IncidentId),
            ["incident search count"] = search.TotalCount == 1,
            ["dashboard count"] = counts.NewIncidents == 1,
            ["recent activity"] = recent.Any(r => r.RecordId == report.IncidentId),
            ["relationships"] = relationships is not null,
            ["report persons"] = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People.Count > 0,
            ["involvements of the report"] = (await Send(new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).Count > 0,
            ["the juvenile's involvements"] = (await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, report.JuvenileNameId)))
                .Any(i => i.OwnerId == report.IncidentId),
            ["narratives"] = (await Send(new GetNarrativesByOwnerQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).Count > 0,
            ["case by id"] = await Send(new GetCaseByIdQuery(report.CaseId)) is not null,
            ["case by incident"] = await Send(new GetCaseByIncidentQuery(report.IncidentNumber)) is not null,
            ["cases queue"] = cases.Any(c => c.Id == report.CaseId),
        };
    }

    /// <summary>Every surface of the juvenile's arrest, a record of its own.</summary>
    private async Task<IReadOnlyDictionary<string, bool>> ArrestSurfacesAsync(Report report)
    {
        var page = await Send(new GetArrestsPageQuery());
        var counts = await Send(new GetDashboardCountsQuery(DateTime.UtcNow.AddDays(-1)));
        return new Dictionary<string, bool>
        {
            ["arrest by id"] = await Send(new GetArrestByIdQuery(report.ArrestId)) is not null,
            ["arrest by number"] = await Send(new GetArrestByRecordNumberQuery(report.ArrestNumber)) is not null,
            ["arrest list"] = page.Items.Any(a => a.Id == report.ArrestId),
            ["arrest list count"] = page.TotalCount == 1,
            ["dashboard arrest count"] = counts.NewArrests == 1,
            ["arrest's incidents"] = (await Send(new GetIncidentsByArrestQuery(report.ArrestId))).Count > 0,
            ["the incident's arrests"] = (await Send(new GetArrestsByIncidentQuery(report.IncidentId))).Any(a => a.Id == report.ArrestId),
            ["the juvenile's name links"] = await NameLinksShowAsync(report),
        };
    }

    /// <summary>The name's links (the merge screen's), read with <c>name.merge</c> added to the reader's permissions.</summary>
    private async Task<bool> NameLinksShowAsync(Report report)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? Supervisor) { Permissions.NameMerge });
        try
        {
            return (await Send(new GetNameLinksQuery(report.JuvenileNameId))).Any(l => l.RecordId == report.ArrestId);
        }
        finally
        {
            ActWith(held);
        }
    }

    private static void AssertEverywhere(IReadOnlyDictionary<string, bool> surfaces, bool expected, Reader reader)
    {
        var wrong = surfaces.Where(s => s.Value != expected).Select(s => s.Key).ToList();
        Assert.True(wrong.Count == 0,
            $"{reader} should {(expected ? "" : "not ")}see the record on: {string.Join(", ", wrong)}");
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task A_juvenile_report_shows_on_every_surface_only_to_those_who_qualify(Reader reader, bool sees)
    {
        var report = await ReportAsync();

        ActAsReader(reader);
        AssertEverywhere(await IncidentSurfacesAsync(report), sees, reader);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, false)]
    [InlineData(Reader.Holder, true)]
    public async Task The_juvenile_arrest_shows_only_to_those_who_qualify_for_it_and_not_to_a_contributor_to_its_incident(Reader reader, bool sees)
    {
        var report = await ReportAsync();

        ActAsReader(reader);
        var surfaces = await ArrestSurfacesAsync(report);
        if (reader == Reader.Contributor)
        {
            // The contributor still sees the incident, so the arrest's incident list would show it, were the arrest visible.
            Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));
        }
        AssertEverywhere(surfaces, sees, reader);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_surfaces_answer_the_same_after_a_rebuild_by_an_administrator_who_does_not_qualify(Reader reader, bool sees)
    {
        var report = await ReportAsync();
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.AdminMaintenance });
        await Send(new RebuildReadModelsCommand());

        ActAsReader(reader);
        AssertEverywhere(await IncidentSurfacesAsync(report), sees, reader);
    }
}
