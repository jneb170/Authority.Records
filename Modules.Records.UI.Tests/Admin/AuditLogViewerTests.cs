using System.Reflection;
using Bunit;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Printing;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Logs page's viewer (roadmap 1.4 PR 6c): PR 6b's filters reach the request, the entry detail shows where an entry came
/// from and how it ended, a change row shows its request's outcome, and the integrity panel offers Acknowledge and the audit
/// settings to audit managers only.
/// </summary>
public sealed class AuditLogViewerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 7, 0, 0, TimeSpan.Zero);
    private static readonly Guid Request = Guid.Parse("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

    private readonly BunitContext _context = new();
    private readonly AuditSender _sender = new();
    private readonly AuditUser _user = new() { Permissions = [Permissions.AuditRead] };

    private AuditStatusView _status = AuditStatuses.Status();
    private List<AuditLogEntryDto> _entries = [];
    private Func<object, object?> _commands = request => throw new NotSupportedException(request.GetType().Name);

    public AuditLogViewerTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
        _context.Services.AddSingleton<IActiveAgencyContext>(new MainLayoutMaintenanceBannerTests.FakeAgencyContext());
        _context.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
        // Loaded, as the layout loads it before the page renders.
        var clock = new AgencyClock(
            new FakeAgencyConfigurationService(new() { [ConfigurationKeys.TimeZoneId] = "America/Los_Angeles" }),
            NullLogger<AgencyClock>.Instance, new FixedTime(Now));
        clock.EnsureLoadedAsync().GetAwaiter().GetResult();
        _context.Services.AddSingleton<IAgencyClock>(clock);
        _context.Services.AddScoped<IAdminService, AdminService>();
        _context.Services.AddScoped<AuditStatusState>();
        _context.Services.AddSingleton(DispatchProxy.Create<IUserManagementService, EmptyAnswers>());
        _context.Services.AddSingleton(DispatchProxy.Create<IJurisdictionManagementService, EmptyAnswers>());
        _context.Services.AddSingleton(DispatchProxy.Create<ITenantProvider, EmptyAnswers>());

        _sender.Answer = request => request switch
        {
            GetJurisdictionAuditLogsQuery or GetSuperAuditLogsQuery =>
                new AuditLogQueryResult(_entries, _entries.Count, 1, 50, ["Information"], [], []),
            GetAuditStatusQuery or GetSuperAuditStatusQuery => _status,
            _ => _commands(request),
        };
    }

    public void Dispose()
    {
        EmptyAnswers.Users = null;
        _context.Dispose();
    }

    private IRenderedComponent<AuditLogViewer> Render(bool super = false) =>
        _context.Render<AuditLogViewer>(p => p.Add(v => v.IsSuperView, super));

    private AuditLogSearchRequest LastSearch() => _sender.SentOf<GetJurisdictionAuditLogsQuery>().Last().Request;

    private static AuditLogEntryDto Entry(
        string category = AuditCategories.Change, string outcome = AuditOutcomes.Succeeded, string source = AuditSources.Web,
        string? address = "203.0.113.7", string? session = "sess-41", Guid? correlation = null, string? accessOutcome = null,
        string actionType = "Updated", string payload = """{"Criteria":"x"}""", bool restricted = false, long? recordNumber = 10023,
        string recordType = "Incident") =>
        new(Guid.NewGuid(), Now.UtcDateTime.AddMinutes(-5), "Information", recordType, recordNumber, "/app/incidents/by-number/10023", actionType,
            "IncidentUpdated", Guid.Empty, Guid.NewGuid(), 1, Guid.NewGuid(), "Pat Officer",
            restricted ? "Withheld." : "Updated incident 10023", restricted ? string.Empty : payload,
            RecordRestricted: restricted, Category: category, Outcome: outcome, Source: source, ClientAddress: address,
            SessionId: session, CorrelationId: correlation ?? Request, AccessOutcome: accessOutcome);

    /// <summary>Said whether or not anything was left out, so it tells nobody that something was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_says_that_some_entries_are_not_listed_to_every_reader(bool any)
    {
        _entries = any ? [Entry()] : [];

        Assert.Contains("Not every entry is listed to every reader.", Render().Find(".audit-log-left-out").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_new_filters_reach_the_request()
    {
        var viewer = Render();

        viewer.Find("select[id$='-outcome']").Change(AuditOutcomes.Denied);
        viewer.Find("select[id$='-source']").Change(AuditSources.Api);
        viewer.Find("input[id$='-session']").Change("sess-41");
        viewer.Find("input[id$='-correlation']").Change(Request.ToString());
        viewer.Find("input[id$='-address']").Change("203.0.113.7");
        viewer.FindAll("button").First(b => b.TextContent == "Search").Click();

        var request = LastSearch();
        Assert.Equal(AuditOutcomes.Denied, request.Outcome);
        Assert.Equal(AuditSources.Api, request.Source);
        Assert.Equal("sess-41", request.SessionId);
        Assert.Equal(Request, request.CorrelationId);
        Assert.Equal("203.0.113.7", request.ClientAddress);
        Assert.Null(request.SubjectRecordType);
    }

    [Fact]
    public void Choosing_an_outcome_a_change_never_has_shows_every_kind_of_entry()
    {
        var viewer = Render();

        viewer.Find("select[id$='-outcome']").Change(AuditOutcomes.Succeeded);
        Assert.Equal(AuditLogCategoryFilters.Changes, viewer.Find("select[id$='-category']").GetAttribute("value"));

        viewer.Find("select[id$='-outcome']").Change(AuditOutcomes.Denied);
        viewer.FindAll("button").First(b => b.TextContent == "Search").Click();

        Assert.Null(LastSearch().Category);
        Assert.Equal(AuditOutcomes.Denied, LastSearch().Outcome);
    }

    [Fact]
    public void A_request_id_that_is_not_one_is_refused_on_the_page()
    {
        var viewer = Render();
        var searches = _sender.SentOf<GetJurisdictionAuditLogsQuery>().Count();

        viewer.Find("input[id$='-correlation']").Change("not-an-id");
        viewer.FindAll("button").First(b => b.TextContent == "Search").Click();

        Assert.Contains("Request is a request's id", viewer.Find(".alert-danger").TextContent);
        Assert.Equal(searches, _sender.SentOf<GetJurisdictionAuditLogsQuery>().Count());
    }

    [Fact]
    public void The_columns_show_kind_outcome_and_source()
    {
        _entries = [Entry(category: nameof(AuditKind.View), outcome: AuditOutcomes.Denied, source: AuditSources.Api)];

        var row = Render().Find(".list-page-table tbody tr");

        Assert.Contains("View", row.TextContent);
        Assert.Contains("Denied", row.TextContent);
        Assert.Contains("Api", row.TextContent);
    }

    [Fact]
    public void The_detail_shows_source_address_session_and_outcome()
    {
        _entries = [Entry(category: nameof(AuditKind.Search), outcome: AuditOutcomes.Rejected, source: AuditSources.Api,
            payload: """{"LastName":"provided"}""")];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        var detail = viewer.Find(".audit-log-detail");
        Assert.Contains("Rejected", detail.QuerySelector(".audit-log-detail-outcome")!.TextContent);
        Assert.Contains("Api", detail.QuerySelector(".audit-log-detail-source")!.TextContent);
        Assert.Contains("203.0.113.7", detail.QuerySelector(".audit-log-detail-address")!.TextContent);
        Assert.Contains("sess-41", detail.QuerySelector(".audit-log-detail-session")!.TextContent);
        Assert.Contains(Request.ToString(), detail.QuerySelector(".audit-log-detail-request")!.TextContent);
        Assert.Contains("Criteria", detail.TextContent);
        Assert.Contains("\"LastName\": \"provided\"", detail.QuerySelector(".audit-log-modal-payload")!.TextContent);
    }

    [Fact]
    public void The_detail_of_a_restricted_entry_shows_no_payload()
    {
        // The query empties it; were one sent anyway, the page still would not show it.
        _entries = [Entry(restricted: true) with { Payload = """{"VictimName":"Alma"}""" }];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        Assert.Empty(viewer.FindAll(".audit-log-modal-payload"));
        Assert.Contains("Withheld.", viewer.Find(".audit-log-detail").TextContent);
    }

    [Fact]
    public void The_detail_of_an_entry_about_a_name_says_its_request_is_withheld_and_keeps_its_record()
    {
        // As the query sends it to a reader who may not see every protected victim's name; a payload sent anyway is not shown.
        _entries = [Entry(recordType: "Name", payload: """{"LastOrBusinessName":"Provictim"}""") with
        {
            Message = AuditLogNameRows.WithheldMessage, CorrelationId = null, NameDetailsWithheld = true,
        }];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        var detail = viewer.Find(".audit-log-detail");
        Assert.Contains(AuditLogNameRows.WithheldMessage, detail.TextContent);
        Assert.Equal("withheld", detail.QuerySelector(".audit-log-detail-request")!.TextContent.Trim());
        Assert.Contains("10023", detail.QuerySelector(".audit-log-detail-record")!.TextContent);
        Assert.Empty(viewer.FindAll(".audit-log-modal-payload"));
        Assert.DoesNotContain("Provictim", viewer.Markup);
    }

    [Fact]
    public void An_entry_with_no_record_shows_no_empty_id()
    {
        // A search of names is sent without the first name it found.
        _entries = [Entry(recordType: "Name", payload: string.Empty) with { RecordNumber = null, NavigationUrl = null, AggregateId = Guid.Empty, NameDetailsWithheld = true }];
        var viewer = Render();
        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        Assert.DoesNotContain(Guid.Empty.ToString(), viewer.Markup);
    }

    [Fact]
    public void Escape_closes_the_detail()
    {
        _entries = [Entry()];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();
        viewer.Find(".audit-log-modal-backdrop").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(viewer.FindAll(".audit-log-detail"));
    }

    [Fact]
    public void Following_a_session_from_the_detail_searches_every_kind_of_entry_of_that_session()
    {
        _entries = [Entry(category: AuditCategories.Authentication)];
        var viewer = Render();
        Assert.Equal(AuditLogCategoryFilters.Changes, LastSearch().Category);

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();
        viewer.FindAll("button").First(b => b.TextContent == "Follow this session").Click();

        var request = LastSearch();
        Assert.Equal("sess-41", request.SessionId);
        Assert.Null(request.Category);
        Assert.Empty(viewer.FindAll(".audit-log-detail"));
    }

    [Fact]
    public void Entries_about_the_record_from_the_detail_name_which_record_the_number_is()
    {
        _entries = [Entry()];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();
        viewer.FindAll("button").First(b => b.TextContent == "Entries about this record").Click();

        var request = LastSearch();
        Assert.Equal(10023, request.RecordNumber);
        Assert.Equal("Incident", request.SubjectRecordType);

        // Another number typed in: it is no longer that record.
        viewer.Find("input[id$='-id']").Change("10024");
        viewer.FindAll("button").First(b => b.TextContent == "Search").Click();
        Assert.Equal(10024, LastSearch().RecordNumber);
        Assert.Null(LastSearch().SubjectRecordType);
    }

    [Fact]
    public void A_row_whose_number_is_another_records_offers_no_entries_about_it()
    {
        // A filing's row shows the number of its incident: that number is not the filing's.
        _entries = [Entry(recordType: "CaseFiling")];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        Assert.DoesNotContain(viewer.FindAll("button"), b => b.TextContent == "Entries about this record");
    }

    [Fact]
    public void A_prepared_print_shows_its_requests_outcome_and_id_which_filters_on_it()
    {
        // As AuditLogEntryFactory writes a print a request prepared: the action Printed, "prepared" in the message.
        _entries = [Entry(actionType: "Printed", accessOutcome: AuditOutcomes.Failed)];
        var viewer = Render();

        var cell = viewer.Find(".audit-log-access-outcome");
        Assert.Contains("Failed", cell.TextContent);
        Assert.Contains(Request.ToString()[..8], cell.TextContent);
        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();
        Assert.Contains("(the copy was not handed over)", viewer.Find(".audit-log-detail-outcome").TextContent);
        viewer.Find(".audit-log-modal-backdrop").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        viewer.Find(".audit-log-correlation").Click();

        var request = LastSearch();
        Assert.Equal(Request, request.CorrelationId);
        Assert.Null(request.Category);
    }

    [Fact]
    public void A_public_output_made_ready_does_not_say_a_copy_was_handed_over()
    {
        // A blotter or statistics table prepared for issue (D40): its request succeeded, but nothing was handed over by it.
        _entries = [Entry(actionType: "Prepared", accessOutcome: AuditOutcomes.Succeeded, recordType: "PublicOutput")];
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Trim() == "Details").Click();

        var outcome = viewer.Find(".audit-log-detail-outcome").TextContent;
        Assert.Contains("Its request's access entry: Succeeded", outcome);
        Assert.DoesNotContain("handed over", outcome);
    }

    [Fact]
    public void A_change_with_no_access_entry_shows_no_request_outcome()
    {
        _entries = [Entry()];

        Assert.Empty(Render().FindAll(".audit-log-access-outcome"));
    }

    [Fact]
    public void An_audit_reader_without_audit_manage_sees_no_acknowledge_and_no_settings()
    {
        _status = AuditStatuses.Status(AuditStatuses.Alert());

        var viewer = Render();

        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));
        Assert.DoesNotContain(viewer.FindAll("button"), b => b.TextContent.Contains("Acknowledge"));
        Assert.DoesNotContain("Audit settings", viewer.Markup);
        Assert.Empty(_sender.SentOf<GetAuditSettingsQuery>());
        // The page and its panel read the status once.
        Assert.Single(_sender.SentOf<GetAuditStatusQuery>());
    }

    [Fact]
    public void An_audit_manager_acknowledges_with_a_reason_and_the_status_is_read_again()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        var alert = AuditStatuses.Alert(detail: "The write timed out.");
        _status = AuditStatuses.Status(alert);
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            AcknowledgeAuditAlertCommand => new AuditAlertAcknowledged(alert.Id, alert.Kind, null, Now.UtcDateTime),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Contains("The write timed out.", viewer.Find(".audit-integrity-alert").TextContent));

        viewer.FindAll("button").First(b => b.TextContent.Contains("Acknowledge…")).Click();
        viewer.Find("textarea[id$='-reason']").Input("Known outage of the audit store, 9 December.");
        _status = AuditStatuses.Status();
        viewer.FindAll("button").First(b => b.TextContent == "Acknowledge").Click();

        var sent = Assert.Single(_sender.SentOf<AcknowledgeAuditAlertCommand>());
        Assert.Equal(alert.Id, sent.AlertId);
        Assert.Equal("Known outage of the audit store, 9 December.", sent.Reason);
        Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count());
        viewer.WaitForAssertion(() => Assert.Empty(viewer.FindAll(".audit-integrity-alert")));
        Assert.Contains("Acknowledged", viewer.Find(".audit-integrity-message").TextContent);
    }

    [Fact]
    public void An_alert_acknowledged_is_not_offered_again_when_the_status_cannot_be_read_after_it()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        var alert = AuditStatuses.Alert();
        _status = AuditStatuses.Status(alert);
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            AcknowledgeAuditAlertCommand => new AuditAlertAcknowledged(alert.Id, alert.Kind, null, Now.UtcDateTime),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));

        viewer.FindAll("button").First(b => b.TextContent.Contains("Acknowledge…")).Click();
        viewer.Find("textarea[id$='-reason']").Input("Known outage of the audit store.");
        _sender.Answer = request => request is GetAuditStatusQuery
            ? throw new AuditUnavailableException(new InvalidOperationException("audit store down"))
            : _commands(request);
        viewer.FindAll("button").First(b => b.TextContent == "Acknowledge").Click();

        Assert.Empty(viewer.FindAll(".audit-integrity-alert"));
        Assert.Contains("could not be read", viewer.Markup);
        Assert.Contains("Acknowledged", viewer.Find(".audit-integrity-message").TextContent);
    }

    [Fact]
    public void A_refused_acknowledgement_shows_its_message()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _status = AuditStatuses.Status(AuditStatuses.Alert());
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            AcknowledgeAuditAlertCommand => throw new ValidationException(
                [new ValidationFailure("AlertId", "This audit alert is already acknowledged.") { ErrorCode = "AlreadyAcknowledged" }]),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));

        viewer.FindAll("button").First(b => b.TextContent.Contains("Acknowledge…")).Click();
        viewer.Find("textarea[id$='-reason']").Input("Known outage of the audit store.");
        viewer.FindAll("button").First(b => b.TextContent == "Acknowledge").Click();

        Assert.Equal("This audit alert is already acknowledged.", viewer.Find(".audit-integrity-acknowledge-error").TextContent.Trim());
        Assert.Single(_sender.SentOf<GetAuditStatusQuery>());
    }

    [Fact]
    public void An_alert_the_agency_may_not_acknowledge_offers_no_acknowledge_to_its_manager()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _status = AuditStatuses.Status(AuditStatuses.Alert(acknowledgeable: false));
        _commands = request => request is GetAuditSettingsQuery ? Settings() : throw new NotSupportedException(request.GetType().Name);

        var viewer = Render();

        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));
        Assert.DoesNotContain(viewer.FindAll("button"), b => b.TextContent.Contains("Acknowledge"));
    }

    [Fact]
    public void A_verification_that_ran_shows_the_status_after_it_and_the_banner_takes_it()
    {
        _commands = request => request is VerifyAuditIntegrityCommand
            ? new AuditVerificationView(true, new DateTime(2026, 12, 9, 7, 1, 0, DateTimeKind.Utc), AuditStatuses.Status(AuditStatuses.Alert("A break was found")))
            : throw new NotSupportedException(request.GetType().Name);
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Contains("Verify now")).Click();

        Assert.Contains("Verified the entries added since the last verification", viewer.Find(".audit-integrity-message").TextContent);
        Assert.Contains("A break was found", viewer.Find(".audit-integrity-alert").TextContent);
        Assert.Contains("A break was found",
            Assert.Single(_context.Services.GetRequiredService<AuditStatusState>().Current(super: false)!.Alerts).Description);
        Assert.Single(_sender.SentOf<GetAuditStatusQuery>());
    }

    [Fact]
    public void Who_is_no_custodian_of_records_is_shown_when_the_log_was_checked_and_no_number_of_an_entry()
    {
        var found = new AuditBreakView(Guid.NewGuid(), "AlteredRow", null, null, AuditStatuses.Checked.AddHours(-3), null, null, null, null, RecordAltered: false);
        var log = AuditStatuses.Status().Logs[0] with { SealedThrough = null, VerifiedThrough = null, PurgedThrough = null, Healthy = false, OpenBreaks = [found] };
        _status = AuditStatuses.Status() with { Healthy = false, Logs = [log], ShowsEntryNumbers = false };

        var viewer = Render();

        viewer.WaitForAssertion(() => Assert.Contains("Altered row, found ", viewer.Find(".audit-integrity-details").TextContent));
        Assert.DoesNotContain(viewer.FindAll(".audit-integrity-details th"), h => h.TextContent.Contains("Removed"));
        var cells = viewer.FindAll(".audit-integrity-details tbody td").Select(c => c.TextContent.Trim()).ToList();
        Assert.Equal(4, cells.Count);
        Assert.All(cells[1..3], c => Assert.Matches("^[0-9/: APM]+ [A-Z]+$", c));
        Assert.DoesNotContain("entr", viewer.Find(".audit-integrity-details table").TextContent);
        Assert.DoesNotContain("none", cells);
    }

    [Fact]
    public void A_manager_sees_a_logs_breaks_and_who_acknowledged_one_and_why()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        var by = Guid.NewGuid();
        var open = new AuditBreakView(Guid.NewGuid(), "AlteredRow", 40, null, AuditStatuses.Checked.AddHours(-3), "Row 40's MAC does not match.",
            null, null, null, RecordAltered: false);
        var known = new AuditBreakView(Guid.NewGuid(), "MissingRows", 10, 12, AuditStatuses.Checked.AddDays(-2), null,
            AuditStatuses.Checked.AddDays(-1), by, "Restored from the backup of 7 December.", RecordAltered: false);
        var log = AuditStatuses.Status().Logs[0] with { Healthy = false, OpenBreaks = [open], AcknowledgedBreaks = [known] };
        _status = AuditStatuses.Status() with { Healthy = false, Logs = [log] };
        _commands = request => request is GetAuditSettingsQuery ? Settings() : throw new NotSupportedException(request.GetType().Name);
        EmptyAnswers.Users = [new UserDto(by.ToString(), "lee@demo.test", "Lee", "Grant", "Lee Grant", true, Guid.Empty, Guid.Empty, [], [])];

        var viewer = Render();

        viewer.WaitForAssertion(() => Assert.Contains("Altered row at entry 40", viewer.Find(".audit-integrity-details").TextContent));
        var details = viewer.Find(".audit-integrity-details").TextContent;
        Assert.Contains("Row 40's MAC does not match.", details);
        Assert.Contains("Missing rows at entries 10 to 12", details);
        Assert.Contains("Restored from the backup of 7 December.", details);
        Assert.Contains("by Lee Grant", details);
        Assert.Contains("Needs attention", viewer.Find(".audit-integrity-health").TextContent);
    }

    [Fact]
    public void An_acknowledgement_lost_to_a_verification_at_the_same_moment_says_to_try_again()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _status = AuditStatuses.Status(AuditStatuses.Alert());
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            AcknowledgeAuditAlertCommand => throw new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("row changed"),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));

        viewer.FindAll("button").First(b => b.TextContent.Contains("Acknowledge…")).Click();
        viewer.Find("textarea[id$='-reason']").Input("Known outage of the audit store.");
        viewer.FindAll("button").First(b => b.TextContent == "Acknowledge").Click();

        Assert.Contains("nothing was acknowledged. Try again.", viewer.Find(".audit-integrity-acknowledge-error").TextContent);
        Assert.DoesNotContain("row changed", viewer.Markup);
    }

    [Fact]
    public void A_throttled_verification_says_when_the_agency_may_verify_again()
    {
        _commands = request => request is VerifyAuditIntegrityCommand
            ? new AuditVerificationView(false, new DateTime(2026, 12, 9, 7, 1, 0, DateTimeKind.Utc), AuditStatuses.Status())
            : throw new NotSupportedException(request.GetType().Name);
        var viewer = Render();

        viewer.FindAll("button").First(b => b.TextContent.Contains("Verify now")).Click();

        // 07:01 UTC is 23:01 PST on 8 December in Los Angeles.
        var message = viewer.Find(".audit-integrity-message").TextContent;
        Assert.Contains("Not verified now", message);
        Assert.Contains("12/08/2026 23:01 PST", message);
    }

    [Fact]
    public void An_audit_manager_changes_only_the_settings_they_changed()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            SetAuditSettingsCommand => new AuditSettings(1095, false, false, 5),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Contains("Logs and audit settings", viewer.Find(".audit-integrity-details summary").TextContent));
        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());
        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-settings")));

        viewer.Find($"input[id$='-setting-{ConfigurationKeys.AuditIdentifierLookupsPerHour}']").Change("5");
        viewer.FindAll("button").First(b => b.TextContent == "Save audit settings").Click();

        var sent = Assert.Single(_sender.SentOf<SetAuditSettingsCommand>());
        Assert.Equal(new SetAuditSettingsCommand(IdentifierLookupsPerHour: 5), sent);
        Assert.Equal(2, _sender.SentOf<GetAuditSettingsQuery>().Count());
    }

    [Fact]
    public void The_settings_are_read_only_when_their_section_is_opened_and_only_once()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _commands = request => request is GetAuditSettingsQuery ? Settings() : throw new NotSupportedException(request.GetType().Name);
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-details")));
        Assert.Empty(_sender.SentOf<GetAuditSettingsQuery>());

        var details = viewer.Find(".audit-integrity-details");
        details.TriggerEvent("ontoggle", new EventArgs());
        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());

        Assert.Single(_sender.SentOf<GetAuditSettingsQuery>());
    }

    [Fact]
    public void A_settings_read_that_failed_is_tried_again_when_the_section_opens_again()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        var fail = true;
        _commands = request => request is GetAuditSettingsQuery
            ? fail ? throw new AuditUnavailableException(new InvalidOperationException("audit store down")) : Settings()
            : throw new NotSupportedException(request.GetType().Name);
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-details")));

        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());
        Assert.Contains("The audit settings could not be read.", viewer.Markup);

        fail = false;
        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());

        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-settings")));
        Assert.Equal(2, _sender.SentOf<GetAuditSettingsQuery>().Count());
    }

    [Fact]
    public void A_manager_reaches_the_settings_when_the_status_cannot_be_read()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _sender.Answer = request => request switch
        {
            GetJurisdictionAuditLogsQuery => new AuditLogQueryResult([], 0, 1, 50, [], [], []),
            GetAuditStatusQuery => throw new AuditUnavailableException(new InvalidOperationException("audit store down")),
            GetAuditSettingsQuery => Settings(),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Contains("could not be read", viewer.Markup));

        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());

        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-settings")));
        Assert.Equal("Audit settings", viewer.Find(".audit-integrity-details summary").TextContent.Trim());
    }

    [Fact]
    public void A_verification_that_ends_before_the_first_status_read_is_not_overwritten_by_it()
    {
        var state = _context.Services.GetRequiredService<AuditStatusState>();
        // The verification's answer is published while the page's first read (older) is still under way.
        _sender.Answer = request => request switch
        {
            GetJurisdictionAuditLogsQuery => new AuditLogQueryResult([], 0, 1, 50, [], [], []),
            GetAuditStatusQuery => PublishFirst(state, AuditStatuses.Status(AuditStatuses.Alert("A break was found")), AuditStatuses.Status()),
            _ => throw new NotSupportedException(request.GetType().Name),
        };

        var viewer = Render();

        viewer.WaitForAssertion(() => Assert.Contains("A break was found", viewer.Find(".audit-integrity-alert").TextContent));
    }

    // Publishes a newer status, as a verification ending first would, then answers with the older one.
    private static AuditStatusView PublishFirst(AuditStatusState state, AuditStatusView newer, AuditStatusView older)
    {
        state.Publish(newer, super: false);
        return older;
    }

    [Fact]
    public void A_shorter_retention_saved_says_it_applies_thirty_days_later()
    {
        _user.Permissions = [Permissions.AuditRead, Permissions.AuditManage];
        _commands = request => request switch
        {
            GetAuditSettingsQuery => Settings(),
            SetAuditSettingsCommand => new AuditSettings(400, false, false, 10),
            _ => throw new NotSupportedException(request.GetType().Name),
        };
        var viewer = Render();
        viewer.WaitForAssertion(() => Assert.Contains("Logs and audit settings", viewer.Find(".audit-integrity-details summary").TextContent));
        viewer.Find(".audit-integrity-details").TriggerEvent("ontoggle", new EventArgs());
        viewer.WaitForAssertion(() => Assert.NotEmpty(viewer.FindAll(".audit-integrity-settings")));

        viewer.Find($"input[id$='-setting-{ConfigurationKeys.AuditAccessRetentionDays}']").Change("400");
        viewer.FindAll("button").First(b => b.TextContent == "Save audit settings").Click();

        Assert.Equal(new SetAuditSettingsCommand(AccessRetentionDays: 400), Assert.Single(_sender.SentOf<SetAuditSettingsCommand>()));
        Assert.Contains("applies 30 days after it is saved", viewer.Find(".audit-integrity-message").TextContent);
    }

    [Fact]
    public void Supers_panel_reads_supers_status_offers_no_verification_and_acknowledges_as_super()
    {
        _user.Permissions = [Permissions.SuperAuditRead, Permissions.SuperAuditManage];
        var alert = AuditStatuses.Alert();
        _status = AuditStatuses.Status(alert);
        _commands = request => request is AcknowledgeSuperAuditAlertCommand
            ? new AuditAlertAcknowledged(alert.Id, alert.Kind, null, Now.UtcDateTime)
            : throw new NotSupportedException(request.GetType().Name);
        var viewer = Render(super: true);
        viewer.WaitForAssertion(() => Assert.Single(viewer.FindAll(".audit-integrity-alert")));

        Assert.DoesNotContain(viewer.FindAll("button"), b => b.TextContent.Contains("Verify now"));
        Assert.DoesNotContain("Audit settings", viewer.Markup);
        viewer.FindAll("button").First(b => b.TextContent.Contains("Acknowledge…")).Click();
        viewer.Find("textarea[id$='-reason']").Input("Reviewed with the vendor, nothing lost.");
        viewer.FindAll("button").First(b => b.TextContent == "Acknowledge").Click();

        Assert.Single(_sender.SentOf<AcknowledgeSuperAuditAlertCommand>());
        Assert.Empty(_sender.SentOf<AcknowledgeAuditAlertCommand>());
        Assert.Empty(_sender.SentOf<GetAuditStatusQuery>());
        Assert.Equal(2, _sender.SentOf<GetSuperAuditStatusQuery>().Count());
    }

    private static AuditSettingsView Settings()
    {
        var described = AuditSettings.Keys
            .Select(SettingsCatalog.Get)
            .Select(d => new AuditSettingDto(d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(StateProfile.Texas), d.Maximum, d.AllowedValues,
                d.LegalBasis(StateProfile.Texas), d.Default(StateProfile.Texas), null, d.Default(StateProfile.Texas), null))
            .ToList();
        return new AuditSettingsView(new AuditSettings(1095, false, false, 10), described);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>A service the viewer reads only for its pickers: empty lists, empty ids.</summary>
    public class EmptyAnswers : DispatchProxy
    {
        /// <summary>The users the page lists (none unless a test says).</summary>
        public static List<UserDto>? Users;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod!.ReturnType;
            if (type == typeof(Guid))
                return Guid.Empty;
            if (type == typeof(Task<List<UserDto>>) && Users is { } users)
                return Task.FromResult(users);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
                && type.GetGenericArguments()[0] is { IsGenericType: true } list && list.GetGenericTypeDefinition() == typeof(List<>))
            {
                var empty = Activator.CreateInstance(list);
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(list).Invoke(null, [empty]);
            }
            throw new NotSupportedException($"{targetMethod.Name} is not used by these tests.");
        }
    }
}
