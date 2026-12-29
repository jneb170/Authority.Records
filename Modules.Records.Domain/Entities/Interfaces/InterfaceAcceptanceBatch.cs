using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>What made a batch, by name (roadmap 1G.0 PR 23, automatic acceptance, A28). Stored as text and read without failing.</summary>
public static class InterfaceAcceptanceBatchOrigins
{
    /// <summary>A file a person uploaded.</summary>
    public const string File = "File";

    /// <summary>Messages a person had processed again.</summary>
    public const string ProcessedAgain = "ProcessedAgain";

    /// <summary>What a paused connection held when a person put it live again.</summary>
    public const string PutLive = "PutLive";

    /// <summary>What a stop left, when a person started acceptance again (A17).</summary>
    public const string StartedAgain = "StartedAgain";

    public const int MaxLength = 24;

    public static readonly IReadOnlyList<string> All = [File, ProcessedAgain, PutLive, StartedAgain];

    /// <summary>What came, as the connection's history and the audit log say it: "A file of 45 records".</summary>
    public static string InWords(string origin, int size) => origin switch
    {
        File => $"A file of {size} {(size == 1 ? "record" : "records")}",
        ProcessedAgain => $"{size} {(size == 1 ? "message" : "messages")} processed again",
        PutLive => $"{size} {(size == 1 ? "record" : "records")} that waited while it was paused",
        _ => $"{size} {(size == 1 ? "change" : "changes")} that waited while automatic acceptance was stopped",
    };
}

/// <summary>How a batch was let through, by name (A28). A name a later release stores lets nothing through here.</summary>
public static class InterfaceAcceptanceLetThrough
{
    /// <summary>It holds no more than the connection's number, so nobody was asked.</summary>
    public const string Small = "Small";

    /// <summary>A file, on a connection that accepts files of any size without asking.</summary>
    public const string NoPersonNeeded = "NoPersonNeeded";

    /// <summary>A person read its count and confirmed it.</summary>
    public const string Confirmed = "Confirmed";

    public const int MaxLength = 24;
}

/// <summary>
/// Data that came to a connection together and is accepted together (roadmap 1G.0 PR 23, automatic acceptance, A28;
/// <c>Documents/specs/1G.0-automatic-acceptance.md</c>, "As built: PR 23, second part"): a file, messages processed again, what a paused
/// connection held, or what a stop left. The engine decides its suggestions and acts on none until it is let through: at once where it is small, or a
/// file on a connection that takes files of any size; otherwise by a person who confirms the count they read.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It holds counts and no record: which suggestions are of it is on each suggestion (<see cref="InterfaceSuggestion.AcceptanceBatchId"/>), and
/// every decision about one names it (<see cref="InterfaceAcceptanceDecision.BatchId"/>).</item>
/// <item>A file's batch has the id of the file's own messages (<see cref="InterfaceMessage.BatchId"/>), so its page asks for one thing.</item>
/// <item>It is never deleted: a decision that names it says under what it was made.</item>
/// </list>
/// </remarks>
public sealed class InterfaceAcceptanceBatch : IMultiTenant, IAgencyOwned
{
    public const string LetThroughCode = "interface.acceptance.batch-let-through";
    public const string NothingToConfirmCode = "interface.acceptance.batch-empty";

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>One of <see cref="InterfaceAcceptanceBatchOrigins"/>.</summary>
    public string Origin { get; private set; } = string.Empty;

    /// <summary>Who uploaded the file, had the messages processed again, or started the connection or its acceptance again.</summary>
    public Guid MadeByUserId { get; private set; }
    public DateTime MadeUtc { get; private set; }

    /// <summary>How many records it brought: a file's, or the messages and changes that waited. It is what "small" is asked of.</summary>
    public int Size { get; private set; }

    /// <summary>One of <see cref="InterfaceAcceptanceLetThrough"/>; null while it waits for a person to confirm its count.</summary>
    public string? LetThrough { get; private set; }
    public DateTime? LetThroughUtc { get; private set; }

    /// <summary>Who confirmed the count; null for one let through with nobody asked.</summary>
    public Guid? ConfirmedByUserId { get; private set; }

    /// <summary>Who last set what the connection takes without asking, for a batch let through by it; null where nobody has.</summary>
    public Guid? RuleSetByUserId { get; private set; }

    /// <summary>The count that was read and confirmed: the reports it would start, and the corrections it would write.</summary>
    public int? ReportsShown { get; private set; }
    public int? CorrectionsShown { get; private set; }

    /// <summary>Moves when it is let through: of two confirmations at once, one is made.</summary>
    public int Revision { get; private set; }

    private InterfaceAcceptanceBatch() { } // EF Core materialization.

    /// <summary>
    /// A batch of <paramref name="size"/> records on <paramref name="connection"/>, let through at once where the connection says so
    /// (<see cref="InterfaceConnection.LetsThrough"/>).
    /// </summary>
    /// <param name="id">For a file, the id its messages share; otherwise null.</param>
    public static InterfaceAcceptanceBatch Of(InterfaceConnection connection, string origin, int size, Guid byUserId, DateTime atUtc, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!InterfaceAcceptanceBatchOrigins.All.Contains(origin))
            throw new ArgumentOutOfRangeException(nameof(origin), origin, "Not what makes a batch.");
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        if (byUserId == Guid.Empty || id == Guid.Empty)
            throw new ArgumentException("A person sends a batch, and it has an id.");
        var letThrough = connection.LetsThrough(origin, size);
        return new()
        {
            Id = id ?? Guid.NewGuid(),
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            ConnectionId = connection.Id,
            Origin = origin,
            MadeByUserId = byUserId,
            MadeUtc = atUtc,
            Size = size,
            LetThrough = letThrough,
            LetThroughUtc = letThrough is null ? null : atUtc,
            RuleSetByUserId = letThrough is null ? null : connection.FileRuleSetByUserId,
        };
    }

    /// <summary>
    /// True when all of it may be acted on, whoever asks: nobody had to be asked. One a person confirmed lets through what they confirmed and no
    /// more, which is on each suggestion (<see cref="LetsThrough"/>).
    /// </summary>
    public bool IsLetThroughWhole => LetThrough is InterfaceAcceptanceLetThrough.Small or InterfaceAcceptanceLetThrough.NoPersonNeeded;

    /// <summary>
    /// Whether <paramref name="suggestion"/>, one of it, may be acted on: all of it may, or a person confirmed the count this one was in and nobody has to be
    /// asked again since (<see cref="AskAgain"/>).
    /// </summary>
    public bool LetsThrough(InterfaceSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        return suggestion.AcceptanceBatchId == Id
               && (IsLetThroughWhole || (LetThrough == InterfaceAcceptanceLetThrough.Confirmed && suggestion.BatchConfirmedUtc is not null));
    }

    /// <summary>
    /// What is left of it to do is asked about again: a stop's leavings are accepted on a confirmation only (A17), and a kind switched on answers no
    /// backlog (A14). It waits as one nobody was asked about, and its count is of what still waits. What it let through before is in the audit log.
    /// </summary>
    public void AskAgain()
    {
        if (LetThrough is null)
            return;
        LetThrough = null;
        LetThroughUtc = null;
        ConfirmedByUserId = null;
        RuleSetByUserId = null;
        ReportsShown = null;
        CorrectionsShown = null;
        Revision++;
    }

    /// <summary>A person read that it would start <paramref name="reports"/> reports and write <paramref name="corrections"/> corrections, and confirms that.</summary>
    public void Confirm(int reports, int corrections, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person confirms a count.", nameof(byUserId));
        ArgumentOutOfRangeException.ThrowIfNegative(reports);
        ArgumentOutOfRangeException.ThrowIfNegative(corrections);
        if (LetThrough is not null)
            throw new DomainException(LetThroughCode, "This was confirmed already, or needed nobody.");
        if (reports + corrections == 0)
            throw new DomainException(NothingToConfirmCode, "Nothing of this waits to be accepted automatically.");
        LetThrough = InterfaceAcceptanceLetThrough.Confirmed;
        LetThroughUtc = atUtc;
        ConfirmedByUserId = byUserId;
        ReportsShown = reports;
        CorrectionsShown = corrections;
        Revision++;
    }
}
