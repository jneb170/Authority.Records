using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// One line of the carried-out journal (roadmap 1.20, D29 and A4): which rows and files went when a scope line was carried out,
/// by table and internal id, and nothing of who they were about; or which record a line put under nondisclosure, or that such an order was
/// lifted (PR 6b), so that a restored backup without the mark, or with it still on, is found out. It is kept in the accounts database and again in a file, both
/// outside the records database, so that a restored backup of the records can be found out. Written as an intent before the
/// records are deleted for good, and marked complete once they are.
/// </summary>
/// <remarks>
/// An intent alone deletes nothing and proves nothing: the attempt that wrote it may have been rolled back, and its records are
/// then still the agency's. Only the entry that the scope line itself names (<c>CourtOrderScopeLine.JournalEntryId</c>), or for a lift the
/// order's own (<c>CourtOrderLift.JournalEntryId</c>), or one marked complete, was carried out. Any other is reported, never acted on.
/// </remarks>
public sealed class CourtOrderJournalEntry
{
    /// <summary>
    /// The form of <see cref="Content"/> without texts, as PR 4b wrote it. A reader that does not know a form must not skip the entry
    /// (A4), so an entry that has no text is still written in the form the previous version reads.
    /// </summary>
    public const int FormatOfRows = 1;

    /// <summary>The form with <see cref="CourtOrderJournalContent.Texts"/> (PR 5a).</summary>
    public const int FormatWithTexts = 2;

    /// <summary>The form with <see cref="CourtOrderJournalContent.Identity"/> (PR 8b), and with texts or without. Only an entry of a mistaken identity has it.</summary>
    public const int FormatWithIdentity = 3;

    /// <summary>
    /// The form with <see cref="CourtOrderJournalContent.Mark"/> (PR 6b): the line marked its record and took nothing. An older version does not know it,
    /// and hides the record until somebody has dealt with it (A4).
    /// </summary>
    public const int FormatOfMark = 4;

    /// <summary>
    /// The form of a line that sealed its record (PR 7b-1b, D18): <see cref="CourtOrderJournalContent.Mark"/> with the order's number and kind, and in
    /// <see cref="CourtOrderJournalContent.Emptied"/> the fields of the names on the record that the seal cleared (B7), by column and name record. Nothing
    /// went. A version that does not know it hides the record until somebody has dealt with it (A4), which keeps a sealed record closed.
    /// </summary>
    public const int FormatOfSeal = 5;

    /// <summary>
    /// The form with <see cref="CourtOrderJournalContent.Reduction"/> (PR 10b): the register forgot whom an order was about. Nothing went, and it names no
    /// record, so a version that does not know it leaves it alone while nothing is back. After a restore it does nothing on the order's word, as with any entry it
    /// does not understand: what the order removed is hidden, and somebody is told, until a version that knows the form has run.
    /// </summary>
    public const int FormatOfReduction = 6;

    /// <summary>
    /// The form with <see cref="CourtOrderJournalContent.Person"/> (PR 10c): a later order took the person of an order in force out of a record that stays. As
    /// with a reduction nothing went, and it names no record but by the order's own lines.
    /// </summary>
    public const int FormatOfPerson = 7;

    /// <summary>
    /// The <see cref="Disposition"/> of the entry that says that an order of nondisclosure was lifted (D20). It is about the whole order, so
    /// <see cref="LineId"/> is the order's id.
    /// </summary>
    public const string Lifted = "Lift";

    /// <summary>
    /// The <see cref="Disposition"/> of the entry that says that an order ended and was reduced (D28): the register no longer knows whom it was about. As a
    /// lift's, its <see cref="LineId"/> is the order's id.
    /// </summary>
    public const string Reduced = "Reduce";

    /// <summary>
    /// The <see cref="Disposition"/> of the entry that says on which records of an order its person is not any more, since a later order took them out, and
    /// whether the register forgot whom the order was about. Its <see cref="LineId"/> is the order's id. Each says all there is to say, so the latest one counts.
    /// </summary>
    public const string PersonOut = "PersonOut";

    /// <summary>What an entry says of an order as a whole, after it was carried out or without it: that a line was carried out is not said by one of these.</summary>
    public static readonly IReadOnlyList<string> OfWholeOrder = [Lifted, Reduced, PersonOut];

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
        Format = content.Person is not null ? FormatOfPerson
            : content.Reduction is not null ? FormatOfReduction
            : disposition == CourtOrders.Seal ? FormatOfSeal
            : content.Mark is not null ? FormatOfMark
            : content.Identity is not null ? FormatWithIdentity
            : content.Texts is null ? FormatOfRows : FormatWithTexts;
        Content = JsonSerializer.Serialize(content, CourtOrderJournalFileStore.Json);
        ContentSha256 = Digest(Content);
        WrittenAtUtc = nowUtc;
    }

    /// <summary>A copy as one of its homes has it, whether or not it is still what was written.</summary>
    internal static CourtOrderJournalEntry AsRead(
        Guid id, Guid jurisdictionId, Guid agencyId, Guid orderId, Guid lineId, string disposition, long recordsEpoch, int format, string content,
        string contentSha256, DateTime writtenAtUtc) => new()
    {
        Id = id, JurisdictionId = jurisdictionId, AgencyId = agencyId, OrderId = orderId, LineId = lineId, Disposition = disposition,
        RecordsEpoch = recordsEpoch, Format = format, Content = content, ContentSha256 = contentSha256, WrittenAtUtc = writtenAtUtc,
    };

    /// <summary>The content is what was written: it still has its digest.</summary>
    internal bool IsIntact => string.Equals(ContentSha256, Digest(Content), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two copies say the same of the same line.</summary>
    internal bool Says(CourtOrderJournalEntry other) =>
        (Id, JurisdictionId, AgencyId, OrderId, LineId, Disposition, Format, Content)
        == (other.Id, other.JurisdictionId, other.AgencyId, other.OrderId, other.LineId, other.Disposition, other.Format, other.Content);

    private static string Digest(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public void Complete(DateTime nowUtc) => CompletedAtUtc ??= nowUtc;
}

/// <summary>What went with one scope line, or what it marked.</summary>
/// <param name="RecordType">The kind of record the line named; for a lift, or an order that was reduced, the order itself.</param>
/// <param name="RecordId">Its internal id.</param>
/// <param name="Rows">
/// The rows deleted, by table: each row's id, or for a table whose rows have no id of their own, the column and id it was
/// found by (<c>IncidentId=…</c>).
/// </param>
/// <param name="Emptied">
/// The rows that stayed and lost a pointer to a removed row, or what they held of it. Of a mistaken identity also those whose pointer at the
/// person names somebody else now.
/// </param>
/// <param name="Files">The files to delete, by store and key.</param>
/// <param name="Texts">The texts of records that stay which somebody read for this line (D23, D29); null when there was none.</param>
/// <param name="Identity">For a mistaken identity: what doing it again needs beside the rows; null for any other line.</param>
/// <param name="Mark">For a line that marked its record, and for a lift: what writing the order again needs; null for any other line. Nothing went, so all else is empty.</param>
/// <param name="Reduction">For an order that was reduced: what is left of it; null for any other entry. Nothing went, so all else is empty.</param>
/// <param name="Person">For an order whose person a later one took out of a record: on which, and whether the register forgot them; null for any other entry.</param>
public sealed record CourtOrderJournalContent(
    string RecordType,
    Guid RecordId,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Rows,
    IReadOnlyList<CourtOrderJournalEmptied> Emptied,
    IReadOnlyList<CourtOrderJournalFile> Files,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CourtOrderJournalText>? Texts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourtOrderJournalIdentity? Identity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourtOrderJournalMark? Mark = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourtOrderJournalReduction? Reduction = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourtOrderJournalPerson? Person = null)
{
    /// <summary>What became of the person of an order that is in force, or was lifted (PR 10c).</summary>
    public static CourtOrderJournalContent OfPerson(Guid orderId, CourtOrderJournalPerson person) =>
        new(AuditSubjects.CourtOrder, orderId, new Dictionary<string, IReadOnlyList<string>>(), [], [], Person: person);

    /// <summary>An order that ended and was reduced (D28): what the register still says of it.</summary>
    public static CourtOrderJournalContent OfReduction(Guid orderId, CourtOrderJournalReduction reduction) =>
        new(AuditSubjects.CourtOrder, orderId, new Dictionary<string, IReadOnlyList<string>>(), [], [], Reduction: reduction);

    public static CourtOrderJournalContent OfMark(string recordType, Guid recordId, CourtOrderJournalMark mark) =>
        new(recordType, recordId, new Dictionary<string, IReadOnlyList<string>>(), [], [], Mark: mark);

    /// <summary>A line that sealed its record: the mark, and what it emptied on the name records that stay in use (B7).</summary>
    public static CourtOrderJournalContent OfSeal(string recordType, Guid recordId, CourtOrderJournalMark mark, IReadOnlyList<CourtOrderJournalEmptied> emptied) =>
        new(recordType, recordId, new Dictionary<string, IReadOnlyList<string>>(), emptied, [], Mark: mark);
}

/// <summary>
/// The order that put its records under a mark (PR 6b): as much as it takes to write it again in a restored register that does not have it, since
/// only an order can be lifted. It says no name, court or cause number.
/// </summary>
/// <param name="Year">With <paramref name="Number"/>, the agency's own number of the order.</param>
/// <param name="KindCode">One of <see cref="Modules.Records.Domain.Common.CourtOrderKinds"/>.</param>
/// <param name="PersonNameId">For an incident or a case: the name record of the person the order protects, whose details a release copy withholds.</param>
public sealed record CourtOrderJournalMark(int Year, long Number, string KindCode, Guid? PersonNameId);

/// <summary>
/// An order that the register reduced (D28, PR 10b): as much as it takes to reduce it again in a restored register that has it whole, or to write it again
/// in one that does not have it. As the register itself then does, it says no name, court or cause number, and nothing that was typed.
/// </summary>
/// <param name="Year">With <paramref name="Number"/>, the agency's own number of the order.</param>
/// <param name="KindCode">One of <see cref="Modules.Records.Domain.Common.CourtOrderKinds"/>.</param>
/// <param name="Status">What it ended as: <see cref="CourtOrders.Verified"/> or <see cref="CourtOrders.NoRecords"/>.</param>
/// <param name="EndedAtUtc">When somebody ended it. A removal that took its last record later is an entry of its own.</param>
/// <param name="EndedByUserId">Who did. Of an order that found no records the register has only who confirmed its close.</param>
/// <param name="KeptCourtReference">The agency kept the court and the cause number, so that they stay where a backup has them. They are not here.</param>
/// <param name="ReceivedOn">The day the agency got the order.</param>
/// <param name="Letters">The letters that were recorded as sent.</param>
/// <param name="Lines">
/// The order's lines that the journal has an entry of, by their internal ids: an entry that was lost since is missed by them. Without it an order that a backup
/// has as confirmed would be ended by the rest, and with it would go all that says that the lost entry's record was to be destroyed.
/// </param>
/// <param name="OfRetainedLineId">
/// The line of an earlier order from which this one was logged, to destroy a record kept closed (<see cref="Modules.Records.Domain.Entities.CourtOrder.OfRetainedLineId"/>,
/// PR 7b-4); null for any other. Custodians of records alone find such an order, whatever it removed in the end, and nothing else in the journal says which it is.
/// A version from before this reads the entry without it.
/// </param>
public sealed record CourtOrderJournalReduction(
    int Year, long Number, string KindCode, string Status, DateTime EndedAtUtc, Guid? EndedByUserId, bool KeptCourtReference, DateOnly? ReceivedOn,
    IReadOnlyList<CourtOrderJournalLetter> Letters, IReadOnlyList<Guid> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OfRetainedLineId = null);

/// <summary>
/// An order whose person a later one took out of a record that stays (PR 10c): as much as it takes for a restored register to forget the person again. It says no
/// name, court or cause number, and neither which order did it nor whom.
/// </summary>
/// <param name="KindCode">The order's kind: the entry is held against it.</param>
/// <param name="Out">The order's lines on whose record the person is not any more, by their internal ids.</param>
/// <param name="InDoubt">The lines of which somebody still has to say so.</param>
/// <param name="Forgotten">How the order had ended, where the register forgot whom it was about; null where it still knows.</param>
public sealed record CourtOrderJournalPerson(string KindCode, IReadOnlyList<Guid> Out, IReadOnlyList<Guid> InDoubt, CourtOrderJournalReduction? Forgotten);

/// <param name="Kind">One of <see cref="CourtOrders.LetterKinds"/>.</param>
/// <param name="Method">One of <see cref="CourtOrders.Methods"/>.</param>
/// <param name="IsOfEarlierReceipt">It answered the order as it first arrived, before a corrected one.</param>
public sealed record CourtOrderJournalLetter(string Kind, DateOnly SentOn, string Method, bool IsOfEarlierReceipt);

/// <summary>What became of a wrongly named person's place on a record that stays (D17). It says who has it now, by id, and not who had it.</summary>
/// <param name="Basis">One of <see cref="Modules.Records.Domain.Common.CourtOrders.IdentityBases"/>.</param>
/// <param name="SubstituteNameId">The name record of whoever has the place, or null: nobody was known.</param>
/// <param name="Moved">Of the rows deleted, those that were written again under them, by table and by the id each had until then.</param>
public sealed record CourtOrderJournalIdentity(string Basis, Guid? SubstituteNameId, IReadOnlyDictionary<string, IReadOnlyList<string>> Moved);

/// <summary>One text as the order left it: where it is, what was taken out, and the digest of what remained. It quotes nothing.</summary>
/// <param name="Spans">The parts taken out, in the text as it was (<see cref="CourtOrderTexts.Write"/>); empty when nothing in it spoke of the person.</param>
/// <param name="Digest">Of what remained (<see cref="CourtOrderProtectedTexts.DigestAsync"/>).</param>
public sealed record CourtOrderJournalText(string Table, string Column, string Id, string Spans, string Digest);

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

    /// <summary>Whether the entry's intent is there, whatever it says.</summary>
    bool HasIntent(Guid entryId);

    /// <summary>
    /// Everything the store holds. An object that cannot be read, or opened, is named, never left out. Throws when the store itself cannot be
    /// read: an empty answer means that it is empty.
    /// </summary>
    Task<CourtOrderJournalObjects> ReadAsync(CancellationToken cancellationToken);
}

/// <param name="Entries">Each intent as it reads now, with its completion when the store has one.</param>
/// <param name="Unreadable">The entries of which an object is there and cannot be read, or does not belong with the other.</param>
/// <param name="WithoutIntent">The entries that were completed and whose intent is not there, or cannot be read.</param>
public sealed record CourtOrderJournalObjects(
    IReadOnlyList<CourtOrderJournalEntry> Entries, IReadOnlySet<Guid> Unreadable, IReadOnlySet<Guid> WithoutIntent);

/// <inheritdoc cref="ICourtOrderJournalStore"/>
public sealed class CourtOrderJournalFileStore(IHostEnvironment environment, IOptions<CourtOrderOptions> options) : ICourtOrderJournalStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string DefaultPath = "App_Data/court-order-journal";
    private const string IntentSuffix = ".intent.json";
    private const string CompletionSuffix = ".complete.json";

    /// <summary>Where the files are.</summary>
    internal string Root { get; } = Path.GetFullPath(Path.Combine(
        environment.ContentRootPath, string.IsNullOrWhiteSpace(options.Value.JournalPath) ? DefaultPath : options.Value.JournalPath));

    internal string IntentPath(Guid entryId) => Path.Combine(Root, $"{entryId:D}{IntentSuffix}");
    internal string CompletionPath(Guid entryId) => Path.Combine(Root, $"{entryId:D}{CompletionSuffix}");

    public Task WriteIntentAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken) =>
        WriteAsync(IntentPath(entry.Id), new Intent(
            entry.Id, entry.JurisdictionId, entry.AgencyId, entry.OrderId, entry.LineId, entry.Disposition, entry.RecordsEpoch, entry.Format,
            entry.Content, entry.ContentSha256, entry.WrittenAtUtc), cancellationToken);

    public bool HasIntent(Guid entryId) => File.Exists(IntentPath(entryId));

    public async Task WriteCompletionAsync(CourtOrderJournalEntry entry, CancellationToken cancellationToken)
    {
        if (!File.Exists(CompletionPath(entry.Id)))
            await WriteAsync(CompletionPath(entry.Id), new Completion(entry.Id, entry.ContentSha256, entry.CompletedAtUtc!.Value), cancellationToken);
    }

    private sealed record Intent(
        Guid Id, Guid JurisdictionId, Guid AgencyId, Guid OrderId, Guid LineId, string Disposition, long RecordsEpoch, int Format, string Content,
        string ContentSha256, DateTime WrittenAtUtc);

    private sealed record Completion(Guid Id, string ContentSha256, DateTime CompletedAtUtc);

    public async Task<CourtOrderJournalObjects> ReadAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(Root))
            return new CourtOrderJournalObjects([], new HashSet<Guid>(), new HashSet<Guid>());
        var entries = new Dictionary<Guid, CourtOrderJournalEntry>();
        var (unreadable, withoutIntent) = (new HashSet<Guid>(), new HashSet<Guid>());
        foreach (var path in Directory.EnumerateFiles(Root, $"*{IntentSuffix}"))
        {
            if (!Guid.TryParse(Path.GetFileName(path)[..^IntentSuffix.Length], out var id))
                continue;
            if (await ReadAsync<Intent>(path, cancellationToken) is { Content: not null, ContentSha256: not null, Disposition: not null } intent && intent.Id == id)
                entries[id] = CourtOrderJournalEntry.AsRead(
                    id, intent.JurisdictionId, intent.AgencyId, intent.OrderId, intent.LineId, intent.Disposition, intent.RecordsEpoch, intent.Format,
                    intent.Content, intent.ContentSha256, intent.WrittenAtUtc);
            else
                unreadable.Add(id);
        }
        foreach (var path in Directory.EnumerateFiles(Root, $"*{CompletionSuffix}"))
        {
            if (!Guid.TryParse(Path.GetFileName(path)[..^CompletionSuffix.Length], out var id))
                continue;
            if (!entries.TryGetValue(id, out var entry))
                withoutIntent.Add(id);
            else
            {
                // A completion that cannot be read still says that there was one.
                var completion = await ReadAsync<Completion>(path, cancellationToken);
                var belongs = completion?.Id == id && string.Equals(completion.ContentSha256, entry.ContentSha256, StringComparison.OrdinalIgnoreCase);
                entry.Complete(belongs ? completion!.CompletedAtUtc : entry.WrittenAtUtc);
                if (!belongs)
                    unreadable.Add(id);
            }
        }
        return new CourtOrderJournalObjects([.. entries.Values], unreadable, withoutIntent);
    }

    /// <summary>The object, or null when it cannot be opened or is not one: one file copied back with the wrong owner hides no other.</summary>
    private static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        try
        {
            await using var file = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(file, Json, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes the object whole or not at all, and to the disk itself: the records are deleted on the strength of it.</summary>
    private async Task WriteAsync<T>(string path, T value, CancellationToken cancellationToken)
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
                await JsonSerializer.SerializeAsync(file, value, Json, cancellationToken);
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
