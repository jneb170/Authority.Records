using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>A change of what a connection takes in files without asking, which waits for a second person (A13, A28).</summary>
public sealed record InterfaceFileRuleProposal(bool AnySize, int LargestUnasked, Guid ProposedByUserId, DateTime ProposedAtUtc, DateTime LapsesUtc);

// How large a file may be before a person confirms its count (roadmap 1G.0 PR 23, second part, A28; the owner, 28 and 29 December 2026:
// Documents/rulings/1G.0.md). "Any size" is for an interface whose files hold hundreds or thousands of records and need no person.
public sealed partial class InterfaceConnection
{
    public const int LargestFileUnaskedDefault = 30;
    public const int LargestFileUnaskedMin = 1;
    public const int LargestFileUnaskedMax = 1000;

    public const string FileRuleCode = "interface.acceptance.files";

    /// <summary>Files of any size are accepted without asking anyone. Off until a person turns it on.</summary>
    public bool AcceptsFilesOfAnySize { get; private set; }

    /// <summary>The most records a file, or any other batch, may hold and be accepted with nobody asked.</summary>
    public int LargestFileUnasked { get; private set; } = LargestFileUnaskedDefault;

    /// <summary>Which version of the two this is, from 0. A change names the one its maker read.</summary>
    public int FileRuleRevision { get; private set; }

    /// <summary>Who last set them, or confirmed them; null while nobody has.</summary>
    public Guid? FileRuleSetByUserId { get; private set; }

    public bool? ProposedAnySize { get; private set; }
    public int? ProposedLargestFile { get; private set; }
    public Guid? FileRuleProposedByUserId { get; private set; }
    public DateTime? FileRuleProposedAtUtc { get; private set; }

    /// <summary>
    /// How a batch of <paramref name="size"/> records goes through with nobody asked (<see cref="InterfaceAcceptanceLetThrough"/>), or null when a
    /// person confirms its count first. "Any size" is of files alone. What a stop left is never let through by its size: something was wrong,
    /// and a person says that it is not.
    /// </summary>
    public string? LetsThrough(string origin, int size) =>
        origin == InterfaceAcceptanceBatchOrigins.StartedAgain ? null
        : size <= LargestFileUnasked ? InterfaceAcceptanceLetThrough.Small
        : origin == InterfaceAcceptanceBatchOrigins.File && AcceptsFilesOfAnySize ? InterfaceAcceptanceLetThrough.NoPersonNeeded
        : null;

    /// <summary>The proposal that waits at <paramref name="nowUtc"/>, or null: none was made, or it lapsed as a rule's does.</summary>
    public InterfaceFileRuleProposal? FileRuleProposalAt(DateTime nowUtc) =>
        ProposedAnySize is { } any && ProposedLargestFile is { } largest && FileRuleProposedByUserId is { } by && FileRuleProposedAtUtc is { } at
        && nowUtc - at < InterfaceConnectionAcceptance.ProposalLasts
            ? new(any, largest, by, at, at + InterfaceConnectionAcceptance.ProposalLasts)
            : null;

    /// <summary>
    /// Sets how large a file may be before a person confirms its count. Any size, or a larger number, accepts more: where the agency requires a
    /// second person it is only proposed, until someone else confirms it (<see cref="ConfirmFileRule"/>). What accepts less holds at once, also beside
    /// something that accepts more (as <see cref="SetAcceptanceLimits"/>); alone, it clears a proposal that waited. A request that changes nothing records
    /// nothing.
    /// </summary>
    /// <exception cref="RecordVersionConflictException">They were changed since <paramref name="expectedRevision"/>.</exception>
    public InterfaceAcceptanceChange SetFileRule(
        bool anySize, int largestUnasked, int expectedRevision, bool secondPersonRequired, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person sets this.", nameof(byUserId));
        EnsureNotRetired();
        if (FileRuleRevision != expectedRevision)
            throw new RecordVersionConflictException("file sizes");
        if (largestUnasked is < LargestFileUnaskedMin or > LargestFileUnaskedMax)
            throw new DomainException(FileRuleCode, $"The largest file accepted without asking is a number from {LargestFileUnaskedMin} to {LargestFileUnaskedMax}.");

        // The number is also that of what is processed again or waited in a pause, which "any size" is not said of: raising it accepts more either way.
        if (secondPersonRequired && ((anySize && !AcceptsFilesOfAnySize) || largestUnasked > LargestFileUnasked))
        {
            // What accepts less holds from now; only what accepts more waits.
            var (anyNow, largestNow) = (anySize && AcceptsFilesOfAnySize, Math.Min(largestUnasked, LargestFileUnasked));
            if (anyNow != AcceptsFilesOfAnySize || largestNow != LargestFileUnasked)
            {
                (AcceptsFilesOfAnySize, LargestFileUnasked, FileRuleSetByUserId) = (anyNow, largestNow, byUserId);
                Say($"files: {FileRuleInWords(anyNow, largestNow)}", byUserId, atUtc);
            }
            ProposedAnySize = anySize;
            ProposedLargestFile = largestUnasked;
            FileRuleProposedByUserId = byUserId;
            FileRuleProposedAtUtc = atUtc;
            FileRuleRevision++;
            Say($"files: {FileRuleInWords(anySize, largestUnasked)} proposed; it waits for a second person", byUserId, atUtc);
            return InterfaceAcceptanceChange.Proposed;
        }

        if (anySize == AcceptsFilesOfAnySize && largestUnasked == LargestFileUnasked && ProposedAnySize is null)
            return InterfaceAcceptanceChange.Set;
        SetFileRuleTo(anySize, largestUnasked, byUserId);
        Say($"files: {FileRuleInWords(anySize, largestUnasked)}", byUserId, atUtc);
        return InterfaceAcceptanceChange.Set;
    }

    /// <summary>The second person's confirmation: it holds from now, for files uploaded from now. Refused to the proposer and once the proposal lapsed.</summary>
    public void ConfirmFileRule(int expectedRevision, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person confirms this.", nameof(byUserId));
        EnsureNotRetired();
        if (FileRuleProposalAt(atUtc) is not { } proposal)
            throw new DomainException(NoProposalCode, "Nothing about files waits to be confirmed. A proposal lapses after 7 days.");
        if (FileRuleRevision != expectedRevision)
            throw new RecordVersionConflictException("file sizes");
        if (proposal.ProposedByUserId == byUserId)
            throw new DomainException(SecondPersonCode, "Your agency requires a second person for this, and you proposed it. Someone else confirms it.");
        SetFileRuleTo(proposal.AnySize, proposal.LargestUnasked, byUserId);
        Say($"files: {FileRuleInWords(proposal.AnySize, proposal.LargestUnasked)}, confirmed as it was proposed", byUserId, atUtc);
    }

    /// <summary>Takes the proposal back, by the proposer or anyone else who may set this. What holds stands.</summary>
    public void TakeBackFileRuleProposal(int expectedRevision, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (ProposedAnySize is null)
            throw new DomainException(NoProposalCode, "Nothing about files waits to be confirmed.");
        if (FileRuleRevision != expectedRevision)
            throw new RecordVersionConflictException("file sizes");
        ClearFileRuleProposal();
        FileRuleRevision++;
        Say("files: the proposal that waited for a second person was taken back", byUserId, atUtc);
    }

    /// <summary>
    /// The audit row of a batch let through past the connection's number: with nobody asked, because files of any size are taken, or by a person who
    /// confirmed its count. A confirmation is a line of the connection's history too, and so a new version of it; the other changes nothing of the
    /// connection, as <see cref="MessagesSentBack"/>.
    /// </summary>
    public void BatchLetThrough(InterfaceAcceptanceBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.ConnectionId != Id || batch.LetThrough is not { } how)
            throw new ArgumentException("A batch of this connection, let through.", nameof(batch));
        var said = new InterfaceBatchLetThroughDomainEvent(
            Id, AgencyId, Name, batch.Id, batch.Origin, how, batch.Size, batch.ReportsShown, batch.CorrectionsShown, FileRuleRevision);
        if (batch is not { ConfirmedByUserId: { } by, LetThroughUtc: { } at })
        {
            AddEventWithoutChange(said);
            return;
        }
        AddDomainEvent(said);
        Record(InterfaceConnectionChangeKinds.AutomaticAcceptance,
            $"{InterfaceAcceptanceBatchOrigins.InWords(batch.Origin, batch.Size)}: automatic acceptance of "
            + $"{batch.ReportsShown ?? 0} new reports and {batch.CorrectionsShown ?? 0} corrections confirmed.", by, at);
    }

    private void SetFileRuleTo(bool anySize, int largestUnasked, Guid byUserId)
    {
        AcceptsFilesOfAnySize = anySize;
        LargestFileUnasked = largestUnasked;
        FileRuleSetByUserId = byUserId;
        ClearFileRuleProposal();
        FileRuleRevision++;
    }

    private void ClearFileRuleProposal()
    {
        ProposedAnySize = null;
        ProposedLargestFile = null;
        FileRuleProposedByUserId = null;
        FileRuleProposedAtUtc = null;
    }

    private static string FileRuleInWords(bool anySize, int largestUnasked) =>
        anySize
            ? $"files of any size are accepted without asking anyone, and anything else of more than {largestUnasked} records waits until a person confirms its count"
            : $"a file of more than {largestUnasked} records waits until a person confirms its count";
}
