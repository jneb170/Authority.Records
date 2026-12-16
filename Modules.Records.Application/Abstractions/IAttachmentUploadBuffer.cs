using Modules.Records.Application.Attachments;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Buffers an uploaded file to a temporary file of the host's (roadmap 1.8, D20 and A6): on the uploads volume, beside the
/// store, so that <see cref="IRecordFileStore.PutAsync"/> renames the file into place instead of copying it. Every source
/// of a file (the upload route, the demo's files, a legacy import) goes through it, so the length and the SHA-256 are
/// always taken the same way.
/// </summary>
public interface IAttachmentUploadBuffer
{
    /// <summary>
    /// Copies <paramref name="source"/> from its current position to a temporary file, hashing it on the way, and answers
    /// the buffered upload, or null when the source holds more than <paramref name="maxBytes"/>: reading stops one byte past
    /// the limit, and the partial file is deleted. The caller disposes the upload, which deletes its file.
    /// </summary>
    Task<AttachmentUpload?> TryBufferAsync(
        Stream source,
        string declaredFileName,
        long maxBytes,
        CancellationToken cancellationToken);
}
