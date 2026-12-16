using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Attachments;

/// <summary>The default scanner (roadmap 1.8, D18): there is none, and every file is recorded as not scanned.</summary>
public sealed class NoAttachmentScanner : IAttachmentScanner
{
    public Task<AttachmentScanVerdict> ScanAsync(Stream content, CancellationToken cancellationToken) =>
        Task.FromResult(AttachmentScanVerdict.NotScanned);
}
