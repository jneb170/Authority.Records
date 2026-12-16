namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The malware scanning hook of roadmap 1.8 (D18, CJIS SI-3). The default registration scans nothing and answers
/// <see cref="AttachmentScanVerdict.NotScanned"/>, which the record keeps as its <c>ScanStatus</c> so the screens can say
/// so; a real scanner (a ClamAV container beside the app, or the S3 store's malware protection) comes with 1.6I and is
/// chosen by the host configuration <c>Attachments:Scanner</c>, never by an agency setting.
/// </summary>
public interface IAttachmentScanner
{
    /// <summary>Scans the stream's bytes from its current position to its end.</summary>
    Task<AttachmentScanVerdict> ScanAsync(Stream content, CancellationToken cancellationToken);
}

/// <summary>What a scan of an uploaded file answered (D18).</summary>
public enum AttachmentScanVerdict
{
    /// <summary>No scanner is configured: the file is stored and said to be unscanned.</summary>
    NotScanned,

    /// <summary>The scanner found nothing.</summary>
    Clean,

    /// <summary>The scanner found malicious code: the upload is refused and the file deleted.</summary>
    Infected,

    /// <summary>The scanner could not answer: the file is stored as pending and served to no one until a rescan is clean.</summary>
    Failed,
}
