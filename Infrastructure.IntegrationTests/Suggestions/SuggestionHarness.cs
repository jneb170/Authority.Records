using Infrastructure.IntegrationTests.Calls;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Suggestions made by the inbound worker from imported calls (roadmap 1G.0 PR 5b) and answered through the real pipeline, with every
/// request's audit row captured. A test can make the user a demo visitor.
/// </summary>
public abstract class SuggestionHarness : CallHarness
{
    protected readonly CapturingAuditWriter Audit = new();

    /// <summary>True: whoever acts is a visitor of the public demo.</summary>
    protected bool DemoVisitor { get; set; }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(Audit);
        var user = services.Last(d => d.ServiceType == typeof(ICurrentUserContext)).ImplementationFactory!;
        services.AddScoped(sp => DemoVisitor ? new DemoUser((ICurrentUserContext)user(sp)) : (ICurrentUserContext)user(sp));
    }

    /// <summary>A call dispatch says needs a report: <see cref="CallHarness.Row"/> with the disposition RPT.</summary>
    protected static Row Needed(string number) => new(number) { Dispo = "RPT" };

    /// <summary>
    /// Sets the connection's rule for <paramref name="kind"/> as the administrator, at the revision it has (roadmap 1G.0 PR 22): on, or
    /// back to "a person decides". Every kind is off unless somebody chooses otherwise.
    /// </summary>
    protected async Task<InterfaceAcceptanceChange> RuleAsync(
        InterfaceConnection connection, string kind, bool on = true, IReadOnlyDictionary<string, int>? options = null)
    {
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        return await Send(new SetInterfaceAcceptanceCommand(
            connection.Id, kind, on ? InterfaceAcceptancePosition.On : InterfaceAcceptancePosition.Off, options,
            shown.Kinds.Single(k => k.Kind == kind).Revision));
    }

    /// <summary>Has draft reports made from the connection's calls (D17, the kind "draft reports from calls").</summary>
    protected Task DraftsOnAsync(InterfaceConnection connection, bool on = true) => RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft, on);

    /// <summary>The connection's rules as stored.</summary>
    protected async Task<List<InterfaceConnectionAcceptance>> StoredRulesAsync(Guid connectionId)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().AsNoTracking().Where(r => r.ConnectionId == connectionId)
            .OrderBy(r => r.Kind).ToListAsync();
    }

    /// <summary>Stores agency A's value of a setting.</summary>
    protected async Task SettingAsync(string key, string value)
    {
        await using var db = CreateDb();
        if (await db.AgencyConfigurations.SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == key) is { } stored)
            stored.Update(value);
        else
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// One pass of the worker that makes the drafts, or of <paramref name="workers"/> at once, with no signed-in user, as the host runs
    /// it. Returns how many it made or left to a person.
    /// </summary>
    protected Task<int> MakeDraftsAsync(int workers = 1) => MakeDraftsAsync(new AcceptanceWorkerOptions(), workers);

    protected Task<int> MakeDraftsAsync(AcceptanceWorkerOptions options, int workers = 1) => AsTheHost(async () => (await Task.WhenAll(Enumerable.Range(0, workers)
        .Select(_ => new AcceptanceWorker(Provider, new StartedLifetime(), Options.Create(options), Time, Logs.Factory.CreateLogger<AcceptanceWorker>())
            .RunOnceAsync(CancellationToken.None)))).Sum());

    /// <summary>The queue as the acting user sees it.</summary>
    protected Task<SuggestionPageDto> QueueAsync(SuggestionQueueView view = SuggestionQueueView.Open) => Send(new GetSuggestionsPageQuery(view));

    /// <summary>The suggestions of agency A as stored, in the order they were made, whoever may see them.</summary>
    protected async Task<List<InterfaceSuggestion>> StoredSuggestionsAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceSuggestions.IgnoreQueryFilters().AsNoTracking().OrderBy(s => s.MadeUtc).ThenBy(s => s.Kind).ToListAsync();
    }

    protected async Task<InterfaceSuggestion> StoredSuggestionAsync() => Assert.Single(await StoredSuggestionsAsync());

    /// <summary>What a suggestion proposes for <paramref name="field"/>.</summary>
    protected static string? Proposed(InterfaceSuggestion suggestion, string field) => suggestion.Proposed.SingleOrDefault(v => v.Field == field)?.Value;

    protected static string[] Fields(InterfaceSuggestion suggestion) => suggestion.Proposed.Select(v => v.Field).ToArray();

    /// <summary>The report as stored, deleted or not.</summary>
    protected async Task<Incident> ReportAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == id);
    }

    protected async Task<List<Incident>> ReportsAsync()
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().AsNoTracking().OrderBy(i => i.RecordNumber).ToListAsync();
    }

    /// <summary>A report <paramref name="user"/> starts from the call, as the calls list starts one, with a place when given.</summary>
    protected async Task<Guid> StartAsync(Guid user, string callNumber, Guid? locationId = null)
    {
        As(user);
        var number = await Send(new CreateIncidentCommand(Details(), FromCallId: (await StoredCallAsync(callNumber)).Id, LocationId: locationId));
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == number && i.AgencyId == AgencyA)).Id;
    }

    /// <summary>Opens the draft as the acting user, in an agency that asks for nothing before one is opened (#123).</summary>
    protected async Task OpenAsync(Guid report)
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
            await db.SaveChangesAsync();
        }
        await Send(new OpenIncidentCommand(report));
    }

    /// <summary>Submits the draft for review as the acting user, in an agency that reviews reports and asks for nothing else first.</summary>
    protected async Task<Guid> SubmitAsync(Guid report)
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
            (await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.ReportApprovalRequired))
                .Update(ReportApprovalTypes.Incident);
            await db.SaveChangesAsync();
        }
        return await Send(new SubmitIncidentForReviewCommand(report));
    }

    /// <summary>What the audit log says happened to the report, by <paramref name="user"/> when given.</summary>
    protected async Task<List<string>> HistoryAsync(Guid report, Guid? user = null)
    {
        await using var db = CreateDb();
        var id = report.ToString();
        return await db.AuditLogReadModels.AsNoTracking().Where(a => (a.AggregateId == report || a.Payload.Contains(id)) && (user == null || a.UserId == user))
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
    }

    /// <summary>Accepts the suggestion as the acting user, of the values it now proposes and against the report as it stands.</summary>
    protected async Task<AcceptedSuggestionDto> AcceptAsync(Guid suggestionId, SuggestedReportValues? values = null)
    {
        var read = (await Send(new GetSuggestionQuery(suggestionId)))!;
        return await Send(new AcceptSuggestionCommand(suggestionId, read.Suggestion.Revision, values, read.Report?.Version));
    }

    private sealed class DemoUser(ICurrentUserContext inner) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => inner.IsInRole(roleName);
        public bool HasPermission(string permission) => inner.HasPermission(permission);
        public PermissionScope? ScopeOf(string permission) => inner.ScopeOf(permission);
        public bool IsDemoUser => true;
    }
}
