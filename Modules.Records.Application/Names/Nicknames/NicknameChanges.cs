using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Nicknames;

/// <summary>
/// A change to the nickname table can change matches between names that did not change
/// themselves, so it makes the next duplicate scan look at every name.
/// </summary>
internal static class NicknameChanges
{
    public static async Task RequestFullDuplicateScanAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var state = await db.NameDuplicateScanStates.FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId, cancellationToken);
        state?.RequestFullScan();
    }
}
