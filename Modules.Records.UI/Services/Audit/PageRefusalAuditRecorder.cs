using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Services.Audit;

/// <summary>
/// Writes the <see cref="AuditOutcomes.Denied"/> row for a refusal decided before any MediatR request runs (roadmap 1.4
/// PR 4c; CJIS AU-2 c (2), unsuccessful attempts to access): a page's, Razor Page's or endpoint's <c>[Authorize]</c>
/// policy refusing a full page load or a call (<see cref="PageRefusalResultHandler"/>), and the Blazor router's
/// NotAuthorized branch refusing a page on in-app navigation (<c>Components/PageNotAuthorized</c>). Found by PR 3's access
/// review: such a refusal never reached <c>AuditBehavior</c>, so it left no trace.
/// </summary>
/// <remarks>
/// <para>What a row says:</para>
/// <list type="bullet">
/// <item>which page or endpoint was refused: a Blazor page by its component's name, a Razor Page by its path, an endpoint
/// by its route template, never the address typed, whose query can hold anything;</item>
/// <item>the permissions it needs, why it was refused (the role, a module the agency switched off, a record type the user
/// cannot read at all) and its route values, scrubbed as typed text (a record number is kept);</item>
/// <item>who, from where, in which session, attributed like any access row (D19).</item>
/// </list>
/// <para>
/// Only a signed-in user's refusal is recorded. A signed-out visitor is sent to sign in, and nothing about the page was
/// tried yet. A row that cannot be written is logged and the refusal stands: there is nothing to withhold.
/// </para>
/// </remarks>
public sealed class PageRefusalAuditRecorder(
    IAuditWriter writer,
    IAuditOrigin origin,
    ITenantProvider tenant,
    IAuditIdentifierTokenizer tokenizer,
    ILogger<PageRefusalAuditRecorder> logger)
{
    /// <summary>The row's <c>EventType</c>: the step that refused, an authorization policy.</summary>
    public const string EventType = "AuthorizationPolicy";

    /// <summary>The longest page or endpoint name the row keeps (the column holds 128).</summary>
    private const int MaxTargetLength = 120;

    /// <summary>Records that the signed-in user was refused <paramref name="target"/>.</summary>
    /// <param name="target">The page or endpoint: <see cref="TargetOf(Type)"/> or <see cref="TargetOf(HttpContext)"/>.</param>
    /// <param name="needs">The permission policies refused, each a permission or several joined by
    /// <see cref="PermissionPolicyProvider.AnySeparator"/>.</param>
    /// <param name="refusal">Why, as the page explained it to the user.</param>
    /// <param name="routeValues">The page's route values.</param>
    /// <param name="changes">True for a request that would have changed something (a POST to a page): the row is then
    /// a <see cref="AuditCategories.Command"/> row rather than a view.</param>
    public async Task RecordAsync(
        string target,
        IEnumerable<string?> needs,
        PageRefusalKind? refusal,
        IEnumerable<KeyValuePair<string, object?>>? routeValues,
        bool changes = false)
    {
        AuditAccessEntry entry;
        try
        {
            entry = Build(target, needs, refusal, routeValues, changes);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not build the audit row for a refused page.");
            entry = Build(target, [], refusal, routeValues: null, changes, unreadable: true);
        }

        try
        {
            // The behavior's bound, never the request's token: a client that goes away does not skip its row.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Audit logging failed for a refused page ({Target}). CJIS AU-5 requires audit staff to be alerted.", entry.RequestName);
        }
    }

    /// <summary>A Blazor page's name, as both the router and a full page load name it.</summary>
    public static string TargetOf(Type pageType) => Bound(pageType.Name);

    /// <summary>
    /// What an HTTP request was refused: a Blazor page by its component, a Razor Page by its path, an endpoint by its
    /// method and route template. Never the path as typed, which the caller chooses.
    /// </summary>
    public static string TargetOf(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.ComponentTypeMetadata>() is { } component)
            return TargetOf(component.Type);
        if (endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.RazorPages.PageActionDescriptor>() is { } page)
            return Bound(page.ViewEnginePath);
        if (endpoint is RouteEndpoint { RoutePattern.RawText: { Length: > 0 } template })
            return Bound($"{context.Request.Method} {template}");
        return Bound($"{context.Request.Method} {endpoint?.DisplayName ?? "(no endpoint)"}");
    }

    private AuditAccessEntry Build(
        string target,
        IEnumerable<string?> needs,
        PageRefusalKind? refusal,
        IEnumerable<KeyValuePair<string, object?>>? routeValues,
        bool changes,
        bool unreadable = false)
    {
        var kind = changes ? AuditKind.Change : AuditKind.View;
        // An endpoint is named "{method} {route}" (TargetOf(HttpContext)); a page by its component or path, with no space.
        var noun = target.Contains(' ', StringComparison.Ordinal) ? "endpoint" : "page";
        var (jurisdictionId, agencyId, userId) = AuditActor.Of(tenant);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            // Permission names from the page's own attributes, never from the request.
            ["Needs"] = needs.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            ["Refusal"] = refusal?.ToString(),
        };
        if (unreadable)
            payload["Unreadable"] = true;
        else if (routeValues is not null)
            payload["RouteValues"] = System.Text.Json.Nodes.JsonNode.Parse(AuditCriteria.SerializeArguments(
                routeValues.Select(v => (v.Key, v.Value)), tokenizer));

        return new AuditAccessEntry
        {
            Category = AuditCategories.Of(kind),
            ActionType = kind.ToString(),
            EventType = EventType,
            RequestName = target,
            Outcome = AuditOutcomes.Denied,
            Severity = "Warning",
            OccurredOnUtc = TruncateToMilliseconds(DateTime.UtcNow),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = origin.Source,
            ClientAddress = origin.ClientAddress,
            SessionId = origin.SessionId,
            CorrelationId = Guid.NewGuid(),
            Message = refusal == PageRefusalKind.ModuleSwitchedOff
                ? $"Refused (module switched off): {noun} {target}."
                : $"Refused (no permission): {noun} {target}.",
            Payload = System.Text.Json.JsonSerializer.Serialize(payload),
        };
    }

    private static string Bound(string text) => text.Length <= MaxTargetLength ? text : text[..MaxTargetLength];

    private static DateTime TruncateToMilliseconds(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}
