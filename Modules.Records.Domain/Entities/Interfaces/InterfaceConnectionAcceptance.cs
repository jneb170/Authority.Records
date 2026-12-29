using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Where a connection's rule for one kind of incoming data stands (roadmap 1G.0, automatic acceptance, A2). Stored by name, and read by
/// name without failing: a name this release does not know reads as <see cref="Off"/> (<see cref="InterfaceConnectionAcceptance.PositionOf"/>).
/// </summary>
public enum InterfaceAcceptancePosition
{
    /// <summary>A person decides. The default, and what a kind with no rule is.</summary>
    Off = 0,

    /// <summary>A person decides, and the engine notes what it would have accepted (PR 23, A10). The release before reads it as off.</summary>
    Trial,

    /// <summary>The engine accepts what is clean and leaves the rest to a person.</summary>
    On,
}

/// <summary>The kinds of incoming data a rule can be about, by their keys (A1). What each one is, the application declares.</summary>
public static class InterfaceAcceptanceKinds
{
    /// <summary>The draft report of a call that needs one.</summary>
    public const string ReportDraft = "report-draft";

    /// <summary>Dispatch's correction of the call number or the time received on a report.</summary>
    public const string ReportCorrection = "report-correction";

    /// <summary>The two the checkbox of PR 5d stood for: the old column is true only while both are on.</summary>
    public static readonly IReadOnlyList<string> OfTheCheckbox = [ReportDraft, ReportCorrection];
}

/// <summary>What a rule was carried over from by the migration of PR 22 (A24): nobody set it on this release.</summary>
public static class InterfaceAcceptanceCarriedOver
{
    /// <summary>The connection's checkbox "Accept incoming data automatically" (PR 5d).</summary>
    public const string Checkbox = "Checkbox";

    /// <summary>The agency's setting "Start a draft report when dispatch says one is needed" (PR 5c), now retired.</summary>
    public const string AgencySetting = "AgencySetting";

    public const int MaxLength = 24;
}

/// <summary>What became of a request to set a rule.</summary>
public enum InterfaceAcceptanceChange
{
    /// <summary>The rule stands as asked.</summary>
    Set = 0,

    /// <summary>It would accept more, and the agency requires a second person: it waits for someone else to confirm it.</summary>
    Proposed,
}

/// <summary>A change to a rule that waits for a second person (A13).</summary>
public sealed record InterfaceAcceptanceProposal(
    InterfaceAcceptancePosition Position, string OptionsJson, Guid ProposedByUserId, DateTime ProposedAtUtc, DateTime LapsesUtc);

/// <summary>
/// A connection's rule for one kind of incoming data (roadmap 1G.0 PR 22, A2; <c>Documents/specs/1G.0-automatic-acceptance.md</c>): whether a
/// person decides or the engine accepts what is clean, with the kind's options. Part of its connection: only the connection's own methods
/// change one (<see cref="InterfaceConnection.SetAcceptance"/>), each with an event and a row of the connection's history. A kind with no
/// row is <see cref="InterfaceAcceptancePosition.Off"/>.
/// </summary>
/// <remarks>
/// The kind and the position are text, read by name: a later release may store a kind or a position this one does not know, and this one
/// must still start and accept no more than that release would (A27). <see cref="Revision"/> moves with every change of this rule and of
/// nothing else, so a second person confirms what they read whatever happened to the rest of the connection meanwhile (A13).
/// </remarks>
public sealed class InterfaceConnectionAcceptance : IMultiTenant, IAgencyOwned
{
    public const int KindMaxLength = 40;
    public const int PositionMaxLength = 16;
    public const int OptionsMaxLength = 1000;

    /// <summary>How long a proposal waits for its second person. One left longer is read as absent, never swept.</summary>
    public static readonly TimeSpan ProposalLasts = TimeSpan.FromDays(7);

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>The kind's key (<see cref="InterfaceAcceptanceKinds"/>). One row a connection and kind.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The position by name (<see cref="PositionOf"/> reads it).</summary>
    public string Position { get; private set; } = nameof(InterfaceAcceptancePosition.Off);

    /// <summary>The kind's options as JSON, in the form its declaration makes. Read through the declaration, which ignores what it does not know.</summary>
    public string OptionsJson { get; private set; } = "{}";

    /// <summary>Which version of this rule this is, from 1. A change names the one its maker read.</summary>
    public int Revision { get; private set; }

    /// <summary>Who last set it; null for one the migration carried over (<see cref="CarriedOverFrom"/>), or the system turned off.</summary>
    public Guid? ChangedByUserId { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }

    /// <summary>
    /// What the migration carried it over from (<see cref="InterfaceAcceptanceCarriedOver"/>), while nobody has changed it since or put the page's
    /// note about it away; null otherwise.
    /// </summary>
    public string? CarriedOverFrom { get; private set; }

    public string? ProposedPosition { get; private set; }
    public string? ProposedOptionsJson { get; private set; }
    public Guid? ProposedByUserId { get; private set; }
    public DateTime? ProposedAtUtc { get; private set; }

    /// <summary>The rule's revision once the proposal was written: confirming is of this rule as the second person read it.</summary>
    public int? ProposedAtRevision { get; private set; }

    /// <summary>The mapping that was live when it was proposed: a new one put live since may bring other data under the same rule.</summary>
    public Guid? ProposedAtMappingId { get; private set; }

    private InterfaceConnectionAcceptance() { } // EF Core materialization.

    internal static InterfaceConnectionAcceptance For(InterfaceConnection connection, string kind, DateTime atUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = connection.JurisdictionId,
        AgencyId = connection.AgencyId,
        ConnectionId = connection.Id,
        Kind = kind,
        ChangedAtUtc = atUtc,
    };

    /// <summary>The position as this release reads it: a name it does not know accepts nothing.</summary>
    public InterfaceAcceptancePosition PositionNow => PositionOf(Position);

    /// <summary>True only for <see cref="InterfaceAcceptancePosition.On"/>: a trial, and a position of a later release, accept nothing here.</summary>
    public bool IsOn => PositionNow == InterfaceAcceptancePosition.On;

    /// <summary>True for a trial and for on: the engine considers what arrives, and in a trial writes only its decision.</summary>
    public bool IsAsked => PositionNow != InterfaceAcceptancePosition.Off;

    /// <summary>The position a stored name stands for; <see cref="InterfaceAcceptancePosition.Off"/> for one this release does not know.</summary>
    public static InterfaceAcceptancePosition PositionOf(string? stored) =>
        stored is not null && Enum.TryParse<InterfaceAcceptancePosition>(stored, ignoreCase: false, out var position)
        && Enum.IsDefined(position) && position.ToString() == stored
            ? position
            : InterfaceAcceptancePosition.Off;

    /// <summary>The proposal that waits at <paramref name="nowUtc"/>, or null: none was made, or it lapsed.</summary>
    public InterfaceAcceptanceProposal? ProposalAt(DateTime nowUtc) =>
        ProposedPosition is { } position && ProposedByUserId is { } by && ProposedAtUtc is { } at && nowUtc - at < ProposalLasts
            ? new(PositionOf(position), ProposedOptionsJson ?? "{}", by, at, at + ProposalLasts)
            : null;

    internal void Set(InterfaceAcceptancePosition position, string optionsJson, Guid? byUserId, DateTime atUtc)
    {
        Position = position.ToString();
        OptionsJson = optionsJson;
        ChangedByUserId = byUserId;
        ChangedAtUtc = atUtc;
        CarriedOverFrom = null;
        ClearProposal();
        Revision++;
    }

    internal void Propose(InterfaceAcceptancePosition position, string optionsJson, Guid byUserId, Guid? liveMappingId, DateTime atUtc)
    {
        ProposedPosition = position.ToString();
        ProposedOptionsJson = optionsJson;
        ProposedByUserId = byUserId;
        ProposedAtUtc = atUtc;
        ProposedAtMappingId = liveMappingId;
        Revision++;
        ProposedAtRevision = Revision;
    }

    internal void TakeBackProposal()
    {
        ClearProposal();
        Revision++;
    }

    internal void PutNoteAway() => CarriedOverFrom = null;

    private void ClearProposal()
    {
        ProposedPosition = null;
        ProposedOptionsJson = null;
        ProposedByUserId = null;
        ProposedAtUtc = null;
        ProposedAtRevision = null;
        ProposedAtMappingId = null;
    }
}
