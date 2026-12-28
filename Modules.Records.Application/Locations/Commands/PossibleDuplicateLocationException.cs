using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Locations.Commands;

/// <summary>
/// Stops the save of a location while the index holds strong matches that the user has not said are other places (roadmap 1.12, D12). The
/// message names record numbers only, never an address or a name.
/// </summary>
public sealed class PossibleDuplicateLocationException(IReadOnlyList<LocationMatchDto> matches)
    : Exception(
        $"This location may already be in the location index as location {string.Join(", ", matches.Select(m => $"No. {m.RecordNumber}"))}. "
        + "Check each one, then use it or confirm that this is a different place."), IAuditSubjects
{
    /// <summary>The strong matches, all those the user has to answer for, whichever they have already.</summary>
    public IReadOnlyList<LocationMatchDto> Matches { get; } = matches;

    /// <summary>The locations the check showed the caller, for the refused command's audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Matches.Select(m => m.GetAuditSubject());
}
