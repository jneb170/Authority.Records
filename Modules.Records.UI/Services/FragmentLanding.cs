using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Modules.Records.UI.Services;

/// <summary>
/// Whether a section named in the address (<c>arrests/10001#nibrs-section</c>) has been gone to yet, for this
/// navigation. A section filled in after the page loads goes there itself, since the browser looked for it before it
/// existed; but a page that reloads its record (after a lock is freed, say) rebuilds its sections, so the answer must
/// outlive them. Per circuit; a navigation from another page starts over. (A link to the page already shown, with the hash,
/// raises no navigation: the browser scrolls to the section, which exists by then.)
/// </summary>
public sealed class FragmentLanding : IDisposable
{
    private readonly NavigationManager _nav;
    private bool _landed;

    public FragmentLanding(NavigationManager nav)
    {
        _nav = nav;
        _nav.LocationChanged += OnLocationChanged;
    }

    /// <summary>True once per navigation whose address names <c>#<paramref name="id"/></c>: the caller goes there.</summary>
    public bool TryTake(string id)
    {
        if (_landed || !string.Equals(new Uri(_nav.Uri).Fragment, "#" + id, StringComparison.Ordinal))
            return false;
        _landed = true;
        return true;
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _landed = false;

    public void Dispose() => _nav.LocationChanged -= OnLocationChanged;
}
