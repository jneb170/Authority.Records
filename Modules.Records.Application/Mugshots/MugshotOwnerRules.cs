using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Scopes;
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
    /// <summary>
    /// The record's own write permission (1.25 PR 12b review): the commands need only <c>records.write</c>, and the pages
    /// offered the gallery's buttons only in edit mode, which takes <c>name.write</c> or <c>arrest.write</c>. Asked before
    /// the record is looked up, so the refusal is the same for any id; its scope is asked once the arrest is found
    /// (<see cref="EnsureMayChangePhotosAsync"/>).
    /// </summary>
    public static void EnsureMayWritePhotos(ICurrentUserContext currentUser, string ownerType)
    {
        var write = ownerType switch
        {
            MugshotOwnerTypes.Name => Permissions.NameWrite,
            MugshotOwnerTypes.Arrest => Permissions.ArrestWrite,
            _ => null,
        };
        if (write is not null && !currentUser.HasPermission(write))
            throw new UnauthorizedAccessException($"You need {write} to change this record's photos.");
    }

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
                // arrest.write at a scope that covers this arrest (roadmap 1.3, PR 5): the pipeline checked records.write's
                // only, and a draft that is not locked takes any editor's change.
                await RecordScopeCheck.EnsureCoversAsync(db, Permissions.ArrestWrite, [RecordTarget.Arrest(arrest.Id)], cancellationToken);
                arrest.EnsureCanChangePhotos(context);
                break;
        }
    }
}
