using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// Buffers uploads in <see cref="RecordFileStorePaths.Incoming"/>, on the uploads volume beside the store, so that
/// <see cref="LocalRecordFileStore"/> renames a stored upload into place (roadmap 1.8, A6). The host's temporary
/// directory would be the container's own layer: a second full copy on every upload, and criminal justice information
/// left there by a crash until the container is recreated.
/// </summary>
public sealed class LocalAttachmentUploadBuffer(RecordFileStorePaths paths) : IAttachmentUploadBuffer
{
    public Task<AttachmentUpload?> TryBufferAsync(
        Stream source,
        string declaredFileName,
        long maxBytes,
        CancellationToken cancellationToken) =>
        AttachmentUpload.TryBufferAsync(source, declaredFileName, maxBytes, paths.Incoming, cancellationToken);
}
