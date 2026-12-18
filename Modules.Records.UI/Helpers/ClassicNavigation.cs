using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Modules.Records.UI.Endpoints;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// A navigation in code from a classic page that may go to the React app (classic retirement A1, finding 3). The Blazor
/// router shows "not found" in place for an address it has no page for when the navigation was made in code
/// (<c>Routes.razor</c>); only a clicked link is loaded from the server. The React app's addresses (<c>/app/…</c>) and the
/// removed pages' (<c>Endpoints/ClassicRedirects</c>) are such addresses, so a navigation in code to one loads it from the
/// server.
/// </summary>
public static class ClassicNavigation
{
    /// <summary>
    /// The removed pages' routes (<see cref="ClassicRedirects.Rows"/>), matched by shape and by their record numbers: a
    /// value under a <c>long</c> constraint must be a number, so a classic page still served beside a redirect stays the
    /// Blazor router's (<c>/names/duplicates</c> and <c>/names/merge</c> were, beside <c>/names/{n}</c>, from B8 until
    /// they became redirects themselves in B9).
    /// </summary>
    private static readonly (TemplateMatcher Matcher, string[] Numbers)[] RedirectRoutes =
    [
        .. ClassicRedirects.Rows.Select(r => TemplateParser.Parse(r.Route)).Select(t => (
            new TemplateMatcher(t, new RouteValueDictionary()),
            t.Parameters.Where(p => p.InlineConstraints.Any(c => c.Constraint == "long")).Select(p => p.Name!).ToArray())),
    ];

    /// <summary>
    /// True for an address the Blazor router does not serve: the React app at <c>/app</c> and below, a removed page's
    /// address (a redirect there), or another site.
    /// </summary>
    public static bool LoadsFromServer(NavigationManager nav, string uri)
    {
        var absolute = nav.ToAbsoluteUri(uri).AbsoluteUri;
        if (!absolute.StartsWith(nav.BaseUri, StringComparison.OrdinalIgnoreCase))
            return true;
        var path = nav.ToBaseRelativePath(absolute).Split('?', '#')[0];
        return path.Equals("app", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("app/", StringComparison.OrdinalIgnoreCase)
            || RedirectRoutes.Any(r => Matches(r.Matcher, r.Numbers, "/" + path));
    }

    private static bool Matches(TemplateMatcher matcher, string[] numbers, string path)
    {
        var values = new RouteValueDictionary();
        return matcher.TryMatch(path, values)
            && numbers.All(n => long.TryParse(values[n] as string, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }
}

/// <summary>
/// Leaving a page that holds a <see cref="Microsoft.AspNetCore.Components.Routing.NavigationLock"/> for an address
/// loaded from the server (<see cref="ClassicNavigation.LoadsFromServer"/>). The lock's browser prompt
/// (<c>ConfirmExternalNavigation</c>) is turned off only in its after-render step, so a full load started in the same
/// handler that saved or discarded the edits would meet the browser's own "Leave site?" question. The load therefore
/// waits for the page's next render: the page calls <see cref="AfterRenderAsync"/> from its <c>OnAfterRenderAsync</c>.
/// </summary>
public sealed class LeaveAfterRender
{
    private string? _fullLoad;

    /// <summary>
    /// Goes to <paramref name="target"/>: at once when the Blazor router serves it; otherwise after the next render,
    /// which <paramref name="stateHasChanged"/> asks for.
    /// </summary>
    public void Go(NavigationManager nav, string target, Action stateHasChanged)
    {
        if (!ClassicNavigation.LoadsFromServer(nav, target))
        {
            nav.NavigateTo(target);
            return;
        }
        _fullLoad = target;
        stateHasChanged();
    }

    /// <summary>Starts the full load a <see cref="Go"/> left waiting, once the rest of this render's after-render work has run.</summary>
    public async Task AfterRenderAsync(NavigationManager nav)
    {
        if (_fullLoad is not { } target)
            return;
        _fullLoad = null;
        // The renderer calls every component's after-render step of a batch in one pass; yielding lets the lock's run
        // (and turn the browser's prompt off) before the load starts.
        await Task.Yield();
        nav.NavigateTo(target, forceLoad: true);
    }
}
