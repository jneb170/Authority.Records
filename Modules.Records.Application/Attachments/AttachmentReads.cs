using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// How every attachment request finds its files (roadmap 1.8, D8, D10 and D12): one place for the owner check and the
/// pseudonym rule, and one for what an item shows.
/// <list type="bullet">
/// <item>An attachment is seen by whoever may access its record (<see cref="AgencyRecordAccess.CanAccessOwnerAsync"/>: the
/// owner's read permission, its agency, restrictions, read scope and deletion), and only by its own agency (the agency
/// filter, D11).</item>
/// <item>A removed one only by a holder of <c>records.delete</c> (<see cref="RecordAccess.CanSeeDeletedAttachments"/>) who may
/// access its record, as a deleted narrative.</item>
/// <item>A file that may name or show a protected victim (<see cref="AttachmentWithholding"/>) is listed by its sequence, type
/// and date only to a user who may not see it, and every request naming it by id is refused (<see cref="AttachmentWithheldException"/>).</item>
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
    /// The attachment a request names by id, removed or not as the user may see it, once its record passes the owner check
    /// ("not found" otherwise), and not withheld from the user (refused otherwise, D12), with the pseudonym rule it was decided
    /// under. Tracked when the request changes it.
    /// </summary>
    public static async Task<(Attachment Attachment, AttachmentWithholding Withholding)> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid attachmentId, bool tracked, CancellationToken cancellationToken)
    {
        var query = Visible(db, includeRemoved: true);
        if (!tracked)
            query = query.AsNoTracking();
        var attachment = await query.FirstOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment is null || !await AgencyRecordAccess.CanAccessOwnerAsync(db, attachment.OwnerType, attachment.OwnerId, cancellationToken))
            throw new InvalidOperationException(NotFound);
        var withholding = await AttachmentWithholding.ForOwnersAsync(db, user, [(attachment.OwnerType, attachment.OwnerId)], cancellationToken);
        withholding.EnsureNotWithheld(attachment);
        return (attachment, withholding);
    }

    /// <summary>
    /// What a list or a details view shows of each attachment, with who added and removed it by name: a withheld one by its
    /// sequence, type and date only (D12). A holder shown a file that would be withheld has it named on the request's row. The
    /// reference a file had before a name merge goes only to a caller from whom no name's files are left out
    /// (<see cref="AttachmentWithholding.MaySeePreviousReferences"/>).
    /// </summary>
    public static async Task<IReadOnlyList<AttachmentDto>> ToDtosAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<Attachment> attachments, AttachmentWithholding withholding,
        IUserLookupService users, CancellationToken cancellationToken)
    {
        if (attachments.Count == 0)
            return [];
        var shown = attachments.Where(a => !withholding.Withholds(a)).ToList();
        var userIds = shown.Select(a => a.CreatedBy)
            .Concat(shown.Where(a => a.RemovedByUserId is not null).Select(a => a.RemovedByUserId!.Value))
            .Concat(shown.Where(a => a.ClearedOfProtectedNamesByUserId is not null).Select(a => a.ClearedOfProtectedNamesByUserId!.Value))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var names = userIds.Count == 0 ? new Dictionary<Guid, string>() : await users.GetDisplayNamesAsync(userIds, cancellationToken);
        var showPreviousReference = AttachmentWithholding.MaySeePreviousReferences(db, user);
        return attachments.Select(a =>
        {
            if (withholding.Withholds(a))
                return AttachmentDto.WithheldFrom(a);
            withholding.RecordShown(a);
            return AttachmentDto.From(
                a, names, withholding.MayNameProtectedVictim(a), withholding.PseudonymsRecordedUpToUtc(a), showPreviousReference);
        }).ToList();
    }
}
