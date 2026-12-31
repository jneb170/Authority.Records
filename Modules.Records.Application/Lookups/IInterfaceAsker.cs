using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// A connector that asks the state's switch and is answered in parts (roadmap 1G.1, D2): beside <see cref="IInterfaceSender"/>, which delivers our records, and never both.
/// It says nothing of the wire: no message key, field tag or layout of any switch appears above it.
/// </summary>
/// <remarks>
/// Its contract (D30), which every connector passes: an ask it did not take leaves nothing sent; each answer names its source and the file it came from; it says
/// <see cref="LookupReading.NoRecord"/> only for a reply it positively recognises as that source's own no-record reply, and anything else as a record or as unreadable; and
/// nothing of an ask or an answer reaches a log line, an exception's message included. Nothing but <c>RunLookupHandler</c> has an ask carried to it (D5): a guard test
/// holds that.
/// </remarks>
public interface IInterfaceAsker : IInterfaceConnector
{
    /// <summary>The sources a lookup of <paramref name="kind"/> asks, in the order they are shown: at least one.</summary>
    IReadOnlyList<LookupSourceName> SourcesOf(LookupKind kind, StateProfile state);

    /// <summary>
    /// Asks, once, and gives each part as it arrives, until every source has answered or the caller stops listening by cancelling. Nothing here is tried again (D26). It
    /// may go on for as long as something can still come: the caller decides how long an answer counts as in time.
    /// </summary>
    IAsyncEnumerable<LookupPart> AskAsync(LookupAsk ask, InterfaceSendContext context, CancellationToken cancellationToken);
}

/// <summary>A source as the screens and the log name it.</summary>
/// <param name="Key">The connector's own stable key (<c>national</c>).</param>
public sealed record LookupSourceName(string Key, string Name);

/// <summary>One ask as a connector is given it (D2, D7, D8). It prints nothing of itself.</summary>
/// <param name="Asked">The fields of its kind, in their normal form.</param>
/// <param name="Ori">The agency's.</param>
/// <param name="StateUserId">The ID the state issued to the person who asks.</param>
/// <param name="DeviceName">The name the state gave this system; null for a simulator without one.</param>
public sealed record LookupAsk(
    Guid LookupId, LookupKind Kind, int KindVersion, LookupFields Asked, string Ori, string StateUserId, LookupAccessLevel AccessLevel, string? DeviceName)
{
    public override string ToString() => $"(a {LookupLabels.Of(Kind)} lookup)";
}

/// <summary>One thing a connector says while it asks.</summary>
public abstract record LookupPart;

/// <summary>The switch took the ask. An answer says so too.</summary>
public sealed record LookupTaken : LookupPart;

/// <summary>Whom or what the switch refused.</summary>
public enum LookupStateRefusal
{
    /// <summary>The ask as it was written.</summary>
    Request = 0,
    Operator,
    Connection,
}

/// <summary>The switch refused the whole ask, so no source was asked.</summary>
/// <param name="Reason">The switch's own words, for <see cref="LookupStateRefusal.Request"/>: shown whole to the person who asked, and kept nowhere, since they may repeat what was asked.</param>
public sealed record LookupRefusedByState(LookupStateRefusal What, string? Reason = null) : LookupPart
{
    public override string ToString() => $"(refused by the state: {What})";
}

/// <summary>A source said that it could not answer, or could not be reached.</summary>
public sealed record LookupSourceFailed(string SourceKey) : LookupPart;

/// <summary>How a connector read an answer. The first member is the one that claims nothing.</summary>
public enum LookupReading
{
    /// <summary>It could not be read as fields: shown as received, and protected (D30).</summary>
    Unreadable = 0,

    /// <summary>A record was returned.</summary>
    Record,

    /// <summary>The source's own no-record reply, positively recognised.</summary>
    NoRecord,
}

/// <summary>One answer of one source; a source may send several.</summary>
/// <param name="Files">The files it came from, by key (<see cref="LookupFiles"/>). None, or a null among them, where the connector cannot tell: the answer is then protected.</param>
/// <param name="Text">The source's text, whole and as sent.</param>
/// <param name="Fields">What the connector read from it, to stand beside what was asked; empty where it reads none.</param>
public sealed record LookupAnswer(
    string SourceKey, IReadOnlyList<string?> Files, LookupReading Reading, string Text, IReadOnlyList<LookupAnswerField> Fields) : LookupPart
{
    public override string ToString() => $"(an answer from {SourceKey})";
}

/// <param name="Name">What the source calls it, for the screen.</param>
public sealed record LookupAnswerField(string Name, string Value)
{
    public override string ToString() => $"({Name})";
}
