using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// The people of a case's filings under the pseudonyms of its incident (roadmap 1.27): one place decides whom the filings
/// screen hides from a caller and whom a save may therefore not name, so the two never differ.
/// </summary>
internal static class CaseFilingPseudonyms
{
    /// <summary>What a screen of the filings on this incident's case shows this caller.</summary>
    public static async Task<ScreenSubstitution> ScreenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid incidentId, CancellationToken cancellationToken) =>
        (await ScreenPseudonyms.LoadAsync(db, user, [incidentId], cancellationToken)).For(incidentId);

    /// <summary>
    /// The person as the filings show them: null when they have no pseudonym on the incident. Matched by the name record, or by
    /// its full name and date of birth, for a duplicate record of the victim's.
    /// </summary>
    /// <param name="showsTrueName">The caller is shown the name itself when nothing hides it, so the audit row names the pseudonym.</param>
    public static ScreenSubstitution.Shown? Shown(ScreenSubstitution screen, Guid nameId, Name? name, bool showsTrueName)
    {
        var printed = name is null ? null : ScreenSubstitution.PrintedName(name.FirstName, name.MiddleName, name.LastOrBusinessName);
        return showsTrueName
            ? screen.Person(nameId, printed, name?.DateOfBirth)
            : screen.PersonWithoutReveal(nameId, printed, name?.DateOfBirth);
    }

    /// <summary>The filings hide this person from the caller (<see cref="Shown"/>); read to decide, a deleted name too.</summary>
    public static async Task<bool> HidesAsync(
        IApplicationDbContext db, ScreenSubstitution screen, Guid nameId, CancellationToken cancellationToken)
    {
        if (screen.IsNothing || screen.SeesTrueName)
            return false;
        var name = await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken);
        return Shown(screen, nameId, name, showsTrueName: false) is { Hide: true };
    }
}
