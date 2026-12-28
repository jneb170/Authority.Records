using System.Linq.Expressions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>
/// Which suggestions this release can read (roadmap 1G.0 PR 22, automatic acceptance, A26). A later release may store a kind or a status
/// this one does not know; such a suggestion is left alone: not listed, not answered, not refreshed or withdrawn by a newer message,
/// never saved. The context applies <see cref="Known"/> to every query that keeps its filters (<c>QueryFilterNames.KnownNames</c>), and
/// a query that drops them all adds it itself.
/// </summary>
public static class SuggestionNames
{
    /// <summary>
    /// True for a suggestion whose kind and status are names of this release. Each name is compared as stored: the unknown one reads as
    /// the stand-in (<see cref="InterfaceSuggestionKind.Unknown"/>, <see cref="InterfaceSuggestionStatus.Unknown"/>), which is never written
    /// and so cannot be compared with in a query.
    /// </summary>
    public static readonly Expression<Func<InterfaceSuggestion, bool>> Known = s =>
        (s.Kind == InterfaceSuggestionKind.NewReport || s.Kind == InterfaceSuggestionKind.ReportChange)
        && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted
            || s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Rejected
            || s.Status == InterfaceSuggestionStatus.Undone || s.Status == InterfaceSuggestionStatus.Withdrawn);
}
