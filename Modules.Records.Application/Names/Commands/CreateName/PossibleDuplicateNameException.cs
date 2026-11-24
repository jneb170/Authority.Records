using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>An existing name that stopped a create, and what the user may do about it.</summary>
public sealed record NameCreateMatch(NameMatchCandidateDto Candidate, NameCreateMatchAction Action);

/// <summary>
/// Thrown by <see cref="CreateNameCommand"/> when the index already holds a strong match for the
/// name being created, and nothing was saved (issue #128). <see cref="Matches"/> lists the
/// candidates that stopped it, best first, with the evidence and without any SSN or licence
/// number. When <see cref="IsBlocked"/> is false the caller may send the command again with
/// their ids in <c>ReviewedMatchNameIds</c> (and a reason when <see cref="ReasonRequired"/>).
/// </summary>
public sealed class PossibleDuplicateNameException : Exception
{
    public PossibleDuplicateNameException(IReadOnlyList<NameCreateMatch> matches, bool reasonMissing)
        : base(BuildMessage(matches, reasonMissing))
    {
        Matches = matches;
        ReasonMissing = reasonMissing;
    }

    public IReadOnlyList<NameCreateMatch> Matches { get; }

    /// <summary>A match on an identifier with the same name: the existing record has to be used.</summary>
    public bool IsBlocked => Matches.Any(m => m.Action == NameCreateMatchAction.Block);

    /// <summary>Creating anyway needs a reason.</summary>
    public bool ReasonRequired => Matches.Any(m => m.Action == NameCreateMatchAction.ConfirmWithReason);

    /// <summary>The user did confirm every match, but the reason the agency asks for was missing.</summary>
    public bool ReasonMissing { get; }

    private static string BuildMessage(IReadOnlyList<NameCreateMatch> matches, bool reasonMissing)
    {
        var blocking = matches.FirstOrDefault(m => m.Action == NameCreateMatchAction.Block);
        if (blocking is not null)
            return $"Name No. {blocking.Candidate.RecordNumber} ({Display(blocking.Candidate)}) already holds this identifier " +
                   "and the same name. Use that record instead of creating a duplicate.";

        if (reasonMissing)
            return "Give a reason for creating this name although it matches an existing record.";

        return matches.Count == 1
            ? $"This may be the same person as name No. {matches[0].Candidate.RecordNumber} ({Display(matches[0].Candidate)}). " +
              "Use that record, or confirm this is a different person."
            : $"This may be the same person as {matches.Count} existing names. Use one of them, or confirm this is a different person.";
    }

    private static string Display(NameMatchCandidateDto c) =>
        string.IsNullOrWhiteSpace(c.FirstName) ? c.LastOrBusinessName : $"{c.LastOrBusinessName}, {c.FirstName}";
}
