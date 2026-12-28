using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Names.Merging;

/// <summary>
/// Who may merge two name records, compare them for a merge or undo one, where a victim's name is hidden behind a pseudonym (roadmap 1.27; the
/// owner's ruling of 25 December 2026, <c>Documents/rulings/1.27.md</c>). A merge joins two people on every report: somebody whom an incident shows
/// by name, merged into the right guess at its victim, is shown there by the pseudonym from then on, and a name, an address or a phone of the other
/// record is replaced in its text. Undoing one shows it the other way round.
/// </summary>
/// <remarks>
/// So a user from whom any victim's name is hidden merges nothing, whichever names they send. A refusal of the victim's record alone would confirm
/// the guess by itself, and so would one of the names on the victim's incident. It comes before anything is read of the names or the merge sent, so the answer,
/// the time it takes and the audit row are the same for every one, those that do not exist included.
/// </remarks>
internal static class NameMergePseudonyms
{
    /// <summary>The code of <see cref="HeldMessage"/>.</summary>
    public const string HeldCode = "name.merge.pseudonym";

    public const string HeldMessage =
        "Some victims' names are hidden from you, and a merge could show whose they are. Only a user who may see them all can compare names for a merge, merge two or undo a merge.";

    /// <summary>Refuses the request where any victim's name is hidden from the user. The handler's first step.</summary>
    public static async Task EnsureNobodyIsHiddenAsync(IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken)
    {
        if (await ScreenPseudonyms.HidesAnyoneAsync(db, user, cancellationToken))
            throw new DomainException(HeldCode, HeldMessage);
    }
}
