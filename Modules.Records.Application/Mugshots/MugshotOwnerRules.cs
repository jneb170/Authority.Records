using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Mugshots;

/// <summary>
/// A record's photos change under the record's own edit rules (1.25 PR 12b, the spec's finding: the pages offered upload,
/// primary and remove only in edit mode, and the handlers checked neither the lock nor the lifecycle). A name's are its
/// details' rules (<c>Name.EnsureCanChangePhotos</c>); an arrest's its NIBRS data's: free on a draft, the editor's lock
/// afterwards, none once closed (<c>Arrest.EnsureCanChangePhotos</c>).
/// </summary>
internal static class MugshotOwnerRules
{
    public static async Task EnsureMayChangePhotosAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, IModificationContext context, CancellationToken cancellationToken)
    {
        switch (ownerType)
        {
            case MugshotOwnerTypes.Name:
                var name = await db.Names.AsNoTracking().FirstOrDefaultAsync(n => n.Id == ownerId, cancellationToken)
                           ?? throw new InvalidOperationException("Name record not found.");
                name.EnsureCanChangePhotos(context);
                break;
            case MugshotOwnerTypes.Arrest:
                var arrest = await db.Arrests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == ownerId, cancellationToken)
                             ?? throw new InvalidOperationException("Arrest not found.");
                arrest.EnsureCanChangePhotos(context);
                break;
        }
    }
}
