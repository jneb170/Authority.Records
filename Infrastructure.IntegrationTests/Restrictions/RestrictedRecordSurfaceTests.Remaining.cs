using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Common.Queries.GetMapMarkers;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c (second part): the surfaces PR 4b's tests left, each as the same four readers (an officer who took
/// no part, the author, a contributor and a holder of <c>restricted.juvenile</c>): the map's markers, the photos of an
/// arrest, the caseload and "my tasks", a case's filings and the filing packet, and the lock takeover notice.
/// </summary>
public sealed partial class RestrictedRecordSurfaceTests
{
    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid Taker = Guid.NewGuid();

    /// <summary>Everyone can hold cases here: the harness's directory lists nobody, and a case needs an investigator.</summary>
    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<ICaseAssigneeDirectory>(new AnyoneCanHoldCases());

    private sealed class AnyoneCanHoldCases : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    /// <summary>Runs <paramref name="read"/> with <paramref name="permission"/> added to what the reader holds, as the merge preview does.</summary>
    private async Task<T> WithAsync<T>(string permission, Func<Task<T>> read)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? Supervisor) { permission });
        try
        {
            return await read();
        }
        finally
        {
            ActWith(held);
        }
    }

    // ---- Map markers ------------------------------------------------------------------------------------------------

    /// <summary>The juvenile report and its arrest, both placed on the map (a location with coordinates).</summary>
    private async Task<Report> ReportOnTheMapAsync()
    {
        var report = await ReportAsync();
        Guid locationId;
        await using (var db = CreateDb())
        {
            var location = new Location(JurisdictionId, "Elm St", "Austin", streetNumber: "200", coordinates: "30.2672,-97.7431");
            db.Locations.Add(location);
            await db.SaveChangesAsync();
            locationId = location.Id;
        }

        // The author places both (UserA holds a grant on each).
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await Send(new AcquireArrestLockCommand(report.ArrestId));
        await using (var db = CreateDb())
        {
            var context = new UserModificationContext(UserA);
            (await db.Incidents.SingleAsync(i => i.Id == report.IncidentId)).SetLocation(locationId, context);
            (await db.Arrests.SingleAsync(a => a.Id == report.ArrestId)).SetLocation(locationId, context);
            await db.SaveChangesAsync();
        }
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        await Send(new ReleaseArrestLockCommand(report.ArrestId));
        return report;
    }

    [Theory]
    [InlineData(Reader.Outsider, false, false)]
    [InlineData(Reader.Author, true, true)]
    [InlineData(Reader.Contributor, true, false)] // the contributor to the incident took no part in the arrest
    [InlineData(Reader.Holder, true, true)]
    public async Task The_map_shows_a_juvenile_reports_marker_only_to_those_who_qualify(Reader reader, bool seesIncident, bool seesArrest)
    {
        var report = await ReportOnTheMapAsync();

        ActAsReader(reader);
        var markers = await Send(new GetMapMarkersQuery(JurisdictionId, null));

        Assert.Equal(seesIncident, markers.Any(m => m.RecordType == "Incident" && m.RecordId == report.IncidentId));
        Assert.Equal(seesArrest, markers.Any(m => m.RecordType == "Arrest" && m.RecordId == report.ArrestId));
        if (!seesIncident && !seesArrest)
            Assert.Empty(markers);
    }

    // ---- Mugshots by owner ------------------------------------------------------------------------------------------

    /// <summary>
    /// A photo of the juvenile's arrest, attached by the author. (A photo of the juvenile's name is not tested: the name
    /// index is shared, and juvenile-only names are D15's, still open.)
    /// </summary>
    private async Task<Report> ReportWithArrestPhotoAsync()
    {
        var report = await ReportAsync();
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
        await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, report.ArrestId, "booking.png", "image/png", png, MakePrimary: true));
        return report;
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, false)] // the arrest is a record of its own; the contributor to its incident took no part
    [InlineData(Reader.Holder, true)]
    public async Task The_photos_of_a_juvenile_arrest_show_only_to_those_who_qualify_for_the_arrest(Reader reader, bool sees)
    {
        var report = await ReportWithArrestPhotoAsync();

        ActAsReader(reader);
        var photos = await Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Arrest, report.ArrestId));

        Assert.Equal(sees, photos.Count > 0);
    }

    // ---- Cases: caseload, my tasks, filings and the packet ------------------------------------------------------------

    private sealed record CaseReport(Report Report, Guid FilingId, IReadOnlyDictionary<Guid, Guid> TaskByUser);

    /// <summary>
    /// The juvenile report's case, assigned to a detective (who took no other part), with a filing against the juvenile
    /// (started by a supervisor) and an open task for each of <paramref name="taskAssignees"/>.
    /// </summary>
    private async Task<CaseReport> ReportWithCaseWorkAsync(params Guid[] taskAssignees)
    {
        var report = await ReportAsync();
        ActAs(UserA, AgencyA);
        ActWith(null); // an administrator, as OpenCaseCommand was sent in ReportAsync
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.FilingChecklistItem));
        await Send(new AssignCaseCommand(report.CaseId, Detective, null, null));

        var tasks = new Dictionary<Guid, Guid>();
        foreach (var user in taskAssignees)
            tasks[user] = await Send(new AssignCaseTaskCommand(
                report.CaseId, "WitnessInterview", "Canvass the street.", user, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7)));

        Guid officeId, chargeId;
        await using (var db = CreateDb())
        {
            officeId = await db.PicklistItems
                .Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney")
                .Select(p => p.Id).SingleAsync();
            chargeId = await db.Charges.Where(c => c.AgencyId == AgencyA).Select(c => c.Id).SingleAsync();
        }

        // A supervisor starts the filing against the juvenile; the packet then carries the incident and its people.
        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        var filingId = await Send(new StartCaseFilingCommand(
            report.CaseId, report.JuvenileNameId, null, officeId, CaseFilings.InCustody, [new FilingChargeInput(chargeId, 1)]));
        return new CaseReport(report, filingId, tasks);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_caseload_counts_the_case_of_a_juvenile_report_only_for_those_who_qualify(Reader reader, bool sees)
    {
        await ReportWithCaseWorkAsync();

        // The caseload is the supervisors' (case.supervise), so the officer readers are read with it added: the question
        // is what the count shows them, not whether they may open the page.
        ActAsReader(reader);
        var rows = await WithAsync(Permissions.CaseSupervise, () => Send(new GetCaseloadQuery()));

        Assert.Equal(sees ? 1 : 0, rows.Sum(r => r.Total));
        Assert.Equal(sees, rows.Any(r => r.InvestigatorUserId == Detective && r.Total > 0));
    }

    [Theory]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Contributor)]
    [InlineData(Reader.Holder)]
    public async Task My_tasks_lists_a_task_on_the_case_of_a_juvenile_report_for_those_who_qualify(Reader reader)
    {
        var user = reader switch { Reader.Author => UserA, Reader.Contributor => Contributor, _ => Holder };
        var s = await ReportWithCaseWorkAsync(user);

        ActAsReader(reader);
        var tasks = await Send(new GetMyCaseTasksQuery());

        var task = Assert.Single(tasks);
        Assert.Equal(s.TaskByUser[user], task.Task.Id);
        Assert.Equal(s.Report.IncidentNumber, task.IncidentRecordNumber);
    }

    /// <summary>
    /// "My tasks" shows only the signed-in user's own open tasks, and whoever holds one is given a grant on the incident
    /// for as long as it is open (a canvass handed to a patrol officer), so an officer who took no part never has a task
    /// there to be refused; the officer reader cannot be tested as the other three are. What is tested is the end of that
    /// grant: the officer's task shows while it is open and, once it is cancelled, neither it nor the case does.
    /// </summary>
    [Fact]
    public async Task An_officer_who_took_no_part_sees_the_case_of_a_juvenile_report_in_my_tasks_only_while_a_task_is_open()
    {
        var s = await ReportWithCaseWorkAsync(Outsider);
        ActAsReader(Reader.Outsider);
        Assert.Single(await Send(new GetMyCaseTasksQuery()));

        ActAs(UserA, AgencyA);
        ActWith(null);
        await Send(new CancelCaseTaskCommand(s.TaskByUser[Outsider], "The street was canvassed already."));

        ActAsReader(Reader.Outsider);
        Assert.Empty(await Send(new GetMyCaseTasksQuery()));
        Assert.Null(await Send(new GetCaseByIdQuery(s.Report.CaseId)));
        Assert.DoesNotContain(await Send(new GetCasesQuery(CaseQueue.Open)), c => c.Id == s.Report.CaseId);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_filings_of_the_case_of_a_juvenile_report_show_only_to_those_who_qualify(Reader reader, bool sees)
    {
        var s = await ReportWithCaseWorkAsync();

        ActAsReader(reader);
        var filings = await Send(new GetCaseFilingsQuery(s.Report.CaseId));

        if (!sees)
        {
            Assert.Null(filings);
            return;
        }
        Assert.NotNull(filings);
        Assert.Equal(s.FilingId, Assert.Single(filings.Filings).Id);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_filing_packet_of_the_case_of_a_juvenile_report_is_given_only_to_those_who_qualify(Reader reader, bool sees)
    {
        var s = await ReportWithCaseWorkAsync();

        // Packets are for the case's investigator and supervisors (case.supervise), so the officer readers are read with
        // it added: what decides is whether the filing is theirs to see.
        ActAsReader(reader);
        if (!sees)
        {
            // "Filing not found", not "only the investigator or a supervisor can print this" (UnauthorizedAccessException):
            // that answer would tell an officer a filing on a restricted report exists.
            var refused = await WithAsync(Permissions.CaseSupervise, () =>
                Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketCommand(s.FilingId, null))));
            Assert.Equal("Filing not found.", refused.Message);
            return;
        }

        var packet = await WithAsync(Permissions.CaseSupervise, () => Send(new ExportFilingPacketCommand(s.FilingId, null)));
        Assert.Equal(s.Report.IncidentNumber, packet.IncidentRecordNumber);
    }

    // ---- Lock takeover notice -----------------------------------------------------------------------------------------

    /// <summary>
    /// A report whose lock <paramref name="former"/> held and a supervisor took over (the audit trail then names them as the
    /// previous holder), and which became Juvenile afterwards: UserA links the juvenile suspect. Taking a lock only is not
    /// a contribution, so an officer who held it is still one who took no part.
    /// </summary>
    private async Task<Guid> ReportWhoseLockWasTakenFromAsync(Reader former)
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentNum = "26-" + Random.Shared.Next(100000, 999999);
        var incidentId = await CreateIncidentWithCfsAsync(incidentNum, Cfs(incidentNum));

        if (former == Reader.Contributor)
        {
            ActAsReader(Reader.Contributor);
            var witness = await CreateNameAsync("ADULT", "WIT" + Guid.NewGuid().ToString("N")[..6], YearsAgo(40));
            await Send(new LinkNameInvolvementCommand(
                InvolvementOwnerTypes.Incident, incidentId, witness, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        }

        ActAsReader(former);
        await Send(new AcquireIncidentLockCommand(incidentId));

        ActAs(Taker, AgencyA);
        ActInRole(RoleNames.Supervisor);
        await Send(new TakeOverIncidentLockCommand(incidentId, "Officer went off shift with the report open"));
        await Send(new ReleaseIncidentLockCommand(incidentId));
        ActWith(null);

        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var juvenile = await CreateNameAsync("YOUNG", "KID" + Guid.NewGuid().ToString("N")[..6], YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, juvenile, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

        await using var db = CreateDb();
        Assert.Equal(1, await db.RestrictedRecords.CountAsync(r => r.RecordId == incidentId && r.Restrictions == (int)RecordRestrictions.Juvenile));
        return incidentId;
    }

    [Theory]
    // A user whose lock was taken before the report became Juvenile is not told who took it, when or why (the reason is free text).
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_lock_takeover_notice_of_a_juvenile_report_answers_only_those_who_qualify(Reader reader, bool sees)
    {
        var incidentId = await ReportWhoseLockWasTakenFromAsync(reader);

        // The reader is the one the lock was taken from, so only the record's visibility decides the answer.
        ActAsReader(reader);
        var notice = await Send(new GetLockTakeoverNoticeQuery(incidentId));

        if (!sees)
        {
            Assert.Null(notice);
            return;
        }
        Assert.NotNull(notice);
        Assert.Equal(Taker, notice.TakenByUserId);
    }
    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Holder, true)]
    public async Task The_lock_takeover_notice_on_a_narrative_of_a_juvenile_report_answers_only_those_who_qualify(Reader reader, bool sees)
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentNum = "26-" + Random.Shared.Next(100000, 999999);
        var incidentId = await CreateIncidentWithCfsAsync(incidentNum, Cfs(incidentNum));
        var number = await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Report", "Text."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();

        // The reader's narrative lock is taken over, and only then does the report become Juvenile.
        ActAsReader(reader);
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        ActAs(Taker, AgencyA);
        ActInRole(RoleNames.Supervisor);
        await Send(new TakeOverNarrativeLockCommand(narrativeId, "Went off shift"));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));
        ActWith(null);

        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var juvenile = await CreateNameAsync("YOUNG", "KID" + Guid.NewGuid().ToString("N")[..6], YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, juvenile, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

        // A narrative follows the report it is on: no notice for a reader who may not see the report.
        ActAsReader(reader);
        Assert.Equal(sees, await Send(new GetLockTakeoverNoticeQuery(narrativeId)) is not null);
    }
}
