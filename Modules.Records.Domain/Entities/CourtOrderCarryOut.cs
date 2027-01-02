using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>What the executor says of a line whose record it removed, or marked.</summary>
/// <param name="JournalEntryId">The journal entry that names the rows that went (<see cref="CourtOrderScopeLine.JournalEntryId"/>).</param>
/// <param name="WasRestricted">The record was restricted or deleted when it went (<see cref="CourtOrderScopeLine.WasRestricted"/>).</param>
/// <param name="WasSealed">The record was under a court's seal then (<see cref="CourtOrderScopeLine.WasSealed"/>).</param>
/// <param name="Cleared">For a line that sealed its record: the fields of the names on it that were emptied, with what each held (B7); null otherwise.</param>
public sealed record CourtOrderLineRemoval(
    Guid JournalEntryId, bool WasRestricted, bool WasSealed = false, IReadOnlyList<CourtOrderClearedNameField>? Cleared = null);

/// <summary>One field of a name record that a seal emptied, and what it held (B7).</summary>
/// <param name="Field">One of <see cref="CourtOrders.NameFields"/>.</param>
/// <param name="Value">What it held; null where it was empty and only past values of it were closed (roadmap 1.29, D16).</param>
public sealed record CourtOrderClearedNameField(Guid NameId, string Field, string? Value);

/// <summary>
/// What carrying out a scope line did to one table (roadmap 1.20, D27): the rows found there that the line reached, and the
/// rows cleared. A table with nothing to clear has no row. The certificate is printed from these, and they are what is kept
/// when the order is reduced (D28): a table's name and two numbers say nothing of the person.
/// </summary>
public sealed class CourtOrderStoreCount
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid LineId { get; private set; }

    /// <summary>The table, as <c>CourtOrderStoreCatalog</c> names it.</summary>
    public string Store { get; private set; } = string.Empty;

    public int Found { get; private set; }

    /// <summary>Rows deleted, or emptied of what pointed at the removed record.</summary>
    public int Cleared { get; private set; }

    private CourtOrderStoreCount() { }

    public CourtOrderStoreCount(Guid orderId, Guid lineId, string store, int found, int cleared)
    {
        if (string.IsNullOrWhiteSpace(store) || found < 0 || cleared < 0 || cleared > found)
            throw new ArgumentException("A count names its table, and clears no more than it found.");
        Id = Guid.NewGuid();
        OrderId = orderId;
        LineId = lineId;
        Store = store;
        Found = found;
        Cleared = cleared;
    }
}

/// <summary>
/// A copy of one of an order's records that left the agency, as the list stood when the order was carried out (D30), or when the
/// system first waited to remove its records again after a restore: whom, when, how and by whom, never what it said. The rows the
/// list was read from go with the records. Deleted when the order is reduced (D28).
/// </summary>
public sealed class CourtOrderCopyLeft
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.CopyKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    public string? Recipient { get; private set; }
    public DateOnly OnDate { get; private set; }
    public string? Format { get; private set; }

    /// <summary>The copy's own number, which a clerk quotes: the output's, the request's, the filing's or the submission's.</summary>
    public string? Reference { get; private set; }

    public Guid? ByUserId { get; private set; }

    /// <summary>The scope lines whose record was in it, joined by spaces.</summary>
    public string LineIds { get; private set; } = string.Empty;

    /// <summary>
    /// Whether it is a copy of an incident: only someone who can open the incident is shown it, also when the line they can open
    /// is that of an arrest on it.
    /// </summary>
    public bool IsOfIncident { get; private set; }

    /// <summary>
    /// The incident it is a copy of, where that incident was not on the order. Null for one that was (its own line, among
    /// <see cref="LineIds"/>, says who may open it), and emptied when a later order removes the incident: nobody can be asked any
    /// more, so the copy is shown to nobody and still counted.
    /// </summary>
    public Guid? OfIncidentId { get; private set; }

    /// <summary>
    /// Whether it tells of a record that a court had sealed when the list was stored, a filing that names a sealed arrest, or of an incident that a later order
    /// removed while it was sealed: a custodian of records alone is shown it, and nobody else is told that one is left out (roadmap 1.20 PR 10d).
    /// </summary>
    public bool IsOfSealedRecord { get; private set; }

    /// <summary>Where it stood in the list, the latest first.</summary>
    public int Position { get; private set; }

    private CourtOrderCopyLeft() { }

    public CourtOrderCopyLeft(
        Guid orderId, int position, string kind, string? recipient, DateOnly onDate, string? format, string? reference, Guid? byUserId,
        IEnumerable<Guid> lineIds, bool isOfIncident, Guid? ofIncidentId, bool isOfSealedRecord = false)
    {
        if (!CourtOrders.CopyKinds.Contains(kind))
            throw new ArgumentException("Not a kind of copy the register lists.", nameof(kind));
        Id = Guid.NewGuid();
        OrderId = orderId;
        Position = position;
        Kind = kind;
        Recipient = recipient;
        OnDate = onDate;
        Format = format;
        Reference = reference;
        ByUserId = byUserId;
        LineIds = string.Join(' ', lineIds.Order().Select(id => id.ToString("D")));
        IsOfIncident = isOfIncident;
        OfIncidentId = ofIncidentId;
        IsOfSealedRecord = isOfSealedRecord;
    }

    public IReadOnlyList<Guid> Lines() =>
        [.. LineIds.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];
}

/// <summary>
/// A file of a removed record, to delete once the transaction that removed the record is committed (D31): a file cannot be put
/// back by a rollback. The row goes when the file is gone, and the order is carried out when none is left.
/// </summary>
public sealed class CourtOrderPendingFile
{
    /// <summary>The store of the mugshot images.</summary>
    public const string MugshotStore = "Mugshot";

    /// <summary>The store of the files kept on records (roadmap 1.8).</summary>
    public const string RecordFileStore = "RecordFile";

    public const int KeyMaxLength = 1000;

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary><see cref="MugshotStore"/> or <see cref="RecordFileStore"/>.</summary>
    public string Store { get; private set; } = string.Empty;

    /// <summary>The file's key in its store: ids and dates, never a name a person typed.</summary>
    public string Key { get; private set; } = string.Empty;

    public DateTime ListedAtUtc { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }

    private CourtOrderPendingFile() { }

    public CourtOrderPendingFile(Guid orderId, string store, string key, DateTime nowUtc)
    {
        if (store is not (MugshotStore or RecordFileStore) || string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A file to delete names its store and its key.");
        Id = Guid.NewGuid();
        OrderId = orderId;
        Store = store;
        Key = key;
        ListedAtUtc = nowUtc;
    }

    /// <summary>The file could not be deleted; it is tried again.</summary>
    public void Failed(DateTime nowUtc)
    {
        Attempts++;
        LastAttemptAtUtc = nowUtc;
    }
}
