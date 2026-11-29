using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// A NIBRS report's status on its record's page (roadmap 1.2, PR 7): each status says what it means and what to do, and
/// only a holder of nibrs.report records the state's answer. Acceptance is offered only for a report the state has not
/// accepted as it stands and whose fingerprint the reader was given, and is recorded against that fingerprint.
/// </summary>
public sealed class NibrsReportStatusPanelTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 20);
    private static readonly Guid IncidentId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly FakeReports _reports = new();
    private readonly FakeUser _user = new();

    public NibrsReportStatusPanelTests()
    {
        _context.Services.AddSingleton<INibrsReportService>(_reports);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
    }

    /// <summary>
    /// A status as the server gives it: a report no longer made (deletion needed, or by default not reported) has a
    /// reason and no fingerprint.
    /// </summary>
    private static NibrsReportStatusDto Status(
        NibrsReportStatus? status, string? fingerprint = "v1:abc", bool? reported = null, string? summary = null, string? reference = null)
    {
        var isReported = reported ?? status != NibrsReportStatus.DeletionNeeded;
        return new(NibrsReportSourceKind.Incident, IncidentId, NibrsReportType.GroupAIncident, isReported,
            isReported ? null : "The incident is a draft.", isReported ? fingerprint : null, status, summary,
            status is null ? null : new DateOnly(2026, 11, 1), null, reference, null,
            status == NibrsReportStatus.Deleted ? new DateOnly(2026, 11, 10) : null);
    }

    private IRenderedComponent<NibrsReportStatusPanel> Render(NibrsReportStatusDto? status, Action? changed = null) =>
        _context.Render<NibrsReportStatusPanel>(p => p
            .Add(c => c.Status, status)
            .Add(c => c.Today, Today)
            .Add(c => c.OnChanged, () => changed?.Invoke()));

    [Fact]
    public void Each_status_says_what_it_means()
    {
        Assert.Contains("Not recorded as accepted by the state yet.", Render(Status(null)).Find("[data-testid=nibrs-report-status]").TextContent);
        Assert.Contains("The state accepted this report on 2026-11-01 (confirmation DPS-77).",
            Render(Status(NibrsReportStatus.Accepted, reference: "DPS-77")).Find("[data-testid=nibrs-report-status]").TextContent);
        Assert.Contains("it has changed since: Victim 001 changed",
            Render(Status(NibrsReportStatus.ChangedSinceAcceptance, summary: "Victim 001 changed")).Find("[data-testid=nibrs-report-status]").TextContent);
        Assert.Contains("Ask the state to delete it",
            Render(Status(NibrsReportStatus.DeletionNeeded)).Find("[data-testid=nibrs-report-status]").TextContent);
        var deleted = Render(Status(NibrsReportStatus.Deleted)).Find("[data-testid=nibrs-report-status]").TextContent;
        Assert.Contains("deleted its report of this incident on 2026-11-10.", deleted);
        Assert.Contains("It is reported again now: submit it, then record the state's acceptance.", deleted);
        Assert.DoesNotContain("reported again",
            Render(Status(NibrsReportStatus.Deleted, reported: false)).Find("[data-testid=nibrs-report-status]").TextContent);
        Assert.Contains("Not reported to NIBRS now: The incident is a draft.",
            Render(Status(null, reported: false)).Find("[data-testid=nibrs-report-status]").TextContent);
        Assert.Equal(string.Empty, Render(null).Markup.Trim());
    }

    [Fact]
    public void Only_a_holder_of_nibrs_report_records_the_states_answer()
    {
        _user.Permissions = [Permissions.IncidentRead];
        Assert.Empty(Render(Status(NibrsReportStatus.ChangedSinceAcceptance)).FindAll("button"));

        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        Assert.Equal(["Record acceptance", "Record deletion"], Buttons(Render(Status(NibrsReportStatus.ChangedSinceAcceptance))));
        Assert.Equal(["Record deletion"], Buttons(Render(Status(NibrsReportStatus.Accepted))));
        Assert.Equal(["Record acceptance"], Buttons(Render(Status(null))));
        Assert.Equal(["Record acceptance"], Buttons(Render(Status(NibrsReportStatus.Deleted))));
        Assert.Equal(["Record deletion"], Buttons(Render(Status(NibrsReportStatus.DeletionNeeded))));
        Assert.Empty(Buttons(Render(Status(NibrsReportStatus.Deleted, reported: false))));
        Assert.Empty(Buttons(Render(Status(null, reported: false))));
    }

    [Fact]
    public void Without_the_fingerprint_acceptance_is_not_offered_and_the_page_says_why()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        var panel = Render(Status(null, fingerprint: null));

        Assert.Empty(Buttons(panel));
        Assert.Contains("needs you to be able to open every arrest and citation", panel.Markup);
    }

    [Fact]
    public void An_acceptance_is_recorded_against_the_report_shown_and_the_page_reads_it_again()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        var changed = 0;
        var panel = Render(Status(NibrsReportStatus.ChangedSinceAcceptance, fingerprint: "v1:shown"), () => changed++);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Record acceptance")).Click();
        Assert.Equal("2026-11-20", panel.Find("#nibrs-accepted-on").GetAttribute("value"));
        panel.Find("#nibrs-accepted-reference").Change(" DPS-0042 ");
        panel.Find("[data-testid=nibrs-acceptance-form] button.btn-primary").Click();

        var (kind, id, fingerprint, on, reference) = Assert.Single(_reports.Accepted);
        Assert.Equal((NibrsReportSourceKind.Incident, IncidentId, "v1:shown", Today, "DPS-0042"), (kind, id, fingerprint, on, reference));
        Assert.Equal(1, changed);
        Assert.Empty(panel.FindAll("[data-testid=nibrs-acceptance-form]"));
    }

    [Fact]
    public void A_refused_deletion_is_said_and_the_form_stays()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        _reports.Failure = new InvalidOperationException("NIBRS report not found. The state never accepted a report of this record.");
        var changed = 0;
        var panel = Render(Status(NibrsReportStatus.DeletionNeeded), () => changed++);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Record deletion")).Click();
        panel.Find("[data-testid=nibrs-deletion-form] button.btn-danger").Click();

        Assert.Contains("The state never accepted a report of this record.", panel.Find("[role=alert]").TextContent);
        Assert.Single(panel.FindAll("[data-testid=nibrs-deletion-form]"));
        Assert.Equal(0, changed);
    }

    [Fact]
    public void A_deletion_is_recorded_for_the_record_shown_and_the_page_reads_it_again()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        var changed = 0;
        var panel = Render(Status(NibrsReportStatus.DeletionNeeded), () => changed++);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Record deletion")).Click();
        panel.Find("#nibrs-deleted-on").Change("2026-11-18");
        panel.Find("[data-testid=nibrs-deletion-form] button.btn-danger").Click();

        Assert.Equal((NibrsReportSourceKind.Incident, IncidentId, new DateOnly(2026, 11, 18)), Assert.Single(_reports.Deleted));
        Assert.Equal(1, changed);
        Assert.Empty(panel.FindAll("[data-testid=nibrs-deletion-form]"));
    }

    [Fact]
    public void A_report_changed_since_the_page_read_it_is_read_again_and_the_page_says_so()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        _reports.Failure = new RecordVersionConflictException("NIBRS report");
        var changed = 0;
        var panel = Render(Status(null, fingerprint: "v1:stale"), () => changed++);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Record acceptance")).Click();
        panel.Find("[data-testid=nibrs-acceptance-form] button.btn-primary").Click();

        // The page reads the report again, so a retry is checked against the report as it is now.
        Assert.Equal(1, changed);
        Assert.Contains("changed since you opened it, so it has been read again", panel.Find("[role=alert]").TextContent);
        Assert.Empty(panel.FindAll("[data-testid=nibrs-acceptance-form]"));
    }

    [Fact]
    public void Another_record_starts_with_no_form_and_no_message()
    {
        _user.Permissions = [Permissions.IncidentRead, Permissions.NibrsReport];
        _reports.Failure = new RecordVersionConflictException("NIBRS report");
        var panel = Render(Status(null));
        panel.FindAll("button").Single(b => b.TextContent.Contains("Record acceptance")).Click();
        panel.Find("[data-testid=nibrs-acceptance-form] button.btn-primary").Click();
        Assert.Single(panel.FindAll("[role=alert]"));
        panel.FindAll("button").Single(b => b.TextContent.Contains("Record acceptance")).Click();

        panel.Render(p => p.Add(c => c.Status, Status(null) with { SourceId = Guid.NewGuid() }));

        Assert.Empty(panel.FindAll("[role=alert]"));
        Assert.Empty(panel.FindAll("[data-testid=nibrs-acceptance-form]"));
    }

    private static string[] Buttons(IRenderedComponent<NibrsReportStatusPanel> panel) =>
        panel.FindAll("button").Select(b => b.TextContent.Trim()).ToArray();

    public void Dispose() => _context.Dispose();

    private sealed class FakeUser : ICurrentUserContext
    {
        public IReadOnlyCollection<string> Permissions { get; set; } = [];
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission);
    }

    private sealed class FakeReports : INibrsReportService
    {
        public List<(NibrsReportSourceKind, Guid, string, DateOnly, string?)> Accepted { get; } = [];
        public List<(NibrsReportSourceKind, Guid, DateOnly)> Deleted { get; } = [];
        public Exception? Failure { get; set; }

        public Task RecordAcceptanceAsync(NibrsReportSourceKind sourceKind, Guid sourceId, string expectedFingerprint, DateOnly acceptedOn, string? reference)
        {
            if (Failure is not null)
                return Task.FromException(Failure);
            Accepted.Add((sourceKind, sourceId, expectedFingerprint, acceptedOn, reference));
            return Task.CompletedTask;
        }

        public Task RecordDeletionAsync(NibrsReportSourceKind sourceKind, Guid sourceId, DateOnly deletedOn)
        {
            if (Failure is not null)
                return Task.FromException(Failure);
            Deleted.Add((sourceKind, sourceId, deletedOn));
            return Task.CompletedTask;
        }
    }
}
