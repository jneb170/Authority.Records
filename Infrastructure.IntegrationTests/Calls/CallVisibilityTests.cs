using System.Text.Json;
using Authority.Records.Testing;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Calls;

/// <summary>
/// Who sees a call for service (roadmap 1G.0, D11), each way: the call follows the reports started from it, a call of a type
/// about a child (or not yet answered) is kept from who may not see juvenile records, and what the caller said is read one call
/// at a time by who holds <c>call.remarks</c>, and is in no list, search or report.
/// </summary>
public sealed class CallVisibilityTests : CallHarness
{
    private Task<PagedResult<CallListItemDto>> ListAsync(string? search = null) => Send(new GetCallsPageQuery(search));

    private async Task<string[]> SeenAsync(Guid user)
    {
        As(user);
        var page = await ListAsync();
        Assert.Equal(page.Items.Count, page.TotalCount);
        return page.Items.Select(c => c.CallNumber).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<bool> OpensAsync(Guid user, Guid callId)
    {
        As(user);
        return await Send(new GetCallQuery(callId)) is not null;
    }

    private async Task<Guid> StartAsync(Guid user, Guid callId)
    {
        As(user);
        var number = await Send(new CreateIncidentCommand(Details(), FromCallId: callId));
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == number && i.AgencyId == AgencyA)).Id;
    }

    [Fact]
    public async Task A_call_linked_to_a_report_is_seen_by_who_may_read_every_report_started_from_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("A-1"), new Row("A-2"), new Row("A-3"));
        var linked = await StoredCallAsync("A-1");
        var report = await StartAsync(Officer, linked.Id);
        await StartAsync(Officer, linked.Id);
        await StartAsync(Officer, (await StoredCallAsync("A-2")).Id);
        Assert.Equal(["A-1", "A-2", "A-3"], await SeenAsync(Investigator));

        // One of its two reports restricted: the other one alone does not show the call.
        await RestrictAsync(report);
        Assert.Equal(["A-2", "A-3"], await SeenAsync(Investigator));
        Assert.False(await OpensAsync(Investigator, linked.Id));
        As(Investigator, Permissions.CallRemarks);
        Assert.Null(await Send(new GetCallRemarksQuery(linked.Id)));
        // Nor may they start another from it, and nothing says there is such a call.
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details(), FromCallId: linked.Id)));
        Assert.Equal("Call not found.", refusal.Message);

        // Who wrote the report took part in it, so they keep the call.
        Assert.Equal(["A-1", "A-2", "A-3"], await SeenAsync(Officer));
        Assert.True(await OpensAsync(Officer, linked.Id));
    }

    [Fact]
    public async Task Without_incident_read_a_linked_call_is_hidden_and_without_call_read_every_call_is()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("B-1"), new Row("B-2"));
        await StartAsync(Officer, (await StoredCallAsync("B-1")).Id);

        ActAs(Officer, AgencyA);
        ActWith(new HashSet<string> { Permissions.CallRead });
        Assert.Equal(["B-2"], (await ListAsync()).Items.Select(c => c.CallNumber));

        ActWith(new HashSet<string> { Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ListAsync());
        // Creating a report needs no call.read; starting one from a call needs to see the call.
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.IncidentWrite });
        var id = (await StoredCallAsync("B-2")).Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details(), FromCallId: id)));
    }

    [Fact]
    public async Task A_report_outside_the_readers_scope_hides_its_call_from_them()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("C-1"), new Row("C-2"));
        await StartAsync(Officer, (await StoredCallAsync("C-1")).Id);

        ActAs(Investigator, AgencyA);
        ActWith(new HashSet<string> { Permissions.CallRead, Permissions.IncidentRead },
            new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Equal(["C-2"], (await ListAsync()).Items.Select(c => c.CallNumber));
        ActAs(Officer, AgencyA);
        Assert.Equal(["C-1", "C-2"], (await ListAsync()).Items.Select(c => c.CallNumber).Order());
    }

    [Fact]
    public async Task A_deleted_report_hides_the_call_from_nobody_it_did_not_hide_it_from_before()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("D-1"), new Row("D-2"));
        var open = await StartAsync(Officer, (await StoredCallAsync("D-1")).Id);
        var restricted = await StartAsync(Officer, (await StoredCallAsync("D-2")).Id);
        await RestrictAsync(restricted);
        As(Supervisor, Permissions.IncidentDelete);
        await Send(new SoftDeleteIncidentCommand(open));
        await Send(new SoftDeleteIncidentCommand(restricted));

        Assert.Equal(["D-1"], await SeenAsync(Investigator));
        As(Investigator);
        var call = (await Send(new GetCallQuery((await StoredCallAsync("D-1")).Id)))!;
        Assert.Empty(call.Reports);
        Assert.Equal(0, (await ListAsync()).Items.Single().Reports);
    }

    [Fact]
    public async Task A_call_hidden_by_its_report_stays_hidden_when_the_mapping_begins_or_stops_reading_dispatchs_own_id()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("t-1") { Case = "CAD-9" });
        var held = await StoredCallAsync("t-1");
        await RestrictAsync(await StartAsync(Officer, held.Id));
        Assert.Empty(await SeenAsync(Investigator));

        AsAdmin();
        await PutLiveAsync(connection.Id, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")]);
        Assert.Equal(1, Of(await ImportAsync(connection, new Row("T-1") { Case = "CAD-9" }), InterfaceMessageOutcome.Stored));
        var known = Assert.Single(await StoredCallsAsync());
        Assert.Equal((held.Id, "id:CAD-9"), (known.Id, known.SourceKey));
        Assert.Empty(await SeenAsync(Investigator));

        AsAdmin();
        await PutLiveAsync(connection.Id, Lines);
        await ImportAsync(connection, new Row("T-1") { Case = "CAD-9", Units = "B2" });
        known = Assert.Single(await StoredCallsAsync());
        Assert.Equal((held.Id, "id:CAD-9", "B2"), (known.Id, known.SourceKey, known.Units));
        Assert.Empty(await SeenAsync(Investigator));
    }

    [Fact]
    public async Task A_call_of_a_type_about_a_child_or_with_no_answer_is_kept_from_who_may_not_see_juvenile_records()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("E-1"), new Row("E-2") { Nature = "RUNAWAY" }, new Row("E-3") { Final = "RUNAWAY" });
        Assert.Equal(3, (await StoredCallsAsync()).Count);

        Assert.Equal(["E-1"], await SeenAsync(Officer));
        Assert.False(await OpensAsync(Officer, (await StoredCallAsync("E-2")).Id));
        Assert.False(await OpensAsync(Officer, (await StoredCallAsync("E-3")).Id));
        // Found by nothing, its own number included.
        Assert.Empty((await ListAsync("E-2")).Items);
        var number = (await StoredCallAsync("E-2")).Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details(), FromCallId: number)));

        ActAs(Officer, AgencyA);
        ActWith(new HashSet<string> { Permissions.CallRead, Permissions.IncidentRead, Permissions.RestrictedJuvenile });
        Assert.Equal(["E-1", "E-2", "E-3"], (await ListAsync()).Items.Select(c => c.CallNumber).Order());

        // The answer decides as it stands today: marked about a child later, an earlier call is kept back at once.
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "THEFT", CallForServiceMessage.AboutChildType);
        Assert.Empty(await SeenAsync(Officer));
    }

    [Fact]
    public async Task A_call_about_a_child_opens_to_who_was_given_a_part_in_its_report_not_to_who_added_to_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("P-1"));
        var report = await StartAsync(Officer, (await StoredCallAsync("P-1")).Id);
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "THEFT", CallForServiceMessage.AboutChildType);

        // The report's author keeps its call; someone who only reads the report does not see it.
        Assert.Equal(["P-1"], await SeenAsync(Officer));
        Assert.Empty(await SeenAsync(Investigator));

        // Saving the report or adding to it is something its reader does for themselves, so it opens no call.
        await GrantAsync(report, Investigator, RecordAccessReason.Contributor);
        Assert.Empty(await SeenAsync(Investigator));
        await GrantAsync(report, Investigator, RecordAccessReason.Investigator);
        Assert.Equal(["P-1"], await SeenAsync(Investigator));
    }

    private async Task GrantAsync(Guid incidentId, Guid user, RecordAccessReason reason)
    {
        await using var db = CreateDb();
        db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(
            JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId, user, reason, new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Saying_a_type_with_calls_held_is_not_about_a_child_takes_the_juvenile_permission()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("F-1") { Nature = "RUNAWAY" });

        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "RUNAWAY", CallForServiceMessage.GeneralType));
        // Nothing is shown by an answer about a type no held call carries, or by making one stricter.
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "NOISE", CallForServiceMessage.GeneralType);
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "THEFT", CallForServiceMessage.AboutChildType);
        Assert.Empty(await SeenAsync(Officer));

        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string>
        {
            Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent, Permissions.RestrictedJuvenile,
        });
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "RUNAWAY", CallForServiceMessage.GeneralType);
        Assert.Equal(["F-1"], await SeenAsync(Officer));
    }

    [Fact]
    public async Task A_mapping_that_reads_the_type_from_another_field_takes_the_juvenile_permission_while_such_calls_are_held()
    {
        var connection = await DispatchAsync();
        var fromTheCity = Lines.Where(l => l.To != CallForServiceMessage.TypeReceivedCode)
            .Append(Answered(CallForServiceMessage.TypeReceivedCode, "City")).ToList();
        void AsSetUp(params string[] also)
        {
            ActAs(UserA, AgencyA);
            ActWith(new[]
            {
                Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent, Permissions.InterfaceActivate, Permissions.InterfaceReview,
            }.Concat(also).ToHashSet());
        }

        // While every call held is a general one, the change shows nobody anything.
        await ImportAsync(connection, new Row("M-0"));
        AsSetUp();
        await PutLiveAsync(connection.Id, fromTheCity);
        await PutLiveAsync(connection.Id, Lines);

        await ImportAsync(connection, new Row("M-1") { Nature = "RUNAWAY" });
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "PLANO", CallForServiceMessage.GeneralType);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PutLiveAsync(connection.Id, fromTheCity));
        await ImportAsync(connection, new Row("M-1") { Nature = "RUNAWAY" });
        Assert.Equal(["M-0"], await SeenAsync(Officer));

        // Another change of the mapping is not held up, and who sees juvenile records may make this one.
        AsSetUp();
        await DiscardDraftAsync(connection.Id);
        await PutLiveAsync(connection.Id, Lines.Where(l => l.To != CallForServiceMessage.PlaceName).ToList());
        AsSetUp(Permissions.RestrictedJuvenile);
        await PutLiveAsync(connection.Id, fromTheCity);
    }

    [Fact]
    public async Task A_mapping_that_changes_what_a_call_is_known_by_takes_who_may_see_every_call_with_a_report()
    {
        InterfaceMappingLineDto[] byCase = [.. Lines, Copy(CallForServiceMessage.CallId, "Case")],
            byUnits = [.. Lines, Copy(CallForServiceMessage.CallId, "Units")];
        var connection = await DispatchAsync();
        await PutLiveAsync(connection.Id, byCase);
        await ImportAsync(connection, new Row("T-1") { Case = "CAD-9", Units = "EV-1" });
        var report = await StartAsync(Officer, (await StoredCallAsync("T-1")).Id);
        void AsSetUp() => As(Officer, Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent, Permissions.InterfaceActivate);

        // While the person may see the report, they may decide; and dropping the identifier loses no call.
        AsSetUp();
        await PutLiveAsync(connection.Id, byUnits);
        await PutLiveAsync(connection.Id, byCase);
        await RestrictAsync(report);
        As(Investigator, Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent, Permissions.InterfaceActivate);
        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PutLiveAsync(connection.Id, byUnits));
        Assert.Contains("a report you may not see", refusal.Message);
        await DiscardDraftAsync(connection.Id);
        await PutLiveAsync(connection.Id, Lines);
        // Nor by dropping it first: the call held has an identifier already.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PutLiveAsync(connection.Id, byUnits));
    }

    private async Task DiscardDraftAsync(Guid connectionId)
    {
        var draft = (await Send(new GetInterfaceMappingsQuery(connectionId))).Single(m => m.Status == InterfaceMappingStatus.Draft);
        await Send(new DiscardInterfaceMappingDraftCommand(connectionId, draft.Id, draft.Revision));
    }

    [Fact]
    public async Task Who_sees_a_retired_connections_calls_can_still_be_corrected()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("F-1") { Nature = "ALARM" });
        AsAdmin();
        var version = (await Send(new GetInterfaceConnectionQuery(connection.Id))).Version;
        await Send(new RetireInterfaceConnectionCommand(connection.Id, version));
        Assert.Equal(["F-1"], await SeenAsync(Officer));

        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "ALARM", CallForServiceMessage.AboutChildType);
        Assert.Empty(await SeenAsync(Officer));

        // Nothing else about it changes again.
        AsAdmin();
        var refusal = await Assert.ThrowsAsync<DomainException>(() =>
            AnswerAsync(connection.Id, CallForServiceMessage.DispositionListKey, "RPT", CallForServiceMessage.NoReport));
        Assert.Equal("interface.connection.retired", refusal.Code);
    }

    [Fact]
    public async Task A_sample_of_calls_opens_to_who_uploaded_it_or_may_read_remarks_and_see_juvenile_records()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        var type = InterfaceMessageTypes.CallForService;
        await Send(new UploadInterfaceMappingSampleCommand(connection.Id, type.Key, type.Version,
            File(new Row("S-1") { Nature = "RUNAWAY", Caller = CallerName, Remarks = RemarkText })));
        var open = new GetInterfaceMappingSampleQuery(connection.Id, type.Key, type.Version);
        string[] setUp = [Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent];

        Task<InterfaceMappingSampleDto?> OpenAsync(Guid user, params string[] also)
        {
            ActAs(user, AgencyA);
            ActWith(setUp.Concat(also).ToHashSet());
            return Send(open);
        }

        Assert.NotNull(await OpenAsync(UserA));
        Assert.Contains(Permissions.CallRemarks, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(UserB))).Message);
        Assert.Contains(Permissions.RestrictedJuvenile,
            (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(UserB, Permissions.CallRemarks))).Message);
        Assert.NotNull(await OpenAsync(UserB, Permissions.CallRemarks, Permissions.RestrictedJuvenile));
    }

    [Fact]
    public async Task What_the_caller_said_is_in_no_list_search_or_page_and_is_read_only_with_its_permission()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("G-1") { Caller = CallerName, Phone = "972-555-0142", Remarks = RemarkText }, new Row("G-2"));
        var call = await StoredCallAsync("G-1");

        As(Officer, Permissions.CallRemarks);
        foreach (var term in new[] { "Quillfeather", "555-0142", "Zanzibarred" })
            Assert.Empty((await ListAsync(term)).Items);
        foreach (var json in new[] { JsonSerializer.Serialize(await ListAsync()), JsonSerializer.Serialize(await Send(new GetCallQuery(call.Id))) })
        {
            Assert.DoesNotContain("Quillfeather", json);
            Assert.DoesNotContain("Zanzibarred", json);
            IdentifierLeakAssert.NotInJson(json, "0142");
            Assert.Contains("\"HasRemarks\":true", json);
        }

        var remarks = (await Send(new GetCallRemarksQuery(call.Id)))!;
        Assert.Equal((CallerName, "972-555-0142", null, RemarkText), (remarks.CallerName, remarks.CallerPhone, remarks.CallerAddress, remarks.Remarks));
        Assert.DoesNotContain("Quillfeather", remarks.ToString());
        // A call dispatch sent none of: found, and empty.
        Assert.Equal(new CallRemarksDto((await StoredCallAsync("G-2")).Id, null, null, null, null),
            await Send(new GetCallRemarksQuery((await StoredCallAsync("G-2")).Id)));

        ActWith(new HashSet<string> { Permissions.CallRead, Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCallRemarksQuery(call.Id)));
        // The permission alone reads no call its holder may not see.
        ActWith(new HashSet<string> { Permissions.CallRemarks });
        Assert.Null(await Send(new GetCallRemarksQuery(call.Id)));
    }

    [Fact]
    public async Task Another_agencys_calls_are_not_listed_and_not_found()
    {
        var theirs = await DispatchAsync(agencyId: AgencyB);
        await ImportAsync(theirs, new Row("H-1") { Remarks = RemarkText });
        var id = (await StoredCallAsync("H-1")).Id;

        As(UserA, Permissions.CallRemarks, Permissions.IncidentWrite, Permissions.RestrictedJuvenile);
        Assert.Empty((await ListAsync()).Items);
        Assert.Null(await Send(new GetCallQuery(id)));
        Assert.Null(await Send(new GetCallRemarksQuery(id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details(), FromCallId: id)));
    }

    [Fact]
    public async Task The_list_filters_by_day_officer_need_and_report_and_sorts_by_number()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection,
            // 23:30 on the 19th in the agency's zone, the 20th in UTC.
            new Row("I-1") { Received = "12/19/2026 23:30", Badge = "412", Dispo = "NR" },
            new Row("I-2") { Received = "12/20/2026 00:00", Dispo = "RPT", Case = "26-55" },
            new Row("I-3") { Received = "12/20/2026 23:59", Dispo = "RPT", Address = "77 ELM Ct", Place = "Library" });
        var reported = await StoredCallAsync("I-2");
        var report = await StartAsync(Officer, reported.Id);

        async Task<string> Listed(GetCallsPageQuery query) => string.Join(' ', (await Send(query)).Items.Select(c => c.CallNumber));
        As(Officer);
        Assert.Equal("I-3 I-2 I-1", await Listed(new()));
        Assert.Equal("I-1 I-2 I-3", await Listed(new(SortField: CallSortFields.CallNumber, SortDescending: false)));
        Assert.Equal("I-1", await Listed(new(ReceivedTo: new DateOnly(2026, 12, 19))));
        Assert.Equal("I-3 I-2", await Listed(new(ReceivedFrom: new DateOnly(2026, 12, 20), ReceivedTo: new DateOnly(2026, 12, 20))));
        Assert.Equal("I-1", await Listed(new(MineOnly: true)));
        Assert.Equal("I-3 I-2", await Listed(new(ReportNeed: CallReportNeed.Needed)));
        Assert.Equal("I-2", await Listed(new(HasReport: true)));
        Assert.Equal("I-3", await Listed(new(ReportNeed: CallReportNeed.Needed, HasReport: false)));
        Assert.Equal("I-2", await Listed(new(IncidentId: report)));
        Assert.Equal("I-3", await Listed(new("elm")));
        Assert.Equal("I-3", await Listed(new("LIBR")));
        Assert.Equal("I-2", await Listed(new("26-55")));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetCallsPageQuery(SortField: "caller")));
    }
}
