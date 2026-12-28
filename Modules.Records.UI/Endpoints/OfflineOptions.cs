namespace Modules.Records.UI.Endpoints;

/// <summary>
/// Offline mode's host switches (section <c>Offline</c>; roadmap 3.10, <c>Documents/specs/3.10-offline-mode.md</c>, D4). Host
/// configuration, not agency configuration: whoever runs the installation decides whether a browser may keep the app at all. Read
/// once, when the host starts.
/// </summary>
public sealed class OfflineOptions
{
    public const string SectionName = "Offline";

    /// <summary>Offline mode itself. Declared for the pull requests that build it; it switches nothing on yet.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The trial of PR 4 (<c>Offline__Trial</c>), off by default: the page at <c>/app/offline-trial</c>, on which an administrator finds
    /// out whether a passkey unlocks with no connection, and the service worker and web app manifest it needs. It holds no record. Off,
    /// <see cref="ServiceWorkerEndpoints"/> serves none of it, and takes the worker off a device that has one.
    /// </summary>
    public bool Trial { get; set; }
}
