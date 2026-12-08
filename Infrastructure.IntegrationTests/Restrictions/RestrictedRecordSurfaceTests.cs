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
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, "Where it is enforced" (PR 4b, second part): each surface a juvenile report could show on, as each of the
/// four kinds of reader the specification names. An officer who took no part sees it nowhere: not by id or number, not
/// in a list or its count, a search, a person's or the incident's related records, the dashboard, recent activity, the
/// cases queue, nor after a rebuild. Its author, a contributor (who saved it before it became Juvenile) and a holder of
/// <c>restricted.juvenile</c> see it everywhere. The arrest of the juvenile is a record of its own: the contributor to
/// the incident took no part in it, so for them it is hidden as for the outsider, while its incident stays visible.
/// </summary>
public sealed partial class RestrictedRecordSurfaceTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    // A sergeant who also supervises cases: the default role set (1.3 PR 6) moved case supervision to the investigations
    // supervisor, and the two together hold what the patrol supervisor held before.
    private static readonly IReadOnlySet<string> Supervisor =
        RolePermissions.For(RoleNames.Supervisor).Union(RolePermissions.For(RoleNames.InvestigationsSupervisor)).ToHashSet(StringComparer.Ordinal);
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Contributor = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    public enum Reader { Outsider, Author, Contributor, Holder }

    private sealed record Report(
        Guid IncidentId, long IncidentNumber, string IncidentNum, Guid ArrestId, long ArrestNumber, Guid JuvenileNameId, Guid CaseId,
        long JuvenileNameNumber, long DuplicateNameNumber);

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
        var incidentId = await CreateIncidentWithCfsAsync(incidentNum, Cfs(incidentNum));

        ActAs(Contributor, AgencyA);
        var witness = await CreateNameAsync("ADULT", "WIT" + Guid.NewGuid().ToString("N")[..6], YearsAgo(40));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, witness,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        ActAs(UserA, AgencyA);
        var juvenileFirst = "KID" + Guid.NewGuid().ToString("N")[..6];
        var juvenile = await CreateNameAsync("YOUNG", juvenileFirst, YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Report", "The suspect was found at the scene."));
        var chargeId = Guid.Empty;
        await using (var chargeDb = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF HABITATION", "Burglary", "A", "Property", "220",
                OffenseLevel.SecondDegreeFelony, isCitationEligible: false, "PC", "30.02");
            chargeDb.Charges.Add(charge);
            await chargeDb.SaveChangesAsync();
            chargeId = charge.Id;
        }
        await Send(new LinkChargeToIncidentCommand(incidentId, chargeId));
        // The same person entered twice, for the merge preview: the duplicate is on no record.
        var duplicate = await CreateNameAsync("YOUNG", juvenileFirst, YearsAgo(14));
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
            caseId,
            await db.Names.Where(n => n.Id == juvenile).Select(n => n.RecordNumber).SingleAsync(),
            await db.Names.Where(n => n.Id == duplicate).Select(n => n.RecordNumber).SingleAsync());
    }

    private static string Cfs(string incidentNum) => "CFS" + incidentNum;

    /// <summary>An open incident of UserA's, as <see cref="MasterIndexHarness.CreateIncidentAsync"/> makes one, with a CFS number.</summary>
    private async Task<Guid> CreateIncidentWithCfsAsync(string incidentNum, string cfsNum)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails { IncidentNum = incidentNum, Description = "Burglary of a home", LocalNum = string.Empty, CFSNum = cfsNum },
        });
        incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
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
            // The arrest and citation pages' incident picker.
            ["incident picker"] = (await Send(new GetIncidentsByJurisdictionQuery(JurisdictionId))).Any(i => i.Id == report.IncidentId),
            // The duplicate check a new report runs on its CFS number.
            ["duplicate-incident check"] = (await Send(new FindPossibleDuplicateIncidentsQuery(Cfs(report.IncidentNum))))
                .Any(d => d.IncidentId == report.IncidentId),
            ["charges by owner"] = (await Send(new GetChargesByIncidentQuery(report.IncidentId))).Count > 0,
            ["merge preview (involvements)"] = await MergePreviewAsync(report, side => side.Involvements > 0),
        };
    }

    /// <summary>The merge preview of the juvenile and their duplicate, read with <c>name.merge</c> added.</summary>
    private async Task<bool> MergePreviewAsync(Report report, Func<NameMergeSideDto, bool> shows)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? Supervisor) { Permissions.NameMerge });
        try
        {
            // The names are a shared index (D29), but the juvenile's is only a juvenile subject: a reader who may see none of
            // its records does not find it, and the preview is not found (D15, PR 4c fourth part).
            var preview = await Send(new GetNameMergePreviewQuery(report.JuvenileNameNumber, report.DuplicateNameNumber));
            return preview is not null && shows(preview.First);
        }
        finally
        {
            ActWith(held);
        }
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
            ["merge preview (arrests)"] = await MergePreviewAsync(report, side => side.Arrests > 0),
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
