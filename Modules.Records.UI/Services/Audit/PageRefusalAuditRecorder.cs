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
/// <para>
/// One attempt, one row. A page load is answered over HTTP first (the authorization middleware, or a prerender), and its
/// circuit then routes the same address again: a page refused as not found answers 404 and leaves the browser on that
/// address, and a prerendered refusal renders again in the circuit. So a refusal the circuit renders is coalesced with an
/// identical one the same session recorded over HTTP within <see cref="AuditReadCoalescer.Window"/> (D18): same session
/// (or user), source and address, agency, kind, page and route values. The HTTP row covers that one render only
/// (<see cref="AuditReadCoalescer.TryConsume"/>). A refusal recorded over HTTP is always written, and so is every other
/// in-app navigation the circuit refuses, the same page clicked again included.
/// </para>
/// <para>
/// The record a refused page is about is named as the row's subject, as a refused view names its record: a page's
/// <c>RecordNumber</c> by its folder (an arrest's page, an incident's, a citation's, a name's or location's; a case page
/// is found by its incident's number), an <c>IncidentRecordNumber</c> as the incident, and on a classic redirect a number
/// named by its record type (<c>ArrestRecordNumber</c> and the like) as that record.
/// </para>
/// </remarks>
public sealed class PageRefusalAuditRecorder(
    IAuditWriter writer,
    IAuditOrigin origin,
    ITenantProvider tenant,
    IAuditIdentifierTokenizer tokenizer,
    AuditReadCoalescer coalescer,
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
    /// <param name="inCircuit">True for a refusal the Blazor circuit rendered, which is coalesced with its HTTP twin.</param>
    /// <param name="circuitFollows">True for an HTTP refusal whose circuit will route the same address again: a page
    /// refused as not found (404, the browser stays on it) or a prerender. Only such a row covers the circuit's render; one
    /// answered by a redirect elsewhere (the role or module message) or by a 403 never meets one.</param>
    public async Task RecordAsync(
        string target,
        IEnumerable<string?> needs,
        PageRefusalKind? refusal,
        IEnumerable<KeyValuePair<string, object?>>? routeValues,
        bool changes = false,
        bool inCircuit = false,
        bool circuitFollows = false)
    {
        var values = routeValues?.ToList();
        AuditAccessEntry entry;
        try
        {
            entry = Build(target, needs, refusal, values, changes);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not build the audit row for a refused page.");
            entry = Build(target, [], refusal, routeValues: null, changes, unreadable: true);
        }

        var key = CoalesceKey(entry, values);
        if (inCircuit && key is not null && coalescer.TryConsume(key))
            return;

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
            return;
        }

        // Only a refusal recorded over HTTP whose circuit routes the address again is one the circuit's render repeats;
        // one the circuit recorded, or one answered elsewhere, never covers a later navigation. Remembered once written,
        // so a lost row never hides its twin.
        if (!inCircuit && circuitFollows && key is not null)
            coalescer.Remember(key);
    }

    /// <summary>
    /// What makes two refusals the same attempt; null when the route values cannot be compared, which is never coalesced.
    /// The route values in full, as an in-memory digest, each in invariant text: a record number typed from the route's
    /// constraint over HTTP (<see cref="RouteValuesOf"/>) compares with the router's.
    /// </summary>
    private static string? CoalesceKey(AuditAccessEntry entry, IReadOnlyList<KeyValuePair<string, object?>>? routeValues)
    {
        try
        {
            // The router adds a null for each parameter of the page's other templates (CitationDetails' IncidentRecordNumber
            // when reached at /citations/{n}); HTTP has none. A null names nothing, so it is left out of both.
            var values = string.Join('\n', (routeValues ?? [])
                .Where(v => v.Value is not null)
                .OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => $"{v.Key}={Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture)}"));
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(values)));
            var who = $"{entry.SessionId ?? entry.UserId?.ToString() ?? "system"}@{entry.Source}:{entry.ClientAddress}";
            return $"page-refusal\n{who}\n{entry.AgencyId}\n{entry.Category}\n{entry.RequestName}\n{digest}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A request's route values, each typed by its route constraint as the Blazor router types it (<c>long</c>,
    /// <c>int</c>, <c>guid</c>, <c>bool</c>): over HTTP they are text, so a nine-digit record number would otherwise read as
    /// an SSN and be scrubbed, where the router's row keeps it. A value with no such constraint stays text, scrubbed as
    /// typed text.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, object?>> RouteValuesOf(HttpContext context)
    {
        var pattern = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern;
        var values = new List<KeyValuePair<string, object?>>();
        foreach (var (name, value) in context.Request.RouteValues)
        {
            var constraints = pattern?.GetParameter(name)?.ParameterPolicies.Select(p => p.Content).ToList() ?? [];
            var text = value as string;
            object? typed = text is null ? value
                : constraints.Contains("long") && long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l) ? l
                : constraints.Contains("int") && int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i) ? i
                : constraints.Contains("guid") && Guid.TryParse(text, out var g) ? g
                : constraints.Contains("bool") && bool.TryParse(text, out var b) ? b
                : text;
            values.Add(new(name, typed));
        }
        return values;
    }

    /// <summary>
    /// A Blazor page's name, as both the router and a full page load name it: its type under <c>Pages</c>
    /// (<c>Admin.Logs</c>, <c>Super.Logs</c>), so two pages of one name are told apart.
    /// </summary>
    public static string TargetOf(Type pageType)
    {
        const string pages = "Modules.Records.UI.Pages.";
        var name = pageType.FullName ?? pageType.Name;
        return Bound(name.StartsWith(pages, StringComparison.Ordinal) ? name[pages.Length..] : pageType.Name);
    }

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
        IReadOnlyList<KeyValuePair<string, object?>>? routeValues,
        bool changes,
        bool unreadable = false)
    {
        var kind = changes ? AuditKind.Change : AuditKind.View;
        var subjects = unreadable ? [] : SubjectsOf(target, routeValues);
        var about = subjects.Count > 0 && subjects[0].RecordNumber is { } number
            ? $" ({subjects[0].RecordType.ToLowerInvariant()} {number})"
            : "";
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
            Subjects = subjects,
            Message = refusal == PageRefusalKind.ModuleSwitchedOff
                ? $"Refused (module switched off): {noun} {target}{about}."
                : $"Refused (no permission): {noun} {target}{about}.",
            Payload = System.Text.Json.JsonSerializer.Serialize(payload),
        };
    }

    /// <summary>The record type a page folder's <c>RecordNumber</c> names: a case page is found by its incident's number.</summary>
    private static readonly Dictionary<string, string> RecordOfFolder = new(StringComparer.Ordinal)
    {
        ["Arrests"] = AuditSubjects.Arrest,
        ["Citations"] = AuditSubjects.Citation,
        ["Incidents"] = AuditSubjects.Incident,
        ["Cases"] = AuditSubjects.Incident,
        ["Names"] = AuditSubjects.Name,
        ["Locations"] = AuditSubjects.Location,
    };

    /// <summary>
    /// The record type a route value named for it names, on a page or an endpoint (an <c>IncidentRecordNumber</c> apart,
    /// named after the record it led to): a classic redirect names each record number by its type
    /// (<c>ClassicRedirects.Row</c>), so its refusal names the record as the removed page's did.
    /// </summary>
    private static readonly Dictionary<string, string> RecordOfRouteValue = new(StringComparer.Ordinal)
    {
        ["ArrestRecordNumber"] = AuditSubjects.Arrest,
        ["CitationRecordNumber"] = AuditSubjects.Citation,
        ["NameRecordNumber"] = AuditSubjects.Name,
        ["LocationRecordNumber"] = AuditSubjects.Location,
    };

    /// <summary>
    /// The records a refused Blazor page is about, from its typed route values; none for a Razor Page. An endpoint names
    /// only its record numbers named by type: a classic redirect keeps the removed page's route values under those names,
    /// so its refusal names the records as the page's did (<c>ClassicRedirects</c>, classic retirement A1 and B3), the
    /// record first and an incident it was reached through after it.
    /// </summary>
    private static List<AuditSubject> SubjectsOf(string target, IReadOnlyList<KeyValuePair<string, object?>>? routeValues)
    {
        var subjects = new List<AuditSubject>();
        var endpoint = target.Contains(' ', StringComparison.Ordinal);
        var dot = target.IndexOf('.', StringComparison.Ordinal);
        if (routeValues is null || (!endpoint && (dot <= 0 || target.Contains('/', StringComparison.Ordinal))))
            return subjects;

        foreach (var (name, value) in routeValues)
        {
            if (value is not long number)
                continue;
            if (name == "RecordNumber" && !endpoint && RecordOfFolder.TryGetValue(target[..dot], out var recordType))
                subjects.Insert(0, AuditSubject.ByNumber(recordType, number));
            else if (name == "IncidentRecordNumber")
                subjects.Add(AuditSubject.ByNumber(AuditSubjects.Incident, number));
            else if (RecordOfRouteValue.TryGetValue(name, out var typed))
                subjects.Insert(0, AuditSubject.ByNumber(typed, number));
        }
        return subjects;
    }

    private static string Bound(string text) => text.Length <= MaxTargetLength ? text : text[..MaxTargetLength];

    private static DateTime TruncateToMilliseconds(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}
