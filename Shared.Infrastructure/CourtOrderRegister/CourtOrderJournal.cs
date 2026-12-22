using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// One line of the carried-out journal (roadmap 1.20, D29 and A4): which rows and files went when a scope line was carried out,
/// by table and internal id, and nothing of who they were about. It is kept in the accounts database and again in a file, both
/// outside the records database, so that a restored backup of the records can be found out. Written as an intent before the
/// records are deleted for good, and marked complete once they are.
/// </summary>
/// <remarks>
/// An intent alone deletes nothing and proves nothing: the attempt that wrote it may have been rolled back, and its records are
/// then still the agency's. Only the entry that the scope line itself names (<c>CourtOrderScopeLine.JournalEntryId</c>), or one
/// marked complete, was carried out. Any other is reported, never acted on.
/// </remarks>
public sealed class CourtOrderJournalEntry
{
    /// <summary>The form of <see cref="Content"/> this code writes. A reader that does not know a form must not skip the entry (A4).</summary>
    public const int CurrentFormat = 1;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid LineId { get; private set; }
    public string Disposition { get; private set; } = string.Empty;

    /// <summary>The records database's epoch when it was written (0 before the first). Evidence only: the check never skips an entry by it (A4).</summary>
    public long RecordsEpoch { get; private set; }

    public int Format { get; private set; }

    /// <summary><see cref="CourtOrderJournalContent"/> as JSON.</summary>
    public string Content { get; private set; } = string.Empty;

    /// <summary>SHA-256 of <see cref="Content"/>, in hexadecimal: the file and the row must agree on it.</summary>
    public string ContentSha256 { get; private set; } = string.Empty;

    public DateTime WrittenAtUtc { get; private set; }

    /// <summary>When the records' own transaction was known to be committed; null for an intent.</summary>
    public DateTime? CompletedAtUtc { get; private set; }

    private CourtOrderJournalEntry() { }

    public CourtOrderJournalEntry(
        Guid id, Guid jurisdictionId, Guid agencyId, Guid orderId, Guid lineId, string disposition, long recordsEpoch,
        CourtOrderJournalContent content, DateTime nowUtc)
    {
        if (id == Guid.Empty || jurisdictionId == Guid.Empty || agencyId == Guid.Empty || orderId == Guid.Empty || lineId == Guid.Empty)
            throw new ArgumentException("A journal entry names its order and its line.");
        Id = id;
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OrderId = orderId;
        LineId = lineId;
        Disposition = disposition;
        RecordsEpoch = recordsEpoch;
        Format = CurrentFormat;
        Content = JsonSerializer.Serialize(content, CourtOrderJournalFileStore.Json);
        ContentSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content)));
        WrittenAtUtc = nowUtc;
    }

    public void Complete(DateTime nowUtc) => CompletedAtUtc ??= nowUtc;
}

/// <summary>What went with one scope line.</summary>
/// <param name="RecordType">The kind of record the line named.</param>
/// <param name="RecordId">Its internal id.</param>
/// <param name="Rows">
/// The rows deleted, by table: each row's id, or for a table whose rows have no id of their own, the column and id it was
/// found by (<c>IncidentId=…</c>).
/// </param>
/// <param name="Emptied">The rows that stayed and lost a pointer to a removed row, or what they held of it.</param>
/// <param name="Files">The files to delete, by store and key.</param>
public sealed record CourtOrderJournalContent(
    string RecordType,
    Guid RecordId,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Rows,
    IReadOnlyList<CourtOrderJournalEmptied> Emptied,
    IReadOnlyList<CourtOrderJournalFile> Files);

public sealed record CourtOrderJournalEmptied(string Table, string Column, IReadOnlyList<string> Ids);

public sealed record CourtOrderJournalFile(string Store, string Key);

/// <summary>
/// The journal's second home (D29, A4): one object per entry, never rewritten, and a second small object that says the entry was
/// completed. On disk today; a bucket of its own is another implementation, not a rewrite.
/// </summary>
public interface ICourtOrderJournalStore
{
    /// <summary>Stores the entry's intent. Throws when the entry is already there: an object is never rewritten.</summary>
    Task WriteIntentAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken);

    /// <summary>Stores that the entry was completed. Doing it again changes nothing.</summary>
    Task WriteCompletionAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ICourtOrderJournalStore"/>
public sealed class CourtOrderJournalFileStore(IHostEnvironment environment, IOptions<CourtOrderOptions> options) : ICourtOrderJournalStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string DefaultPath = "App_Data/court-order-journal";

    /// <summary>Where the files are.</summary>
    internal string Root { get; } = Path.GetFullPath(Path.Combine(
        environment.ContentRootPath, string.IsNullOrWhiteSpace(options.Value.JournalPath) ? DefaultPath : options.Value.JournalPath));

    internal string IntentPath(Guid entryId) => Path.Combine(Root, $"{entryId:D}.intent.json");
    internal string CompletionPath(Guid entryId) => Path.Combine(Root, $"{entryId:D}.complete.json");

    public Task WriteIntentAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken) =>
        WriteAsync(IntentPath(entry.Id), new
        {
            entry.Id, entry.JurisdictionId, entry.AgencyId, entry.OrderId, entry.LineId, entry.Disposition, entry.RecordsEpoch, entry.Format,
            entry.Content, entry.ContentSha256, entry.WrittenAtUtc,
        }, cancellationToken);

    public async Task WriteCompletionAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken)
    {
        if (!File.Exists(CompletionPath(entry.Id)))
            await WriteAsync(CompletionPath(entry.Id), new { entry.Id, entry.ContentSha256, entry.CompletedAtUtc }, cancellationToken);
    }

    /// <summary>Writes the object whole or not at all, and to the disk itself: the records are deleted on the strength of it.</summary>
    private async Task WriteAsync(string path, object value, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Root);
        else
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var temporary = Path.Combine(Root, $".{Guid.NewGuid():N}.tmp");
        try
        {
            var written = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            // Readable by the app's own user only, also in a folder somebody else made (a mounted volume).
            if (!OperatingSystem.IsWindows())
                written.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var file = new FileStream(temporary, written))
            {
                await JsonSerializer.SerializeAsync(file, value, value.GetType(), Json, cancellationToken);
                await file.FlushAsync(cancellationToken);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
