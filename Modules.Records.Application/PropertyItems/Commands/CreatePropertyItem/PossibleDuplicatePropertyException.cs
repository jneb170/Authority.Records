using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;

/// <summary>
/// Stops a property item create while strong candidates have not been reviewed, or a reason the
/// agency asks for is missing (roadmap 1.10, D9). The message names record numbers only, never a
/// serial or owner-applied number.
/// </summary>
public sealed class PossibleDuplicatePropertyException : Exception, IAuditSubjects
{
    /// <summary>The items the check showed the caller, for the refused command's audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Matches.Select(m => m.GetAuditSubject());

    public PossibleDuplicatePropertyException(
        IReadOnlyList<PropertyMatchCandidateDto> matches, bool reasonRequired, bool reasonMissing)
        : base(BuildMessage(matches, reasonMissing))
    {
        Matches = matches;
        ReasonRequired = reasonRequired;
        ReasonMissing = reasonMissing;
    }

    /// <summary>The strong candidates the user has to review.</summary>
    public IReadOnlyList<PropertyMatchCandidateDto> Matches { get; }

    /// <summary>The agency asks for a reason to create past a match.</summary>
    public bool ReasonRequired { get; }

    /// <summary>Every candidate was reviewed, but the reason was missing.</summary>
    public bool ReasonMissing { get; }

    private static string BuildMessage(IReadOnlyList<PropertyMatchCandidateDto> matches, bool reasonMissing)
    {
        var numbers = string.Join(", ", matches.Select(m => $"No. {m.RecordNumber}"));
        return reasonMissing
            ? $"Give a reason for adding this item although it matches property item {numbers}."
            : $"This item may already be in the property index as item {numbers}. Check each one, then use it or confirm this is a different item.";
    }
}
