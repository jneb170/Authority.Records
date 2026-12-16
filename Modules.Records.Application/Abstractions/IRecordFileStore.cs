namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Where the files records hold are kept (roadmap 1.8, D14): attachments today, mugshots too once 1.6I moves them. A file
/// is named by a key, '/'-separated segments of letters, digits, '.', '_' and '-' (an attachment's is
/// <c>att/&lt;jurisdiction:N&gt;/&lt;agency:N&gt;/&lt;yyyy&gt;/&lt;MM&gt;/&lt;attachmentId:N&gt;</c>), never a path and never with an
/// extension, so nothing on the host takes a stored file for a page or a script. A key that is malformed or would leave the
/// store is refused with an <see cref="ArgumentException"/>. A stored file never changes: a put to a key that holds one is
/// refused, and a key never holds part of a file.
/// </summary>
/// <remarks>
/// The disk store is <c>LocalRecordFileStore</c> (<c>Attachments:StoragePath</c>); 1.6I adds an S3 store behind this
/// interface, which is why it speaks only of keys and streams.
/// </remarks>
public interface IRecordFileStore
{
    /// <summary>
    /// Stores the stream's bytes, from its current position to its end, under <paramref name="key"/>. The file appears
    /// under the key whole or not at all. Throws <see cref="IOException"/> when the key already holds a file.
    /// </summary>
    Task PutAsync(string key, Stream content, CancellationToken cancellationToken);

    /// <summary>Opens a stored file for reading, or returns null when the key holds none. The caller disposes the stream.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes the file under the key; nothing happens when it holds none.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a stored file to another key of the same store (the orphan sweeper's <c>quarantine/</c>, D15). Answers false
    /// when <paramref name="key"/> holds no file; throws <see cref="IOException"/> when <paramref name="toKey"/> holds one.
    /// </summary>
    Task<bool> MoveAsync(string key, string toKey, CancellationToken cancellationToken);

    /// <summary>
    /// The keys beginning with <paramref name="prefix"/> (such as <c>att/</c>) whose files were last written at least
    /// <paramref name="age"/> ago, in no particular order.
    /// </summary>
    IAsyncEnumerable<string> ListOlderThanAsync(string prefix, TimeSpan age, CancellationToken cancellationToken);
}
