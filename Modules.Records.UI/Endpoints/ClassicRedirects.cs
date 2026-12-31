using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Net.Http.Headers;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// The addresses of the classic Blazor pages the React app replaced (<c>Documents/classic-retirement-plan.md</c>, group
/// A, and group B's ports), each answered with a redirect to its React screen under <see cref="WebAppEndpoints.BasePath"/>, so a bookmark, a
/// link in an e-mail or a sign-in's return address still arrives. The site's root is one of them: the classic home is
/// removed, and every sign-in without a return address lands there. The owner keeps the table indefinitely (ruling of 9
/// December, about 17:30 UTC, <c>Documents/rulings/process.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// A row keeps the permission policies its page carried (the plan's attack notes, finding 4). A signed-out visitor is
/// challenged to the sign-in page with the classic address as the return address, and comes back through the redirect.
/// A signed-in user the page refused is refused the same way, by <see cref="Authorization.PageRefusalResultHandler"/>:
/// the access-denied page with the role or module message, or a 404 for a record type they cannot read at all, and a
/// <c>Denied</c> row in the audit trail naming the row by its method and route template (CJIS AU-2), never the address
/// typed.
/// </para>
/// <para>
/// The answer cannot leave the site (finding 6): the target is a fixed template (a React screen's, or for the root a Super
/// page's); a route value is written only from a <c>long</c> route constraint, as a number; a query parameter is passed
/// on only when the row lists it and its value is a short word (a value the React screen does not know falls back to its
/// default there), or a classic switch the row maps is written as the React screen's own with a fixed value, never the raw
/// query string and never a return address; a route value the row names as a word (the picklist page's type, B5) is
/// written only when it is a short word too, and otherwise the caller goes to the row's other target; the request's
/// <c>PathBase</c> is kept. A temporary redirect, never cached
/// (finding 8): a permanent one would outlive a rollback to an image where the classic page is the only one.
/// </para>
/// <para>
/// No lookup and no MediatR request. A row with two targets chooses from the caller's permissions alone, never from a
/// record (finding 7): the nested create forms take an incident's number, the React create forms its id, so they land
/// on the incident, where the Add buttons are; a caller the page admitted without <c>incident.read</c> gets the plain
/// create form, as the classic page treated them. The site's root, where every sign-in without a return address lands,
/// sends a Super user to the Super pages, as the classic layout did, and everyone else to the React app's start (finding 9),
/// which is their starting screen (roadmap 3.11 PR 11).
/// </para>
/// </remarks>
public static class ClassicRedirects
{
    /// <summary>
    /// One removed classic route. <paramref name="Target"/> may name <paramref name="Route"/>'s parameters, which must
    /// carry the <c>long</c> constraint unless <paramref name="Words"/> names them; <paramref name="Otherwise"/> is the
    /// target for a caller without <paramref name="TargetNeeds"/>, or for a value of <paramref name="Words"/> that is not a
    /// word.
    /// </summary>
    /// <param name="Route">The classic page's route template, but a record number is named by its record type
    /// (<c>IncidentRecordNumber</c>, <c>ArrestRecordNumber</c>, <c>CitationRecordNumber</c>, <c>NameRecordNumber</c>,
    /// <c>LocationRecordNumber</c>), so a refusal names the record as the page's did (<c>PageRefusalAuditRecorder</c>).</param>
    /// <param name="Target">Where it goes now: a screen under <see cref="WebAppEndpoints.BasePath"/>, or for the root, a
    /// Super user's page, which stays on the server.</param>
    /// <param name="Policies">The page's <c>[Authorize]</c> policies, every one required, as on the page; none for a page
    /// that asked only for a signed-in user.</param>
    /// <param name="Query">The query parameters passed on, by name.</param>
    /// <param name="TargetNeeds">The permission <paramref name="Target"/> needs, when it needs more than the policies.</param>
    /// <param name="Otherwise">The target for a caller without <paramref name="TargetNeeds"/>, or when a route value
    /// <paramref name="Words"/> names is not a word.</param>
    /// <param name="Switches">The page's on-off query parameters the React screen reads under its own name, classic name to
    /// React name: written <c>{name}=1</c> when the classic value reads as true, as the page read it, and left out otherwise.</param>
    /// <param name="Words">The route values that are text, not a record number (the picklist page's type): each written into
    /// <paramref name="Target"/> as it is when it is a short word (letters, digits, '-' or '_', as a query value passed on
    /// must be), and the caller sent to <paramref name="Otherwise"/> when it is not.</param>
    public sealed record Row(
        string Route,
        string Target,
        IReadOnlyList<string> Policies,
        IReadOnlyList<string>? Query = null,
        string? TargetNeeds = null,
        string? Otherwise = null,
        IReadOnlyDictionary<string, string>? Switches = null,
        IReadOnlyList<string>? Words = null);

    /// <summary>The longest query value passed on: the values a row passes on are short words.</summary>
    private const int MaxQueryValueLength = 40;

    /// <summary>
    /// Every removed route (classic retirement A1: the home page, and the incident, arrest and citation lists and create
    /// forms; A2: the location list and create form, the case list and the name create form; B17: the case page; B1: the
    /// Users page; B3: the five Relationships pages; A4: the location page; B4: the incident page; B5: the two Picklists
    /// pages and the Charges page; B6: the citation page and its Texas print page; B8: the name list and the name page; B9:
    /// the possible duplicate queue and the merge page; B10: the name print page; B11: the arrest page; and the Roles page,
    /// roadmap 1.3R PR 6).
    /// </summary>
    public static readonly IReadOnlyList<Row> Rows =
    [
        // The classic home asked only for a signed-in user. A Super user, who holds no agency's permissions, went from it
        // (and from any classic page outside /super) to the jurisdictions page; super.jurisdictions is held exactly by the
        // Super role (RolePermissions.IsGrantedInJurisdiction), and is what that page asks for.
        new("/", "/super/jurisdictions", [], TargetNeeds: Permissions.SuperJurisdictions, Otherwise: WebAppEndpoints.StartPath),
        new("/incidents", "/app/incidents", [Permissions.IncidentRead]),
        new("/incidents/create", "/app/incidents/new", [Permissions.IncidentWrite]),
        new("/arrests", "/app/arrests", [Permissions.ArrestRead]),
        new("/arrests/create", "/app/arrests/new", [Permissions.ArrestWrite]),
        // The classic home (removed in A1b) linked here with ?issued=correction, so a saved link may carry it; the React
        // list reads the same parameter.
        new("/citations", "/app/citations", [Permissions.CitationRead], Query: ["issued"]),
        new("/citations/create", "/app/citations/new", [Permissions.CitationWrite]),
        new("/incidents/{IncidentRecordNumber:long}/arrests/create", "/app/incidents/by-number/{IncidentRecordNumber}",
            [Permissions.ArrestWrite], TargetNeeds: Permissions.IncidentRead, Otherwise: "/app/arrests/new"),
        new("/incidents/{IncidentRecordNumber:long}/citations/create", "/app/incidents/by-number/{IncidentRecordNumber}",
            [Permissions.CitationWrite], TargetNeeds: Permissions.IncidentRead, Otherwise: "/app/citations/new"),
        // The classic location list asked only for a signed-in user, as the home did; its list request needs location.read.
        new("/locations", "/app/locations", []),
        new("/locations/create", "/app/locations/new", [Permissions.LocationWrite]),
        // A case is the follow-up of an incident and shows it, so the classic list asked for incident.read as well
        // (RecordAccess.CanReadCases). Its tabs linked to ?queue=<tab>, so a saved link may carry it; the React list reads the
        // same parameter, with the same lower-case names.
        new("/cases", "/app/cases", [Permissions.CaseRead, Permissions.IncidentRead], Query: ["queue"]),
        new("/names/create", "/app/names/new", [Permissions.NameWrite]),
        // The case page, found by its incident's number (B17), with the case list's two policies, as the page asked. The
        // React route reads the incident and replaces itself with the case's own address. The page called the number
        // RecordNumber and its refusals named the incident; the row's IncidentRecordNumber keeps them naming it.
        new("/incidents/{IncidentRecordNumber:long}/case", "/app/cases/by-incident/{IncidentRecordNumber}",
            [Permissions.CaseRead, Permissions.IncidentRead]),
        // The Users page (B1), with its admin.users policy; it read no query parameter, so none is passed on.
        new("/admin/users", "/app/admin/users", [Permissions.AdminUsers]),
        // The Roles page (1.3R PR 6); it read no query parameter. Its admin.roles policy, or audit.read, whose holder reads the
        // React screens and changes nothing on them (1.3R PR 7).
        new("/admin/roles", "/app/admin/roles", [PermissionPolicyProvider.AnyOf(Permissions.AdminRoles, Permissions.AuditRead)]),
        // The Relationships pages (B3), each with its page's policy; the name and location pages named none. The React
        // screen is found by the record's number. The nested arrest and citation addresses carried the incident's number
        // too, which the screen does not need: their refusals still name both, as the pages' did.
        new("/incidents/{IncidentRecordNumber:long}/relationships", "/app/incidents/by-number/{IncidentRecordNumber}/relationships",
            [Permissions.IncidentRead]),
        new("/arrests/{ArrestRecordNumber:long}/relationships", "/app/arrests/by-number/{ArrestRecordNumber}/relationships",
            [Permissions.ArrestRead]),
        new("/incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}/relationships",
            "/app/arrests/by-number/{ArrestRecordNumber}/relationships", [Permissions.ArrestRead]),
        new("/citations/{CitationRecordNumber:long}/relationships", "/app/citations/by-number/{CitationRecordNumber}/relationships",
            [Permissions.CitationRead]),
        new("/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}/relationships",
            "/app/citations/by-number/{CitationRecordNumber}/relationships", [Permissions.CitationRead]),
        new("/names/{NameRecordNumber:long}/relationships", "/app/names/by-number/{NameRecordNumber}/relationships", []),
        new("/locations/{LocationRecordNumber:long}/relationships", "/app/locations/by-number/{LocationRecordNumber}/relationships", []),
        // The location page (A4), which named no policy: reading a location is the request's (location.read), as it is
        // the React screen's. Its ?autoModify=true is not passed on: only the classic create form sent it, and that went in A2.
        new("/locations/{LocationRecordNumber:long}", "/app/locations/by-number/{LocationRecordNumber}", []),
        // The incident page (B4), with its incident.read policy. Its ?autoModify=true opened it in Modify, as the React
        // screen's ?edit=1 opens it editing: as Modify, on arrival, if the reader may write (an approved report asks why
        // first, as the page did); else it opens to read.
        new("/incidents/{IncidentRecordNumber:long}", "/app/incidents/by-number/{IncidentRecordNumber}", [Permissions.IncidentRead],
            Switches: new Dictionary<string, string> { ["autoModify"] = "edit" }),
        // The Picklists pages (B5), each with its admin.picklists policy. The list's type is a word, never a number: written
        // as it is when it is one (an unknown type is the React screen's "not a picklist"), anything else lands on the
        // list. The page read no query parameter, so none is passed on.
        new("/admin/picklists", "/app/admin/picklists", [Permissions.AdminPicklists]),
        new("/admin/picklists/{PicklistType}", "/app/admin/picklists/{PicklistType}", [Permissions.AdminPicklists],
            Otherwise: "/app/admin/picklists", Words: ["PicklistType"]),
        // The Charges page (B5b), with its one policy met by either permission: charge.seed (a Supervisor, who browses the
        // catalog) or admin.charges (who changes it). The page read no query parameter.
        new("/admin/charges", "/app/admin/charges", [PermissionPolicyProvider.AnyOf(Permissions.ChargeSeed, Permissions.AdminCharges)]),
        // The citation page and its print page (B6), each with its citation.read policy, land on the React citation, found
        // by its number. The page opened under an incident carried that incident's number too, which the screen does not
        // need: its refusal still names both, as the page's did. The page's ?autoModify=true is not passed on: the React
        // citation has no switch to carry it to, so it opens to read and is put in Modify by its own button. The print
        // page's ?size= is not either: the React citation's Print offers both sizes of the server's PDF.
        new("/citations/{CitationRecordNumber:long}", "/app/citations/by-number/{CitationRecordNumber}", [Permissions.CitationRead]),
        new("/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}", "/app/citations/by-number/{CitationRecordNumber}",
            [Permissions.CitationRead]),
        new("/citations/{CitationRecordNumber:long}/texas-print", "/app/citations/by-number/{CitationRecordNumber}", [Permissions.CitationRead]),
        // The name list and the name page (B8), which named no policy, as the location pages did: reading names is the
        // requests' (name.read), as it is the React screens'. The list read no query parameter. The page's ?autoModify=true
        // is not passed on: only the classic create form sent it, and that went in A2; the React name is put in Modify by
        // its own button.
        new("/names", "/app/names", []),
        new("/names/{NameRecordNumber:long}", "/app/names/by-number/{NameRecordNumber}", []),
        // The possible duplicate queue and the merge page (B9), each with its name.merge policy. The queue read no query
        // parameter (its tab and page were the page's own state). The merge page's ?first= and ?second= are the two names'
        // record numbers, which the React screen reads under the same names: passed on, as the duplicate queue and the
        // name page linked them; a value that is not a number is the screen's to drop.
        new("/names/duplicates", "/app/names/duplicates", [Permissions.NameMerge]),
        new("/names/merge", "/app/names/merge", [Permissions.NameMerge], Query: ["first", "second"]),
        // The name print page (B10), with its two policies: the React name, whose "Print report" gives the record as a PDF.
        // The page printed as it opened; the screen prints when asked, so arriving logs no print.
        new("/names/{NameRecordNumber:long}/print", "/app/names/by-number/{NameRecordNumber}", [Permissions.NameRead, Permissions.RecordsPrint]),
        // The arrest page (B11), the last classic record page, with its arrest.read policy, lands on the React arrest, found
        // by its number. The page opened under an incident carried that incident's number too, which the screen does not
        // need: its refusal still names both, as the page's did. Its ?autoModify=true opened it in Modify, as the React
        // screen's ?modify=1 does (on arrival, when the reader may write and nobody else holds the arrest; else it opens
        // to read); the by-number route carries it on.
        new("/arrests/{ArrestRecordNumber:long}", "/app/arrests/by-number/{ArrestRecordNumber}", [Permissions.ArrestRead],
            Switches: new Dictionary<string, string> { ["autoModify"] = "modify" }),
        new("/incidents/{IncidentRecordNumber:long}/arrests/{ArrestRecordNumber:long}", "/app/arrests/by-number/{ArrestRecordNumber}",
            [Permissions.ArrestRead], Switches: new Dictionary<string, string> { ["autoModify"] = "modify" }),
    ];

    /// <summary>Maps each row as a GET and HEAD endpoint. Beside <see cref="WebAppEndpoints.MapWebApp"/>.</summary>
    public static IEndpointRouteBuilder MapClassicRedirects(this IEndpointRouteBuilder endpoints)
    {
        foreach (var row in Rows)
        {
            endpoints.MapMethods(row.Route, [HttpMethods.Get, HttpMethods.Head],
                    (HttpContext context, IAuthorizationService authorization) => RedirectAsync(context, row, authorization))
                .RequireAuthorization([.. AuthorizeDataOf(row)])
                .ExcludeFromDescription();
        }
        return endpoints;
    }

    /// <summary>
    /// What <paramref name="row"/>'s endpoint requires: each of its page's policies, or, for a page that named none, a
    /// signed-in user (the default policy), as <c>Pages/_Imports.razor</c>'s <c>[Authorize]</c> asked of every page. Never
    /// anonymous.
    /// </summary>
    public static IReadOnlyList<AuthorizeAttribute> AuthorizeDataOf(Row row) =>
        row.Policies.Count == 0 ? [new AuthorizeAttribute()] : [.. row.Policies.Select(p => new AuthorizeAttribute { Policy = p })];

    private static async Task<IResult> RedirectAsync(HttpContext context, Row row, IAuthorizationService authorization)
    {
        var target = row.Target;
        if (row.TargetNeeds is { } needs && !(await authorization.AuthorizeAsync(context.User, needs)).Succeeded)
            target = row.Otherwise ?? throw new InvalidOperationException($"{row.Route} names no target without {needs}.");
        if (!WordsAreWords(row, context.Request.RouteValues))
            target = row.Otherwise ?? throw new InvalidOperationException($"{row.Route} names no target for a value that is not a word.");

        context.Response.Headers[HeaderNames.CacheControl] = "no-store";
        return Results.Redirect(LocationOf(context.Request, row, target));
    }

    /// <summary>The redirect's address: <paramref name="target"/> under the request's path base, its route values and the
    /// row's query parameters written in.</summary>
    internal static string LocationOf(HttpRequest request, Row row, string target) =>
        request.PathBase + Fill(target, request.RouteValues, row.Words) + QueryOf(row, request.Query);

    /// <summary>Whether each route value <paramref name="row"/> names as a word is one (<see cref="IsWord"/>).</summary>
    internal static bool WordsAreWords(Row row, RouteValueDictionary values) =>
        (row.Words ?? []).All(name => values.TryGetValue(name, out var value) && value is string text && IsWord(text));

    /// <summary>
    /// <paramref name="target"/> with each <c>{name}</c> replaced by that route value: as a number, or, for a name in
    /// <paramref name="words"/>, as the word it is. Only a value the route's <c>long</c> constraint admitted, or a word,
    /// reaches here; anything else fails rather than be written into an address.
    /// </summary>
    internal static string Fill(string target, RouteValueDictionary values, IReadOnlyList<string>? words = null)
    {
        foreach (var (name, value) in values)
        {
            var placeholder = "{" + name + "}";
            if (!target.Contains(placeholder, StringComparison.Ordinal))
                continue;
            if (words?.Contains(name, StringComparer.Ordinal) == true)
            {
                if (value is not string word || !IsWord(word))
                    throw new InvalidOperationException($"The route value {name} is not a word.");
                target = target.Replace(placeholder, word, StringComparison.Ordinal);
                continue;
            }
            // The constraint's own parse (LongRouteConstraint), so whatever it admitted is written back as the plain number.
            if (!long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                throw new InvalidOperationException($"The route value {name} is not a record number.");
            target = target.Replace(placeholder, number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        if (target.Contains('{', StringComparison.Ordinal))
            throw new InvalidOperationException($"{target} names a route value the route does not carry.");
        return target;
    }

    /// <summary>
    /// The row's listed parameters whose value is a short word (letters, digits, '-' or '_'), first value each, then each
    /// switch whose first value reads as true (<see cref="bool.TryParse(string?, out bool)"/>, as the page bound it), as
    /// its React name with the value 1.
    /// </summary>
    internal static string QueryOf(Row row, IQueryCollection query)
    {
        var kept = new List<string>();
        foreach (var name in row.Query ?? [])
        {
            if (query.TryGetValue(name, out var values) && values.FirstOrDefault() is { } value && IsWord(value))
                kept.Add($"{name}={value}");
        }
        foreach (var (classic, react) in row.Switches ?? new Dictionary<string, string>())
        {
            if (query.TryGetValue(classic, out var values) && bool.TryParse(values.FirstOrDefault(), out var on) && on)
                kept.Add($"{react}=1");
        }
        return kept.Count == 0 ? "" : "?" + string.Join('&', kept);
    }

    private static bool IsWord(string value) =>
        value.Length is > 0 and <= MaxQueryValueLength
        && value.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');
}
