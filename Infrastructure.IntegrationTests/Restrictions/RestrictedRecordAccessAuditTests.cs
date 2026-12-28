using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D22 and D28: every open of a restricted record (by id or number, a print, an export) and every refused
/// attempt at one writes an access row of its own, beside the request's 1.4 row, and an open whose row cannot be written
/// fails. A part of the record (its narratives, charges, people) writes none: one row per look.
/// </summary>
public sealed class RestrictedRecordAccessAuditTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    /// <summary>The coalescing window runs on this clock, so no test depends on how fast its sends land (D18).</summary>
    private readonly ManualClock _clock = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton(new AuditReadCoalescer(_clock));

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    /// <summary>An incident UserA wrote, with a suspect of <paramref name="age"/>: Juvenile when under 17.</summary>
    private async Task<(Guid Id, long Number)> IncidentWithSuspectAsync(int age)
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM" + Guid.NewGuid().ToString("N")[..6], YearsAgo(age));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, suspect));
        await using var db = CreateDb();
        return (incidentId, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync());
    }

    /// <summary>The rows of <paramref name="eventType"/>, once the refusal drain has decided every attempt queued so far (#505).</summary>
    private async Task<List<AuditLogReadModel>> RowsAsync(string eventType)
    {
        await DrainRefusalChecksAsync();
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType == eventType)
            .OrderBy(a => a.OccurredOnUtc)
            .ToListAsync();
    }

    private static JsonElement Payload(AuditLogReadModel row) => JsonDocument.Parse(row.Payload).RootElement;

    [Fact]
    public async Task A_qualified_holder_opening_a_juvenile_report_writes_an_opened_row_naming_the_permission()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(14);

        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));

        var row = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal(incidentId, row.AggregateId);
        Assert.Equal(number, row.RecordNumber);
        Assert.Equal(AuditSubjects.Incident, row.RecordType);
        Assert.Equal(Holder, row.UserId);
        Assert.Equal(AgencyA, row.AgencyId);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal(nameof(GetIncidentByIdQuery), row.RequestName);
        var record = Assert.Single(Payload(row).GetProperty("Records").EnumerateArray());
        Assert.Equal(["Juvenile"], record.GetProperty("Restrictions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([Permissions.RestrictedJuvenile], record.GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()));

        // The request's own 1.4 row is still written, with the same correlation.
        await using var db = CreateDb();
        var view = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.EventType == nameof(GetIncidentByIdQuery) && a.UserId == Holder);
        Assert.Equal(view.CorrelationId, row.CorrelationId);
    }

    [Fact]
    public async Task The_author_opening_their_juvenile_report_by_number_is_recorded_with_their_part()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(15);

        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(number)));

        var row = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal(incidentId, row.AggregateId);
        Assert.Equal(UserA, row.UserId);
        var qualifiedBy = Payload(row).GetProperty("Records")[0].GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains(nameof(RecordAccessReason.Author), qualifiedBy);
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, qualifiedBy);
    }

    /// <summary>
    /// 3.3 D15: opening a report under an order of nondisclosure is recorded with what let the reader in: the agency's setting, by
    /// default, or the permission; and where the agency keeps such reports to the permission, its author is refused like anybody else.
    /// </summary>
    [Fact]
    public async Task Opening_a_report_under_an_order_of_nondisclosure_is_recorded_with_the_setting_or_the_permission()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(35);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, incidentId);

        async Task<string?> BasisAsync(Guid user, IReadOnlySet<string> permissions)
        {
            ActAs(user, AgencyA);
            ActWith(permissions);
            Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
            var record = Payload((await RowsAsync(IRestrictedRecordAccessLog.Opened)).Last(r => r.UserId == user)).GetProperty("Records")[0];
            Assert.Equal(["Nondisclosed"], record.GetProperty("Restrictions").EnumerateArray().Select(e => e.GetString()));
            return Assert.Single(record.GetProperty("QualifiedBy").EnumerateArray()).GetString();
        }

        Assert.Equal("NondisclosureAccess=AllReaders", await BasisAsync(Outsider, Officer));

        ActAs(UserA, AgencyA);
        ActWith(null);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        Assert.Equal(Permissions.RestrictedNondisclosure, await BasisAsync(Holder, RolePermissions.For(RoleNames.Records)));

        ActAs(UserA, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        var refused = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Equal((incidentId, UserA), (refused.AggregateId, refused.UserId));
    }

    [Fact]
    public async Task Every_refused_attempt_by_id_or_number_writes_a_refused_row_and_is_answered_not_found()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(13);

        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(number)));
        // The same page asking again at once (prerender, then the circuit) is the same look (D28), as its 1.4 row is.
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));

        // One row per attempt, and none is an open.
        var rows = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(incidentId, row.AggregateId);
            Assert.Equal(number, row.RecordNumber);
            Assert.Equal(Outsider, row.UserId);
            Assert.Equal(AuditOutcomes.Denied, row.Outcome);
            Assert.Equal("Warning", row.Severity);
            Assert.Empty(Payload(row).GetProperty("Records")[0].GetProperty("QualifiedBy").EnumerateArray());
        });
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Opened));
    }

    [Fact]
    public async Task An_unrestricted_record_or_an_id_that_does_not_exist_writes_no_row_of_its_own()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(40);

        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetIncidentByIdQuery(Guid.NewGuid())));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(987654321)));

        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Refused));
    }

    [Fact]
    public async Task Another_agencys_restricted_record_is_never_named_in_this_agencys_trail()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(12);

        ActAs(UserB, AgencyB);
        ActWith(Supervisor);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(number)));

        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Opened));
    }

    [Fact]
    public async Task A_part_of_the_record_writes_no_row_and_a_page_opening_its_record_twice_writes_one()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(14);

        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        await Send(new GetNarrativesByOwnerQuery(InvolvementOwnerTypes.Incident, incidentId));
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Opened));

        // Prerender, then the circuit: one look (D28), as the 1.4 row is coalesced (D18).
        await Send(new GetIncidentByIdQuery(incidentId));
        await Send(new GetIncidentByIdQuery(incidentId));
        Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
    }

    [Fact]
    public async Task A_page_opening_its_record_again_after_the_window_writes_a_second_row()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(14);
        ActAs(Holder, AgencyA);
        ActWith(Supervisor);

        await Send(new GetIncidentByIdQuery(incidentId));
        _clock.Advance(AuditReadCoalescer.Window - TimeSpan.FromMilliseconds(1));
        await Send(new GetIncidentByIdQuery(incidentId));
        Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));

        _clock.Advance(AuditReadCoalescer.Window);
        await Send(new GetIncidentByIdQuery(incidentId));
        Assert.Equal(2, (await RowsAsync(IRestrictedRecordAccessLog.Opened)).Count);
    }

    [Fact]
    public async Task A_case_follows_its_incident_whether_opened_by_its_id_or_by_the_incident_number()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(14);
        ActWith(null); // an administrator of the author's agency opens the case; the author keeps their part
        var caseId = await Send(new OpenCaseCommand(incidentId));

        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetCaseByIdQuery(caseId)));
        Assert.NotNull(await Send(new GetCaseByIncidentQuery(number)));

        var rows = await RowsAsync(IRestrictedRecordAccessLog.Opened);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.RecordType == AuditSubjects.Case && r.AggregateId == caseId && r.RecordNumber == null);
        Assert.Contains(rows, r => r.RecordType == AuditSubjects.Incident && r.AggregateId == incidentId);

        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetCaseByIdQuery(caseId)));
        Assert.Null(await Send(new GetCaseByIncidentQuery(number)));
        var refused = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(2, refused.Count);
        Assert.Contains(refused, r => r.RecordType == AuditSubjects.Case && r.AggregateId == caseId && r.RecordNumber == null);
        Assert.Contains(refused, r => r.RecordType == AuditSubjects.Incident && r.AggregateId == incidentId && r.RecordNumber == number);
    }

    [Fact]
    public async Task An_arrest_of_a_juvenile_is_recorded_when_opened()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var nameId = await CreateNameAsync("YOUNG", "PAT", YearsAgo(15));
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1);
        var arrestNumber = await Send(new CreateArrestCommand(nameId, arrestedAt, [], NextIncidentNumber("AR-")));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();

        ActAs(Outsider, AgencyA);
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));
        Assert.Null(await Send(new GetArrestByRecordNumberQuery(arrestNumber)));
        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetArrestByIdQuery(arrestId)));

        var refused = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.Equal((arrestId, (long?)arrestNumber), (r.AggregateId, r.RecordNumber)));
        var opened = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal(AuditSubjects.Arrest, opened.RecordType);
        Assert.Equal(arrestNumber, opened.RecordNumber);
    }

    [Fact]
    public async Task A_citation_restricted_by_a_person_is_recorded_when_refused_and_when_opened()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var number = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        Guid citationId;
        await using (var db = CreateDb())
        {
            citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
            db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Add(new Modules.Records.Domain.Entities.RestrictedRecord(
                citationId, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        ActAs(Outsider, AgencyA);
        Assert.Null(await Send(new GetCitationByIdQuery(citationId)));
        Assert.Null(await Send(new GetCitationByRecordNumberQuery(number)));
        ActAs(Holder, AgencyA);
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetCitationByRecordNumberQuery(number)));

        var refused = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.Equal((AuditSubjects.Citation, citationId, (long?)number), (r.RecordType, r.AggregateId, r.RecordNumber)));
        var opened = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        var record = Payload(opened).GetProperty("Records")[0];
        Assert.Equal(["Sensitive"], record.GetProperty("Restrictions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([Permissions.RestrictedSensitive], record.GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_print_of_a_restricted_record_is_an_open_and_a_refused_print_is_a_refused_attempt()
    {
        var (incidentId, number) = await IncidentWithSuspectAsync(14);

        ActAs(Outsider, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsPrint });
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new PrintIncidentReportCommand(RecordNumber: number)));
        var refused = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Equal(incidentId, refused.AggregateId);
        Assert.Equal(nameof(AuditKind.Print), refused.Category);

        ActAs(Holder, AgencyA);
        ActWith(new HashSet<string>(Supervisor) { Permissions.RecordsPrint });
        Assert.NotNull(await Send(new PrintIncidentReportCommand(RecordNumber: number)));
        var opened = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal(incidentId, opened.AggregateId);
        Assert.Equal(nameof(AuditKind.Print), opened.Category);

        // A second copy at once is a second print, and a second row: only a page's repeated view is one look.
        Assert.NotNull(await Send(new PrintIncidentReportCommand(RecordNumber: number)));
        Assert.Equal(2, (await RowsAsync(IRestrictedRecordAccessLog.Opened)).Count);
    }

    [Fact]
    public async Task A_release_copy_opens_the_record_it_is_drawn_from()
    {
        // An adult's report, marked Sensitive as 4c's ledger will, and a request to release it.
        var (incidentId, number) = await IncidentWithSuspectAsync(40);
        await using (var db = CreateDb())
        {
            db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Add(new Modules.Records.Domain.Entities.RestrictedRecord(
                incidentId, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActWith(new HashSet<string>(Permissions.Agency));
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, incidentId, ReleaseCopies.Report));

        Assert.NotNull(await Send(new GetReleaseCopyQuery(copyId)));

        var row = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened), r => r.RequestName == nameof(GetReleaseCopyQuery));
        Assert.Equal(incidentId, row.AggregateId);
        Assert.Equal(number, row.RecordNumber);
        Assert.Equal(["Sensitive"], Payload(row).GetProperty("Records")[0].GetProperty("Restrictions").EnumerateArray().Select(e => e.GetString()));

        // A release clerk who does not qualify for the record is told the copy is not found, and the refused row names the
        // record the copy is drawn from.
        ActAs(Outsider, AgencyA);
        ActWith(new HashSet<string>(Permissions.Agency.Where(p => p is not (Permissions.RestrictedJuvenile or Permissions.RestrictedSensitive))));
        Assert.Null(await Send(new GetReleaseCopyQuery(copyId)));
        Assert.DoesNotContain(await RowsAsync(IRestrictedRecordAccessLog.Opened), r => r.UserId == Outsider);
        var refused = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Equal((Outsider, incidentId, (long?)number), (refused.UserId!.Value, refused.AggregateId, refused.RecordNumber));
        Assert.Equal(nameof(GetReleaseCopyQuery), refused.RequestName);
    }

    [Fact]
    public async Task An_export_holding_a_restricted_record_names_it_and_one_without_writes_nothing()
    {
        var (restrictedId, _) = await IncidentWithSuspectAsync(14);
        var (adultId, _) = await IncidentWithSuspectAsync(35);

        // An officer who may not see it: the export does not hold it, so nothing is opened (D33).
        ActAs(Outsider, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsExport });
        var withheld = await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));
        Assert.True(withheld.RowCount >= 1);
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Opened));

        ActAs(Holder, AgencyA);
        ActWith(new HashSet<string>(Supervisor) { Permissions.RecordsExport });
        await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));

        var row = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal(nameof(AuditKind.Export), row.Category);
        Assert.Equal(restrictedId, row.AggregateId);
        await using (var db = CreateDb())
        {
            var subjects = await db.Set<AuditEntrySubjectReadModel>().Where(s => s.AuditEntryId == row.Id).Select(s => s.RecordId).ToListAsync();
            Assert.DoesNotContain(adultId, subjects);
        }

        // The same export again at once is a second export, and a second row.
        await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));
        Assert.Equal(2, (await RowsAsync(IRestrictedRecordAccessLog.Opened)).Count);
    }

    [Fact]
    public async Task An_open_whose_row_cannot_be_written_fails()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(14);
        ActAs(Holder, AgencyA);
        ActWith(Supervisor);

        using var scope = Provider.CreateScope();
        var log = new RestrictedRecordAccessLog(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>(),
            new FailingWriter(),
            new AuditReadCoalescer());
        var attempt = new RestrictedAccessAttempt(
            nameof(GetIncidentByIdQuery), AuditKind.View, JurisdictionId, AgencyA, Holder, AuditSources.Web, null, null, Guid.NewGuid());

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            log.RecordOpenedAsync(attempt, [AuditSubject.ById(AuditSubjects.Incident, incidentId)], CancellationToken.None));
        // A refused attempt's row is written after its answer, by the refusal drain, which keeps the check when it cannot
        // write the row (RestrictedRefusalTimingTests).
    }

    [Fact]
    public async Task An_open_whose_restrictions_cannot_be_read_fails()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(14);
        var log = new RestrictedRecordAccessLog(new UnreadableContexts(), new FailingWriter(), new AuditReadCoalescer());
        var attempt = new RestrictedAccessAttempt(
            nameof(GetIncidentByIdQuery), AuditKind.View, JurisdictionId, AgencyA, UserA, AuditSources.Web, null, null, Guid.NewGuid());

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            log.RecordOpenedAsync(attempt, [AuditSubject.ById(AuditSubjects.Incident, incidentId)], CancellationToken.None));
        // An open of no record it could restrict asks nothing, and so cannot fail.
        await log.RecordOpenedAsync(attempt, [AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid())], CancellationToken.None);

        // A refused attempt's check reads nothing while the request answers, so it is made even with the database gone;
        // deciding it later throws, so the drain keeps it and tries again.
        var refusing = new RestrictedRecordAccessLog(new UnreadableContexts(), new FailingWriter(), new AuditReadCoalescer(),
            user: new HeldPermissions(Officer), tenant: new FixedActor(AgencyA, UserA));
        var check = refusing.RefusalCheck(attempt, [AuditSubject.ById(AuditSubjects.Incident, incidentId)], DateTime.UtcNow);
        Assert.NotNull(check);
        await Assert.ThrowsAsync<InvalidOperationException>(() => refusing.DecideRefusalAsync(check, CancellationToken.None));
    }

    [Fact]
    public async Task A_refusal_check_holds_what_the_request_was_checked_with_and_nothing_when_no_row_can_be_due()
    {
        var (incidentId, _) = await IncidentWithSuspectAsync(14);
        var attempt = new RestrictedAccessAttempt(
            nameof(GetIncidentByIdQuery), AuditKind.View, JurisdictionId, AgencyA, Outsider, AuditSources.Web, "203.0.113.9", "s-1", Guid.NewGuid());
        var log = new RestrictedRecordAccessLog(new UnreadableContexts(), new FailingWriter(), new AuditReadCoalescer(),
            user: new HeldPermissions(Officer, (Permissions.IncidentRead, PermissionScope.Unit)), tenant: new FixedActor(AgencyA, Outsider));
        var asked = new[] { AuditSubject.ById(AuditSubjects.Incident, incidentId), AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid()) };
        var at = DateTime.UtcNow;

        var check = log.RefusalCheck(attempt, asked, at)!;
        Assert.Equal((JurisdictionId, AgencyA, Outsider, at), (check.JurisdictionId, check.AgencyId, check.UserId, check.OccurredOnUtc));
        Assert.Equal((nameof(GetIncidentByIdQuery), nameof(AuditKind.View), AuditSources.Web, "203.0.113.9", "s-1", attempt.CorrelationId),
            (check.RequestName, check.Kind, check.Source, check.ClientAddress, check.SessionId, check.CorrelationId));
        // Only the records that can carry a restriction are kept (a name record can, held for a court order); every permission held, at its scope.
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, incidentId)], check.ReadSubjects());
        Assert.Contains("incident.read@unit", check.ReadGrants());
        Assert.Equal(Officer.Count, check.ReadGrants().Count);

        // No row can be due: a record that cannot be restricted, no user, or a signed-in user who is not the actor.
        Assert.Null(log.RefusalCheck(attempt, [AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid())], at));
        Assert.Null(log.RefusalCheck(attempt with { UserId = null }, asked, at));
        Assert.Null(log.RefusalCheck(attempt with { JurisdictionId = null }, asked, at));
        Assert.Null(new RestrictedRecordAccessLog(new UnreadableContexts(), new FailingWriter(), new AuditReadCoalescer(),
                user: new HeldPermissions(Officer), tenant: new FixedActor(AgencyA, UserA))
            .RefusalCheck(attempt, asked, at));
    }

    private sealed class HeldPermissions(IReadOnlySet<string> held, params (string Permission, PermissionScope Scope)[] scopes) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => held.Contains(permission);
        public PermissionScope? ScopeOf(string permission) =>
            !held.Contains(permission) ? null
            : scopes.Where(s => s.Permission == permission).Select(s => (PermissionScope?)s.Scope).FirstOrDefault() ?? PermissionScope.Agency;
        public bool IsDemoUser => false;
    }

    private sealed class FixedActor(Guid agencyId, Guid userId) : Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class UnreadableContexts : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => throw new InvalidOperationException("The database is unavailable.");
    }

    private sealed class FailingWriter : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The audit store is unavailable.");
    }
}
