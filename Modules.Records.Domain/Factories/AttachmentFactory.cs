using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>
/// Creates attachments (roadmap 1.8, D4). The caller gives the next <paramref name="sequence"/> of the agency's attachments
/// on the owner (removed ones counted, so a number is never reused) and the facts read from the buffered file; the
/// attachment checks every rule of its fields and names the store key its file is put under before the row is saved (D15).
/// </summary>
public sealed class AttachmentFactory
{
    /// <param name="scanStatus">One of <see cref="AttachmentScanStatuses"/>: what the scanner answered, or <c>NotScanned</c>.</param>
    public Attachment Create(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        int sequence,
        AttachmentDetails details,
        AttachmentFile file,
        string scanStatus,
        Guid userId)
        => new(jurisdictionId, agencyId, ownerType, ownerId, sequence, details, file, scanStatus, userId);
}
