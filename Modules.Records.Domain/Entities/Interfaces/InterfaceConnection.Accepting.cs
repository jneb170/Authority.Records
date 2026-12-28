namespace Modules.Records.Domain.Entities.Interfaces;

// What the releases before and after this one read of a connection's acceptance (roadmap 1G.0 PR 22, A26 and A27;
// Documents/specs/1G.0-automatic-acceptance.md, "From image to image"). The rules themselves are in InterfaceConnection.Acceptance.cs.
public sealed partial class InterfaceConnection
{
    public const int AcceptanceStopReasonMaxLength = 32;

    /// <summary>
    /// The checkbox of PR 5d, kept as a stored column for the release before this one, which accepts by it alone: true only while the rules
    /// of both kinds it stood for are on and acceptance is not stopped, so that release never accepts more than this one would. Nothing of
    /// this release reads it but the start-up step that finds what the older release wrote (<see cref="TakeOlderReleasesOff"/>,
    /// <see cref="RefuseOlderReleasesTick"/>). It leaves the model with PR 26.
    /// </summary>
    public bool AcceptsAutomatically { get; private set; }

    /// <summary>
    /// When the connection's acceptance was stopped (A16), null while it is not (<see cref="StopAcceptance"/>, PR 23). The release before
    /// honours it, and accepts nothing for a stopped connection (A27).
    /// </summary>
    public DateTime? AcceptanceStoppedUtc { get; private set; }

    /// <summary>Why it was stopped (<see cref="InterfaceAcceptanceStopReasons"/>); text, so a name another release wrote is still a stop.</summary>
    public string? AcceptanceStopReason { get; private set; }

    /// <summary>True while acceptance is stopped: either column says so, whichever a later release filled.</summary>
    public bool AcceptanceIsStopped => AcceptanceStoppedUtc is not null || AcceptanceStopReason is not null;

    /// <summary>What <see cref="AcceptsAutomatically"/> must say for <paramref name="rules"/>, all of the connection's.</summary>
    private bool BothOfTheCheckboxOn(IReadOnlyCollection<InterfaceConnectionAcceptance> rules) =>
        !AcceptanceIsStopped
        && InterfaceAcceptanceKinds.OfTheCheckbox.All(kind => rules.Any(r => r.ConnectionId == Id && r.Kind == kind && r.IsOn));

    private void KeepTheCheckboxTrue(IReadOnlyCollection<InterfaceConnectionAcceptance> rules) => AcceptsAutomatically = BothOfTheCheckboxOn(rules);
}
