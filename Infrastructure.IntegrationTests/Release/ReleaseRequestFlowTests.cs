using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// The records request log and victim pseudonyms (roadmap 1.19, PR 2) through the real pipeline on SQLite: dates on the
/// agency's calendar, the queue, permissions, visibility and the audit trail, which never holds the requester's details.
/// </summary>
public sealed class ReleaseRequestFlowTests : MasterIndexHarness
{
    private const string RequesterName = "Quentin Requesterly";
    private const string RequesterContact = "quentin.requesterly@example.test";

    // 16:00 UTC on Monday 9 November 2026 is that morning in Texas. With Veterans Day on Wednesday the 11th, the 10th
    // business day after is Tuesday 24 November, and the 15th Thursday 3 December (26 and 27 November are holidays).
    private static readonly DateTime MondayBeforeVeteransDay = new(2026, 11, 9, 16, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);

    public ReleaseRequestFlowTests() => ActWith(Clerk);

    private Task<LoggedReleaseRequest> LogAsync(DateTime? receivedAt = null, IReadOnlyList<Guid>? incidents = null, DateOnly? dueOn = null) =>
        Send(new LogReleaseRequestCommand(RequesterName, "Example Gazette", RequesterContact, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report for the burglary on Elm Street.", receivedAt ?? MondayBeforeVeteransDay,
            IncidentIds: incidents, DueOn: dueOn));

    /// <summary>
    /// The first instant of today on the agency's calendar, in UTC: never in the future, and on the same agency day as the
    /// queries that count from today however close to the agency's midnight the test runs (a few minutes before "now" is
    /// the previous agency day for the first minutes after midnight).
    /// </summary>
    private DateTime StartOfAgencyToday()
    {
        using var scope = Provider.CreateScope();
        var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(Acting.AgencyId);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
        // The test agency uses the default Central zone, whose clock changes at 02:00; the minimum keeps this from running
        // ahead of now in a zone whose midnight repeats.
        var midnight = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(today, DateTimeKind.Unspecified), zone);
        return midnight < DateTime.UtcNow ? midnight : DateTime.UtcNow;
    }

    [Fact]
    public async Task A_logged_request_is_numbered_and_due_on_the_tenth_business_day_and_its_audit_holds_no_requester_detail()
    {
        var logged = await LogAsync();

        // The number has the year the request is logged in, which is this one, whatever day it says it was received.
        Assert.Equal($"R-{DateOnly.FromDateTime(StartOfAgencyToday().AddHours(12)).Year}-000001", logged.Number);
        Assert.Equal(new DateOnly(2026, 11, 24), logged.DueOn);

        var request = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.NotNull(request);
        Assert.Equal(new DateOnly(2026, 11, 9), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 11, 24), request.Dates.StatutoryDueOn);
        Assert.Equal("Gov't Code 552.301(b)", request.Dates.StatutoryCitation);
        Assert.Equal(new DateOnly(2026, 11, 24), request.Dates.ProductionDueOn);
        Assert.Equal(RequesterName, request.RequesterName);
        Assert.Equal(ReleaseDueWindows.Overdue, request.Dates.Flag); // 24 November 2026 has passed

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        Assert.Contains(audit, a => a.Message.Contains(logged.Number));
        string[] requester = [RequesterName, RequesterContact, "Example Gazette", "Elm Street"];
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(
            await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync()), requester);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(audit), requester);
        Assert.All(audit, a =>
        {
            Assert.DoesNotContain(RequesterName, a.Message + a.Payload);
            Assert.DoesNotContain(RequesterContact, a.Message + a.Payload);
            Assert.DoesNotContain("Elm Street", a.Message + a.Payload);
        });
    }

    [Fact]
    public async Task Requests_need_the_release_permissions_and_another_agencys_request_is_not_found()
    {
        var logged = await LogAsync();

        ActWith(new HashSet<string>(Clerk.Except([Permissions.ReleaseWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => LogAsync());
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ReleaseRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReleaseRequestsQuery()));

        ActWith(Clerk);
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetReleaseRequestQuery(logged.Id)));
        Assert.Empty((await Send(new GetReleaseRequestsQuery())).Items);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CloseReleaseRequestCommand(logged.Id, null, ReleaseRequests.Withdrawn, "Withdrawn by phone.")));
        Assert.Equal("Request record not found.", error.Message);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_request_names_only_incidents_the_clerk_can_read_and_hides_its_links_from_one_who_cannot()
    {
        var incidentId = await CreateIncidentAsync(number: "26-REL001");
        var logged = await LogAsync(incidents: [incidentId]);

        Assert.Equal([incidentId], (await Send(new GetReleaseRequestQuery(logged.Id)))!.IncidentIds);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.IncidentRead])));
        // Never shown as none: withheld.
        Assert.Null((await Send(new GetReleaseRequestQuery(logged.Id)))!.IncidentIds);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LogAsync(incidents: [incidentId]));
        Assert.Equal("Incident record not found.", error.Message);

        ActWith(Clerk);
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LogAsync(incidents: [incidentId]));
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task Correcting_a_request_keeps_the_links_to_incidents_the_clerk_cannot_see()
    {
        var incidentId = await CreateIncidentAsync(number: "26-REL002");
        var logged = await LogAsync(incidents: [incidentId]);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.IncidentRead])));
        await Send(new UpdateReleaseRequestCommand(logged.Id, null, RequesterName, null, RequesterContact, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", MondayBeforeVeteransDay, IncidentIds: []));

        ActWith(Clerk);
        Assert.Equal([incidentId], (await Send(new GetReleaseRequestQuery(logged.Id)))!.IncidentIds);
    }

    [Fact]
    public async Task The_queue_puts_the_earliest_date_first_and_marks_overdue_requests_and_leaves_out_closed_ones()
    {
        var recent = await LogAsync(receivedAt: StartOfAgencyToday());
        var old = await LogAsync(receivedAt: new DateTime(2026, 10, 1, 15, 0, 0, DateTimeKind.Utc));
        var closed = await LogAsync();
        await Send(new CloseReleaseRequestCommand(closed.Id, null, ReleaseRequests.NoResponsiveRecords, "No such report."));

        var queue = await Send(new GetReleaseRequestsQuery());

        Assert.Equal([old.Id, recent.Id], queue.Items.Select(i => i.Id));
        Assert.Equal(ReleaseDueWindows.Overdue, queue.Items[0].Flag);
        Assert.True(queue.Items[0].BusinessDaysLeft < 0);
        Assert.Null(queue.Items[1].Flag);
        Assert.Equal(10, queue.Items[1].BusinessDaysLeft);
        Assert.Equal([old.Id], (await Send(new GetReleaseRequestsQuery(Due: ReleaseDueWindows.Overdue))).Items.Select(i => i.Id));
        Assert.Equal([closed.Id], (await Send(new GetReleaseRequestsQuery([ReleaseRequests.Closed]))).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_shorter_agency_target_brings_the_due_date_forward_and_a_later_one_is_refused()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseResponseDays, "5"));
        Assert.Equal(new DateOnly(2026, 11, 17), (await LogAsync()).DueOn);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseResponseDays, "15")));
    }

    [Fact]
    public async Task A_nonbusiness_day_added_later_never_moves_a_stored_deadline_later()
    {
        var logged = await LogAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseNonBusinessDays, "2026-11-18"));

        var request = await Send(new GetReleaseRequestQuery(logged.Id));

        Assert.Equal(new DateOnly(2026, 11, 24), request!.Dates.DueOn);
        // A new request counts the day: the 10th business day moves to the 25th.
        Assert.Equal(new DateOnly(2026, 11, 25), (await LogAsync()).DueOn);
    }

    [Fact]
    public async Task More_than_ten_designated_days_in_a_texas_year_are_refused()
    {
        var eleven = string.Join(",", Enumerable.Range(1, 11).Select(d => $"2027-03-{d + 2:D2}"));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseNonBusinessDays, eleven)));
    }

    [Fact]
    public async Task Clarification_ruling_and_closing_steps_are_recorded_with_their_dates()
    {
        var logged = await LogAsync();
        var version = (await Send(new GetReleaseRequestQuery(logged.Id)))!.Version;

        await Send(new RecordReleaseRequestStepCommand(logged.Id, Guid.Parse(version), ReleaseRequests.ClarificationSent,
            new DateOnly(2026, 11, 12), "Asked which report.", Method: ReleaseRequests.EmailToRequester, ConsequenceStated: true));
        var waiting = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.Equal(ReleaseRequests.AwaitingClarification, waiting!.Status);
        Assert.Equal(new DateOnly(2027, 1, 12), waiting.Dates.ClarificationWithdrawalOn);

        // A stale version is refused.
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.RecordVersionConflictException>(() => Send(new RecordReleaseRequestStepCommand(logged.Id, Guid.Parse(version),
            ReleaseRequests.ClarificationAnswered, new DateOnly(2026, 11, 16), null)));

        await Send(new RecordReleaseRequestStepCommand(logged.Id, null, ReleaseRequests.ClarificationAnswered, new DateOnly(2026, 11, 16), null));
        await Send(new RecordReleaseRequestStepCommand(logged.Id, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        var ruling = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.Equal(new DateOnly(2026, 12, 3), ruling!.Dates.RulingSubmissionDueOn);
        Assert.Equal("Attorney General decision requested", ruling.StatusLabel);

        await Send(new CloseReleaseRequestCommand(logged.Id, null, ReleaseRequests.ReleasedInPart, "Basic information released."));
        var done = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.Equal(ReleaseRequests.Closed, done!.Status);
        Assert.Null(done.Dates.Flag);
        Assert.Equal(
            [ReleaseRequests.ClarificationSent, ReleaseRequests.ClarificationAnswered, ReleaseRequests.RulingRequestedEntry, ReleaseRequests.ClosedEntry],
            done.Entries.Select(e => e.Kind));
        Assert.StartsWith("Sent by e-mail, stating the consequence", done.Entries[0].Note);
    }

    [Fact]
    public async Task The_queue_stops_counting_a_date_once_the_step_that_meets_it_is_recorded()
    {
        // Received 9 November and due the 24th, now past: overdue until the agency responds.
        var ruling = await LogAsync();
        var promised = await LogAsync();
        var queue = await Send(new GetReleaseRequestsQuery());
        Assert.All(queue.Items, i => Assert.Equal(ReleaseDueWindows.Overdue, i.Flag));
        Assert.All(queue.Items, i => Assert.Equal("Due", i.NextDateKind));

        // A ruling asked for in time: the requester's notice is due by the 10th business day (552.301(d)), then the ruling
        // submission, then nothing once the information is sent.
        await Send(new RecordReleaseRequestStepCommand(ruling.Id, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        var asked = (await Send(new GetReleaseRequestQuery(ruling.Id)))!.Dates;
        Assert.Equal("RequesterNotice", asked.NextDateKind);
        Assert.Equal(new DateOnly(2026, 11, 24), asked.NextDate);
        await Send(new RecordReleaseRequestStepCommand(ruling.Id, null, ReleaseRequests.RequesterNotified, new DateOnly(2026, 11, 20), null));
        var notified = (await Send(new GetReleaseRequestQuery(ruling.Id)))!.Dates;
        Assert.Equal("RulingSubmission", notified.NextDateKind);
        Assert.Equal(new DateOnly(2026, 12, 3), notified.NextDate);
        await Send(new RecordReleaseRequestStepCommand(ruling.Id, null, ReleaseRequests.RulingSubmitted, new DateOnly(2026, 11, 25), null));
        var sent = (await Send(new GetReleaseRequestQuery(ruling.Id)))!.Dates;
        Assert.Null(sent.NextDate);
        Assert.Null(sent.Flag);

        // A later production date certified after the 10th business day has passed: the last day to ask for a ruling is
        // gone (withholding now needs D8's warning), so the certified date counts.
        await Send(new RecordReleaseRequestStepCommand(promised.Id, null, ReleaseRequests.ProductionDateCertified, new DateOnly(2027, 1, 15),
            "10 a.m. at the records counter."));
        var certified = (await Send(new GetReleaseRequestQuery(promised.Id)))!.Dates;
        Assert.Equal("ProductionPromised", certified.NextDateKind);
        Assert.Equal(new DateOnly(2027, 1, 15), certified.NextDate);
        Assert.NotEqual(ReleaseDueWindows.Overdue, certified.Flag);
    }

    [Fact]
    public async Task A_production_date_certified_early_leaves_the_last_day_to_ask_for_a_ruling_in_the_queue()
    {
        // Received today on the agency's calendar, so its 10th business day is ahead whenever the test runs.
        var logged = await LogAsync(StartOfAgencyToday());
        var statutory = (await Send(new GetReleaseRequestQuery(logged.Id)))!.Dates.StatutoryDueOn;
        await Send(new RecordReleaseRequestStepCommand(logged.Id, null, ReleaseRequests.ProductionDateCertified,
            statutory!.Value.AddDays(30), "10 a.m. at the records counter."));

        var dates = (await Send(new GetReleaseRequestQuery(logged.Id)))!.Dates;
        Assert.Equal("Decision", dates.NextDateKind); // 552.221(d) does not move 552.301(b)
        Assert.Equal(statutory, dates.NextDate);
    }

    [Fact]
    public async Task A_request_received_late_in_the_evening_counts_from_that_day_in_the_agencys_zone()
    {
        // 23:30 in Texas on Monday 9 November is 05:30 UTC on Tuesday the 10th: the clock counts from Monday.
        var logged = await LogAsync(new DateTime(2026, 11, 10, 5, 30, 0, DateTimeKind.Utc));
        var request = (await Send(new GetReleaseRequestQuery(logged.Id)))!;

        Assert.Equal(new DateOnly(2026, 11, 9), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 11, 24), request.Dates.StatutoryDueOn);
    }

    [Fact]
    public async Task The_calendar_names_the_texas_holidays()
    {
        var days = await Send(new GetReleaseCalendarQuery(new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29)));

        Assert.Equal([new DateOnly(2026, 11, 26), new DateOnly(2026, 11, 27)], days.Select(d => d.Date));
        Assert.Contains("662.003", days[0].Reason);
    }

    // ---- Victim pseudonyms (D13) ----

    private async Task<(Guid IncidentId, Guid InvolvementId)> VictimOnIncidentAsync(string role = "Victim")
    {
        var incidentId = await CreateIncidentAsync(number: $"26-PSEU{Guid.NewGuid():N}");
        var nameId = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, role);
        var involvementId = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        return (incidentId, involvementId);
    }

    [Fact]
    public async Task A_pseudonym_is_recorded_once_for_a_victim_with_the_duties_its_basis_brings()
    {
        var (incidentId, involvementId) = await VictimOnIncidentAsync();

        var id = await Send(new RecordVictimPseudonymCommand(involvementId, "A.B.", VictimPseudonyms.StalkingRecordingIndecentAssault, null, new DateOnly(2026, 11, 20)));
        Assert.Contains(await AuditOfAsync(id), a => a.ActionType == "PseudonymRecorded");

        var listed = Assert.Single(await Send(new GetIncidentPseudonymsQuery(incidentId)));
        Assert.Equal(id, listed.Id);
        Assert.Equal("A.B.", listed.Pseudonym);
        Assert.Equal([VictimPseudonyms.ProsecutorNotified, VictimPseudonyms.VictimGivenCopy], listed.OutstandingDuties);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordVictimPseudonymCommand(involvementId, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));

        await Send(new RecordPseudonymDutyCommand(id, Guid.Parse(listed.Version), VictimPseudonyms.ProsecutorNotified, new DateOnly(2026, 11, 21), null));
        Assert.Equal([VictimPseudonyms.VictimGivenCopy], Assert.Single(await Send(new GetIncidentPseudonymsQuery(incidentId))).OutstandingDuties);

        await Send(new WithdrawVictimPseudonymCommand(id, null, "Recorded on the wrong person."));
        Assert.Empty(await Send(new GetIncidentPseudonymsQuery(incidentId)));

        Assert.All(await AuditOfAsync(id), a => Assert.DoesNotContain("Pseudovictim", a.Message + a.Payload));
    }

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> AuditOfAsync(Guid aggregateId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == aggregateId).ToListAsync();
    }

    [Fact]
    public async Task A_pseudonym_is_refused_for_a_suspect_and_without_its_permission_and_must_not_be_the_name()
    {
        var (_, suspect) = await VictimOnIncidentAsync("Suspect");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordVictimPseudonymCommand(suspect, "X.Y.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));

        var (_, victim) = await VictimOnIncidentAsync();
        Assert.Equal("pseudonym.same-as-name", (await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            Send(new RecordVictimPseudonymCommand(victim, "pseudovictim", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))))).Code);

        // Nor a name that the record had before, under which an old narrative still names them (roadmap 1.29, D17).
        Guid name;
        await using (var db = CreateDb())
            name = await db.NameInvolvements.Where(x => x.Id == victim).Select(x => x.NameId).SingleAsync();
        await EditNameAsync(name, c => c with { LastOrBusinessName = "Formerlast" });
        await EditNameAsync(name, c => c with { LastOrBusinessName = "Pseudovictim" });
        foreach (var former in new[] { "formerlast", "Jordan Formerlast" })
            Assert.Equal("pseudonym.same-as-name", (await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
                Send(new RecordVictimPseudonymCommand(victim, former, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))))).Code);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RecordVictimPseudonymCommand(victim, "X.Y.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));

        // A write that touches people on a report needs both read permissions, whatever an agency did to its roles.
        foreach (var read in new[] { Permissions.IncidentRead, Permissions.RecordsRead })
        {
            ActWith(new HashSet<string>(Clerk.Except([read])));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Send(new RecordVictimPseudonymCommand(victim, "X.Y.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));
        }
        ActWith(Clerk);

        // A role that is not on the victim list (here "Involved / Mentioned") takes no pseudonym.
        var (_, mentioned) = await VictimOnIncidentAsync("Involved");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordVictimPseudonymCommand(mentioned, "X.Y.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));
    }

    [Fact]
    public async Task Outside_texas_a_pseudonym_rests_on_the_agencys_cited_law_and_no_texas_date_is_worked_out()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var (_, victim) = await VictimOnIncidentAsync();

        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));
        await Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.StateLaw, "Okla. Stat. tit. 21, sec. 142A-3", new DateOnly(2026, 11, 20)));

        var logged = await LogAsync();
        Assert.Null(logged.DueOn);
        var request = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.Null(request!.Dates.StatutoryDueOn);
        Assert.Null(request.Dates.StatutoryCitation);
        Assert.Null(request.LawName);
        await Send(new RecordReleaseRequestStepCommand(logged.Id, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        var ruling = await Send(new GetReleaseRequestQuery(logged.Id));
        Assert.Equal("Ruling requested", ruling!.StatusLabel);
        Assert.Null(ruling.Dates.RulingSubmissionDueOn);
    }
}
