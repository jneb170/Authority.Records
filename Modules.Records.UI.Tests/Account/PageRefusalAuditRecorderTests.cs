using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.4 PR 4c: what a refusal decided before MediatR writes, and when two refusals are one attempt. A page load
/// is refused over HTTP (the middleware, or a prerender) and its circuit then routes the same address again; that render
/// is the same attempt. Each in-app navigation the circuit refuses is a new one.
/// </summary>
public sealed class PageRefusalAuditRecorderTests
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly KeyValuePair<string, object?>[] Record = [new("RecordNumber", 10023L)];

    private readonly Rows _rows = new();
    private readonly FakeClock _clock = new();
    private readonly PageRefusalAuditRecorder _recorder;

    public PageRefusalAuditRecorderTests() => _recorder = new PageRefusalAuditRecorder(
        _rows, new Origin(), new Tenant(), new NoAuditIdentifierTokenizer(), new AuditReadCoalescer(_clock),
        NullLogger<PageRefusalAuditRecorder>.Instance);

    [Fact]
    public async Task The_circuits_render_of_a_refusal_just_recorded_over_http_is_the_same_attempt()
    {
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, circuitFollows: true);
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, inCircuit: true);

        Assert.Single(_rows.Entries);
    }

    [Fact]
    public async Task The_routers_null_for_another_templates_parameter_does_not_part_the_twins()
    {
        // CitationDetails has two templates; reached at /citations/{n}, the router adds IncidentRecordNumber = null, which
        // the HTTP request's values do not have.
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, circuitFollows: true);
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound,
            [new("RecordNumber", 10023L), new("IncidentRecordNumber", null)], inCircuit: true);

        Assert.Single(_rows.Entries);
    }

    [Fact]
    public async Task An_http_refusal_covers_its_circuits_first_render_only()
    {
        // The load and its circuit render are one attempt; coming back to the page in the app seconds later is another.
        await _recorder.RecordAsync("Incidents.IncidentDetails", ["incident.read"], PageRefusalKind.NotFound, Record, circuitFollows: true);
        await _recorder.RecordAsync("Incidents.IncidentDetails", ["incident.read"], PageRefusalKind.NotFound, Record, inCircuit: true);
        _clock.Advance(TimeSpan.FromSeconds(4));
        await _recorder.RecordAsync("Incidents.IncidentDetails", ["incident.read"], PageRefusalKind.NotFound, Record, inCircuit: true);

        Assert.Equal(2, _rows.Entries.Count);
    }

    [Fact]
    public async Task The_refused_record_is_the_rows_subject()
    {
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound,
            [new("IncidentRecordNumber", 500L), new("RecordNumber", 10023L)]);
        await _recorder.RecordAsync("Cases.CaseDetails", ["case.read"], PageRefusalKind.Role, [new("RecordNumber", 500L)]);
        await _recorder.RecordAsync("/Cases/FilingPacketPdf", ["case.work"], PageRefusalKind.Role, [new("RecordNumber", 7L)]);
        // A classic redirect (an endpoint) names each record number by its type (B3): the record, then the incident.
        await _recorder.RecordAsync("GET /incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}/relationships",
            ["arrest.read"], PageRefusalKind.NotFound, [new("IncidentRecordNumber", 500L), new("ArrestRecordNumber", 10031L)]);

        Assert.Collection(_rows.Entries,
            citation =>
            {
                Assert.Equal([AuditSubject.ByNumber(AuditSubjects.Citation, 10023), AuditSubject.ByNumber(AuditSubjects.Incident, 500)], citation.Subjects);
                Assert.Equal("Refused (no permission): page Citations.CitationDetails (citation 10023).", citation.Message);
            },
            // A case page is found by its incident's number.
            casePage => Assert.Equal([AuditSubject.ByNumber(AuditSubjects.Incident, 500)], casePage.Subjects),
            // A Razor Page's route value names no record type.
            razor => Assert.Empty(razor.Subjects),
            redirect =>
            {
                Assert.Equal([AuditSubject.ByNumber(AuditSubjects.Arrest, 10031), AuditSubject.ByNumber(AuditSubjects.Incident, 500)], redirect.Subjects);
                Assert.Equal("Refused (no permission): endpoint GET /incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}/relationships (arrest 10031).", redirect.Message);
            });
    }

    [Fact]
    public async Task A_refusal_answered_elsewhere_covers_no_later_navigation()
    {
        // The role's refusal of a full load redirects to the access-denied page, so no circuit routes that address: a click
        // on the same page in the app moments later, from another tab of the session, is an attempt of its own.
        await _recorder.RecordAsync("Admin.Logs", ["audit.read"], PageRefusalKind.Role, []);
        await _recorder.RecordAsync("Admin.Logs", ["audit.read"], PageRefusalKind.Role, [], inCircuit: true);

        Assert.Equal(2, _rows.Entries.Count);
    }

    [Fact]
    public async Task Each_refusal_the_circuit_renders_on_its_own_is_an_attempt()
    {
        // The same page clicked again in the app, a few seconds apart: two attempts.
        await _recorder.RecordAsync("Admin.Logs", ["audit.read"], PageRefusalKind.Role, [], inCircuit: true);
        await _recorder.RecordAsync("Admin.Logs", ["audit.read"], PageRefusalKind.Role, [], inCircuit: true);

        Assert.Equal(2, _rows.Entries.Count);
    }

    [Fact]
    public async Task Every_refusal_over_http_is_written_and_only_an_identical_one_is_coalesced()
    {
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, circuitFollows: true);
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, circuitFollows: true);
        // Another record, then the window gone by: neither is the HTTP refusal's twin.
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound,
            [new("RecordNumber", 10024L)], inCircuit: true);
        _clock.Advance(AuditReadCoalescer.Window);
        await _recorder.RecordAsync("Citations.CitationDetails", ["citation.read"], PageRefusalKind.NotFound, Record, inCircuit: true);

        Assert.Equal(4, _rows.Entries.Count);
    }

    [Fact]
    public async Task A_row_says_what_was_refused_and_why_and_never_more()
    {
        await _recorder.RecordAsync("Cases.CaseDetails", ["case.read", "incident.read"], PageRefusalKind.ModuleSwitchedOff, []);
        await _recorder.RecordAsync("/Cases/FilingPacketPdf", ["case.work"], PageRefusalKind.Role, [], changes: true);
        await _recorder.RecordAsync("GET /mugshots/{id:guid}", ["records.read"], refusal: null, []);

        Assert.Collection(_rows.Entries,
            page =>
            {
                Assert.Equal((nameof(AuditKind.View), AuditOutcomes.Denied, "Warning"), (page.Category, page.Outcome, page.Severity));
                Assert.Equal("Refused (module switched off): page Cases.CaseDetails.", page.Message);
                Assert.Equal((Agency, PageRefusalAuditRecorder.EventType), (page.AgencyId!.Value, page.EventType));
                var payload = JsonDocument.Parse(page.Payload).RootElement;
                Assert.Equal(["case.read", "incident.read"], payload.GetProperty("Needs").EnumerateArray().Select(e => e.GetString()));
                Assert.Equal("ModuleSwitchedOff", payload.GetProperty("Refusal").GetString());
            },
            post =>
            {
                // A refused change is a Command row: never a Change row, which records a change that happened.
                Assert.Equal((AuditCategories.Command, nameof(AuditKind.Change)), (post.Category, post.ActionType));
                Assert.Equal("Refused (no permission): page /Cases/FilingPacketPdf.", post.Message);
            },
            endpoint => Assert.Equal("Refused (no permission): endpoint GET /mugshots/{id:guid}.", endpoint.Message));
    }

    [Fact]
    public void Route_values_over_http_are_typed_by_their_constraints_as_the_router_types_them()
    {
        var context = new DefaultHttpContext();
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask,
            RoutePatternFactory.Parse("/x/{RecordNumber:long}/{Id:guid}/{Type}"), 0, EndpointMetadataCollection.Empty, "x"));
        var id = Guid.NewGuid();
        context.Request.RouteValues = new RouteValueDictionary { ["RecordNumber"] = "123456789", ["Id"] = id.ToString(), ["Type"] = "123456789" };

        var values = PageRefusalAuditRecorder.RouteValuesOf(context).ToDictionary(v => v.Key, v => v.Value);

        Assert.Equal(123456789L, values["RecordNumber"]);
        Assert.Equal(id, values["Id"]);
        // No constraint: typed text, which the row scrubs (a nine-digit run reads as an SSN).
        Assert.Equal("123456789", values["Type"]);
    }

    [Fact]
    public void A_page_is_named_by_its_place_under_pages_so_two_of_one_name_differ()
    {
        Assert.Equal("Admin.Logs", PageRefusalAuditRecorder.TargetOf(typeof(Pages.Admin.Logs)));
        Assert.Equal("Super.Logs", PageRefusalAuditRecorder.TargetOf(typeof(Pages.Super.Logs)));
    }

    private sealed class Rows : IAuditWriter
    {
        private readonly List<AuditAccessEntry> _entries = [];

        public IReadOnlyList<AuditAccessEntry> Entries => [.. _entries];

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            _entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class Origin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "203.0.113.4";
        public string? SessionId => "session-7";
    }

    private sealed class Tenant : ITenantProvider
    {
        public Guid GetAgencyId() => Agency;
        public Guid GetJurisdictionId() => Guid.NewGuid();
        public Guid GetUserId() => Guid.NewGuid();
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
