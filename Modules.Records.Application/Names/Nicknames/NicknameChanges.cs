using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Duplicates;

namespace Modules.Records.Application.Names.Nicknames;

/// <summary>
/// A change to the nickname table can change matches between names that did not change
/// themselves, so it makes the next duplicate scan look at every name.
/// </summary>
internal static class NicknameChanges
{
    public static Task RequestFullDuplicateScanAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken) =>
        NameDuplicateScanRequests.RequestFullScanAsync(db, jurisdictionId, cancellationToken);
}
