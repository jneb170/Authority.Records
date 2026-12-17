using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// How every attachment request finds its files (roadmap 1.8, D8 and D10): one place for the owner check and one for what an
/// item shows, so the pseudonym rule (PR 4b) wraps both.
/// <list type="bullet">
/// <item>An attachment is seen by whoever may access its record (<see cref="AgencyRecordAccess.CanAccessOwnerAsync"/>: the
/// owner's read permission, its agency, restrictions, read scope and deletion), and only by its own agency (the agency
/// filter, D11).</item>
/// <item>A removed one only by a holder of <c>records.delete</c> (<see cref="RecordAccess.CanSeeDeletedAttachments"/>) who may
/// access its record, as a deleted narrative.</item>
/// </list>
/// Anything else is "not found", exactly as an id that does not exist.
/// </summary>
internal static class AttachmentReads
{
    public const string NotFound = "Attachment not found.";

    /// <summary>The agency's attachments, removed ones too when <paramref name="includeRemoved"/> and the user may see them.</summary>
    public static IQueryable<Attachment> Visible(IApplicationDbContext db, bool includeRemoved) =>
        includeRemoved && db.Access.CanSeeDeletedAttachments
            ? db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            : db.Attachments;

    /// <summary>
    /// The attachment a request names by id, removed or not as the user may see it, once its record passes the owner check;
    /// "not found" otherwise. Tracked when the request changes it.
    /// </summary>
    public static async Task<Attachment> LoadAsync(IApplicationDbContext db, Guid attachmentId, bool tracked, CancellationToken cancellationToken)
    {
        var query = Visible(db, includeRemoved: true);
        if (!tracked)
            query = query.AsNoTracking();
        var attachment = await query.FirstOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment is null || !await AgencyRecordAccess.CanAccessOwnerAsync(db, attachment.OwnerType, attachment.OwnerId, cancellationToken))
            throw new InvalidOperationException(NotFound);
        return attachment;
    }

    /// <summary>What a list or a details view shows of each attachment, with who added and removed it by name.</summary>
    public static async Task<IReadOnlyList<AttachmentDto>> ToDtosAsync(
        IReadOnlyList<Attachment> attachments, IUserLookupService users, CancellationToken cancellationToken)
    {
        if (attachments.Count == 0)
            return [];
        var userIds = attachments.Select(a => a.CreatedBy)
            .Concat(attachments.Where(a => a.RemovedByUserId is not null).Select(a => a.RemovedByUserId!.Value))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var names = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        return attachments.Select(a => AttachmentDto.From(a, names)).ToList();
    }
}
