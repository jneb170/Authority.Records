using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>What kind of count it is (roadmap 1.11, D19). Stored by name.</summary>
public enum EvidenceInventoryKind
{
    /// <summary>A custodian's routine count (<c>evidence.custody</c>).</summary>
    Inventory = 0,

    /// <summary>A count by someone who has not handled the items (<c>evidence.audit</c>): its conductor and witness are independent.</summary>
    Audit = 1,
}

/// <summary>Where a count is. Stored by name.</summary>
public enum EvidenceInventoryStatus
{
    Open = 0,
    Completed = 1,
    Cancelled = 2,
}

/// <summary>What one line of a count says about a tag (D19). Stored by name. A tag's last line in the count is its outcome.</summary>
public enum EvidenceInventoryResult
{
    /// <summary>Recorded at opening: the system places the item in the counted locations, and it is still to be found.</summary>
    Expected = 0,

    /// <summary>Scanned where the system places it.</summary>
    Found = 1,

    /// <summary>Scanned in another of the counted locations than the one the system places it in.</summary>
    FoundElsewhere = 2,

    /// <summary>Scanned in the counted locations while the system places it outside them (another location, a person, a party, missing).</summary>
    Unexpected = 3,

    /// <summary>A tag that is none of this agency's: one of another agency's reads the same as one that does not exist (D24).</summary>
    UnknownTag = 4,

    /// <summary>Expected and not scanned, but a custody event moved it after the count opened: not missing.</summary>
    MovedDuringCount = 5,

    /// <summary>Expected, not scanned, and not moved since the count opened.</summary>
    Missing = 6,
}

/// <summary>An evidence item as the system has it at the moment a line is recorded: what the count compares a scan with.</summary>
/// <param name="LastSequence">Its last custody event: the point of its chain the line was compared with.</param>
/// <param name="Location">The storage location it is in, with its path as shown; null when it is in none.</param>
/// <param name="LocationTreePath">That location's place in the tree (<see cref="EvidenceStorageLocation.Path"/>).</param>
public sealed record EvidenceCountedItem(
    Guid Id, string TagNumber, int LastSequence, EvidenceStatus Status, EvidenceLocationRef? Location, string? LocationTreePath);

/// <summary>What a tag's last line in the count said, when it has one.</summary>
public sealed record EvidenceTagOutcome(EvidenceInventoryResult Result, Guid? ScannedLocationId);

/// <summary>One scanned tag: the agency's item it names (null: none), and what the count already says of it.</summary>
public sealed record EvidenceScan(string TagNumber, EvidenceCountedItem? Item, EvidenceTagOutcome? Before);

/// <summary>An item expected at opening that no scan found, as it is at completion.</summary>
/// <param name="MovedSinceOpening">A custody event put it somewhere else, or took it out, after the count opened.</param>
public sealed record EvidenceNotFound(EvidenceCountedItem Item, bool MovedSinceOpening);

/// <summary>How many tags of a count have each outcome.</summary>
public sealed record EvidenceInventoryTally(int Found, int FoundElsewhere, int Unexpected, int UnknownTag, int MovedDuringCount, int Missing)
{
    /// <summary>What the custodian must resolve: everything but what was found in its place and what moved during the count.</summary>
    public int Discrepancies => FoundElsewhere + Unexpected + UnknownTag + Missing;

    public static bool IsDiscrepancy(EvidenceInventoryResult result) => result is EvidenceInventoryResult.FoundElsewhere
        or EvidenceInventoryResult.Unexpected or EvidenceInventoryResult.UnknownTag or EvidenceInventoryResult.Missing;
}

/// <summary>
/// One count of a storage location and every location beneath it against the system (roadmap 1.11, D19): a custodian's
/// inventory, or an audit by someone who has not handled the items. Opening it records the items expected there; scans add lines;
/// completing it adds a line for each expected item no scan found, so the discrepancies are written once and a later move changes
/// none of them. It records facts only: no line moves an item, and each discrepancy is resolved by ordinary custody acts.
/// </summary>
/// <remarks>
/// <para>
/// Its lines (<see cref="EvidenceInventoryLine"/>) are returned for the caller to add in the same save, as an item's events are.
/// <see cref="LastSequence"/> moves with them, so a scan saved at the same moment as another, as the completion or as the
/// cancellation conflicts (the row version) instead of being added to a closed count. A closed count never changes
/// (<c>EvidenceAppendOnlyGuard</c>), and none is ever deleted.
/// </para>
/// <para>
/// Fixed rules, not settings (the spec's settings section): an audit's conductor alone scans and completes it; its conductor and
/// its witness have recorded no custody event on an item of the counted locations since their last completed audit, checked when
/// it opens and again when it is completed; and a witness is never the conductor.
/// </para>
/// </remarks>
public sealed class EvidenceInventory : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>The most tags one request scans.</summary>
    public const int MaxScans = 200;

    public const int ReasonMaxLength = 500;

    public const string ClosedCode = "evidence-inventory.closed";
    public const string NotConductorCode = "evidence-inventory.not-conductor";
    public const string NotIndependentCode = "evidence-inventory.not-independent";
    public const string WitnessCode = "evidence-inventory.witness";
    public const string LocationCode = "evidence-inventory.location";
    public const string ScanLocationCode = "evidence-inventory.scan-location";
    public const string ScansCode = "evidence-inventory.scans";
    public const string ReasonCode = "evidence-inventory.reason";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The short number people use, assigned by the database.</summary>
    public long RecordNumber { get; private set; }

    public EvidenceInventoryKind Kind { get; private set; }

    /// <summary>The location counted, with every one beneath it.</summary>
    public Guid LocationId { get; private set; }

    /// <summary>Its path as it was when the count opened (codes and names, D10).</summary>
    public string LocationPath { get; private set; } = string.Empty;

    /// <summary>
    /// Its place in the tree when the count opened (<see cref="EvidenceStorageLocation.Path"/>): a location whose own begins with it
    /// is counted. It cannot move while the count is open.
    /// </summary>
    public string SubtreePath { get; private set; } = string.Empty;

    public Guid OpenedByUserId { get; private set; }
    public string OpenedByName { get; private set; } = string.Empty;
    public DateTime OpenedAtUtc { get; private set; }

    /// <summary>The person who carries out the count: whoever opened it unless they named another.</summary>
    public Guid ConductorUserId { get; private set; }
    public string ConductorName { get; private set; } = string.Empty;

    /// <summary>A second person present, as whoever opened it named them: they record no confirmation, unlike a custody act's witness.</summary>
    public Guid? WitnessUserId { get; private set; }
    public string? WitnessName { get; private set; }

    public EvidenceInventoryStatus Status { get; private set; }

    /// <summary>How many items the system placed in the counted locations when it opened.</summary>
    public int ExpectedCount { get; private set; }

    /// <summary>The sequence of its last line.</summary>
    public int LastSequence { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }

    /// <summary>Who completed or cancelled it.</summary>
    public Guid? ClosedByUserId { get; private set; }
    public string? ClosedByName { get; private set; }

    /// <summary>Why it was cancelled, as typed: never in an audit row.</summary>
    public string? CancelReason { get; private set; }

    /// <summary>How many of its tags are a discrepancy, written when it is completed (<see cref="EvidenceInventoryTally.Discrepancies"/>).</summary>
    public int? DiscrepancyCount { get; private set; }

    private EvidenceInventory() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Opens a count of <paramref name="place"/> and every location beneath it, with a line for each item expected there. Whether
    /// another count of the same locations is open is the handler's to check.
    /// </summary>
    /// <param name="treePath">The location's place in the tree.</param>
    /// <param name="expected">Every item the system places in the counted locations now, whoever may see it.</param>
    /// <param name="whoHandled">Of the conductor and the witness, those who recorded a custody event on an item of these locations since their last completed audit.</param>
    public static (EvidenceInventory Count, IReadOnlyList<EvidenceInventoryLine> Lines) Open(
        Guid jurisdictionId, Guid agencyId, EvidenceInventoryKind kind, EvidencePlace place, string treePath,
        EvidencePerson openedBy, EvidencePerson conductor, EvidencePerson? witness,
        IReadOnlyCollection<EvidenceCountedItem> expected, IReadOnlyCollection<Guid> whoHandled, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentException.ThrowIfNullOrEmpty(treePath);
        ArgumentNullException.ThrowIfNull(expected);
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new DomainException(LocationCode, "A count belongs to an agency.");
        if (!Enum.IsDefined(kind))
            throw new DomainException("evidence-inventory.kind", "Choose an inventory or an audit.");
        if (!place.IsActive)
            throw new DomainException(LocationCode, "Choose a storage location in use.");
        if (string.IsNullOrWhiteSpace(place.Path) || place.Path.Length > EvidenceCustodyEvent.PathMaxLength)
            throw new DomainException(LocationCode, "Name the location with its path.");

        var opener = EvidencePerson.Checked(openedBy, "person opening it");
        var lead = EvidencePerson.Checked(conductor, "conductor");
        var second = witness is null ? null : EvidencePerson.Checked(witness, "witness");
        if (second?.UserId == lead.UserId)
            throw new DomainException(WitnessCode, "The witness is a second person, not the conductor.");

        var now = Millisecond(nowUtc);
        var count = new EvidenceInventory
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = kind,
            LocationId = place.Id,
            LocationPath = place.Path,
            SubtreePath = treePath,
            OpenedByUserId = opener.UserId,
            OpenedByName = opener.Name,
            OpenedAtUtc = now,
            ConductorUserId = lead.UserId,
            ConductorName = lead.Name,
            WitnessUserId = second?.UserId,
            WitnessName = second?.Name,
            Status = EvidenceInventoryStatus.Open,
            ExpectedCount = expected.Count,
        };
        count.RequireIndependence(whoHandled);

        var lines = new List<EvidenceInventoryLine>(expected.Count);
        foreach (var item in expected.OrderBy(i => i.TagNumber, StringComparer.Ordinal))
        {
            if (!count.Counts(item.LocationTreePath))
                throw new ArgumentException("An expected item is in the counted locations.", nameof(expected));
            lines.Add(count.Line(EvidenceInventoryResult.Expected, item.TagNumber, item, null, opener, now));
        }
        count.AddDomainEvent(count.Changed(EvidenceInventoryChanges.Opened, null));
        return (count, lines);
    }

    /// <summary>
    /// Records tags scanned in <paramref name="place"/>, one of the counted locations, each compared with where the system places
    /// its item at this moment. A tag named twice is one scan, and one the count already says the same of, in the same location, adds
    /// no line, so a batch sent again changes nothing unless a tag was scanned elsewhere or its item moved in between: it is then a new
    /// scan. Returns the lines to add.
    /// </summary>
    public IReadOnlyList<EvidenceInventoryLine> RecordScans(
        EvidencePlace place, string placeTreePath, IReadOnlyList<EvidenceScan> scans, EvidencePerson by, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(scans);
        var person = RequireCounting(by);
        if (scans.Count is < 1 or > MaxScans)
            throw new DomainException(ScansCode, $"Scan 1 to {MaxScans} tags at a time.");
        if (!Counts(placeTreePath))
            throw new DomainException(ScanLocationCode, "Scan in the location being counted, or one beneath it.");

        var now = Millisecond(nowUtc);
        var lines = new List<EvidenceInventoryLine>();
        foreach (var scan in scans.DistinctBy(s => s.TagNumber, StringComparer.Ordinal))
        {
            var result = ResultOf(scan.Item, place.Id);
            if (scan.Before is { } before && before.Result == result && before.ScannedLocationId == place.Id)
                continue;
            lines.Add(Line(result, scan.TagNumber, scan.Item, place.Ref, person, now));
        }
        return lines;
    }

    /// <summary>What a scan of <paramref name="item"/> in <paramref name="scannedIn"/> finds, against where the system places it now.</summary>
    public EvidenceInventoryResult ResultOf(EvidenceCountedItem? item, Guid scannedIn) => item switch
    {
        null => EvidenceInventoryResult.UnknownTag,
        { Location: null } => EvidenceInventoryResult.Unexpected,
        { Location: { } at } when at.Id == scannedIn => EvidenceInventoryResult.Found,
        _ => Counts(item.LocationTreePath) ? EvidenceInventoryResult.FoundElsewhere : EvidenceInventoryResult.Unexpected,
    };

    /// <summary>
    /// Whether an act explains why no scan found an expected item: it was moved since the count opened, by an act
    /// (<see cref="MovedBy"/>) or by a correction that left it in another location, or its custody ended. Never of an item the system itself has
    /// as missing, whatever moved it first, nor of one written off as missing since.
    /// </summary>
    public static bool MovedMeanwhile(EvidenceCountedItem now, IEnumerable<EvidenceCustodyEvent> since, Guid? expectedIn)
    {
        ArgumentNullException.ThrowIfNull(now);
        var acts = since.ToList();
        // Nothing follows a write-off but the find of the item, or a correction of an earlier act.
        var writtenOff = acts.Where(e => e.Kind != EvidenceCustodyKind.Corrected).MaxBy(e => e.Sequence)?.Kind == EvidenceCustodyKind.WrittenOff;
        return now.Status != EvidenceStatus.Missing && !writtenOff && (MovedBy(acts, expectedIn) || now.Location?.Id != expectedIn);
    }

    /// <summary>
    /// Whether the acts recorded on an item since the count opened (<paramref name="since"/>) put it anywhere but where it was expected
    /// (<paramref name="expectedIn"/>), though it came back since. Each act is read as its correction left it, as the chain's replay
    /// does: one set aside moved nothing, so recording a move and correcting it away does not explain a missing item; nor does
    /// reporting it missing and found where it was.
    /// </summary>
    public static bool MovedBy(IEnumerable<EvidenceCustodyEvent> since, Guid? expectedIn)
    {
        var acts = since.ToList();
        var corrections = acts.Where(e => e.Kind == EvidenceCustodyKind.Corrected).ToDictionary(e => e.CorrectsEventId!.Value);
        return acts.Any(e =>
        {
            if (e.Kind == EvidenceCustodyKind.Corrected)
                return false;
            var to = e.To;
            if (corrections.TryGetValue(e.Id, out var correction))
                to = correction.From is null && correction.To is null ? null : correction.To ?? to;
            return to is not null && (to.Location is null || to.Location.Id != expectedIn);
        });
    }

    /// <summary>
    /// Completes the count: a line for each expected item no scan found, <see cref="EvidenceInventoryResult.MovedDuringCount"/> when
    /// a custody event moved it after the count opened and <see cref="EvidenceInventoryResult.Missing"/> otherwise. Nothing is
    /// resolved: each discrepancy is a custodian's to act on. Returns the lines to add.
    /// </summary>
    /// <param name="scanned">The outcomes of the tags scanned so far.</param>
    /// <param name="whoHandled">As when it opened, of the acts recorded since: an audit whose conductor or witness handled an item meanwhile is not an audit.</param>
    public IReadOnlyList<EvidenceInventoryLine> Complete(
        IReadOnlyCollection<EvidenceNotFound> notFound, EvidenceInventoryTally scanned, IReadOnlyCollection<Guid> whoHandled,
        EvidencePerson by, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(notFound);
        ArgumentNullException.ThrowIfNull(scanned);
        var person = RequireCounting(by);
        RequireIndependence(whoHandled);

        var now = Millisecond(nowUtc);
        var lines = notFound.OrderBy(n => n.Item.TagNumber, StringComparer.Ordinal)
            .Select(n => Line(n.MovedSinceOpening ? EvidenceInventoryResult.MovedDuringCount : EvidenceInventoryResult.Missing,
                n.Item.TagNumber, n.Item, null, person, now))
            .ToList();
        var tally = scanned with
        {
            MovedDuringCount = notFound.Count(n => n.MovedSinceOpening),
            Missing = notFound.Count(n => !n.MovedSinceOpening),
        };

        Status = EvidenceInventoryStatus.Completed;
        CompletedAtUtc = now;
        ClosedByUserId = person.UserId;
        ClosedByName = person.Name;
        DiscrepancyCount = tally.Discrepancies;
        AddDomainEvent(Changed(EvidenceInventoryChanges.Completed, tally));
        return lines;
    }

    /// <summary>
    /// Cancels an open count, with the reason: its lines stay, and it says nothing of what was not scanned. Not its conductor's alone
    /// (the handler checks who may), so one left behind does not block the location.
    /// </summary>
    public void Cancel(string? reason, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen();
        var person = EvidencePerson.Checked(by, "person cancelling it");
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > ReasonMaxLength)
            throw new DomainException(ReasonCode, $"Say why it is cancelled, in 1 to {ReasonMaxLength} characters.");

        Status = EvidenceInventoryStatus.Cancelled;
        CancelledAtUtc = Millisecond(nowUtc);
        ClosedByUserId = person.UserId;
        ClosedByName = person.Name;
        CancelReason = trimmed;
        AddDomainEvent(Changed(EvidenceInventoryChanges.Cancelled, null));
    }

    /// <summary>Whether a location, by its place in the tree, is one of those counted.</summary>
    public bool Counts(string? treePath) => treePath is not null && treePath.StartsWith(SubtreePath, StringComparison.Ordinal);

    /// <summary>
    /// Whether a count of the location at <paramref name="treePath"/> would count a location this one does: it is the same one, above
    /// it or beneath it. Only one such count is open at a time (D19).
    /// </summary>
    public static bool Overlap(string subtreePath, string treePath) =>
        subtreePath.StartsWith(treePath, StringComparison.Ordinal) || treePath.StartsWith(subtreePath, StringComparison.Ordinal);

    private void RequireOpen()
    {
        if (Status != EvidenceInventoryStatus.Open)
            throw new DomainException(ClosedCode, $"This count is {Status.ToString().ToLowerInvariant()}: nothing is added to it.");
    }

    /// <summary>The count is open, and an audit is counted by its conductor alone, whose independence was checked.</summary>
    private EvidencePerson RequireCounting(EvidencePerson by)
    {
        RequireOpen();
        var person = EvidencePerson.Checked(by, "person counting");
        if (Kind == EvidenceInventoryKind.Audit && person.UserId != ConductorUserId)
            throw new DomainException(NotConductorCode, "Only the conductor of an audit scans and completes it.");
        return person;
    }

    private void RequireIndependence(IReadOnlyCollection<Guid> whoHandled)
    {
        ArgumentNullException.ThrowIfNull(whoHandled);
        if (Kind != EvidenceInventoryKind.Audit)
            return;
        var who = whoHandled.Contains(ConductorUserId) ? "conductor"
            : WitnessUserId is { } witness && whoHandled.Contains(witness) ? "witness"
            : null;
        if (who is not null)
            throw new DomainException(NotIndependentCode,
                $"The {who} of an audit has recorded no custody act on an item of these locations since their last completed audit. "
                + "Have someone else do it, or count it as an inventory.");
    }

    private EvidenceInventoryLine Line(EvidenceInventoryResult result, string tag, EvidenceCountedItem? item, EvidenceLocationRef? scannedIn,
        EvidencePerson by, DateTime now) =>
        EvidenceInventoryLine.Create(this, ++LastSequence, result, tag, item, scannedIn, by, now);

    private EvidenceInventoryChangedDomainEvent Changed(string change, EvidenceInventoryTally? tally) => new(
        Id, JurisdictionId, AgencyId, change, Kind.ToString(), LocationId, ConductorUserId, WitnessUserId, ExpectedCount,
        tally?.Found, tally?.FoundElsewhere, tally?.Unexpected, tally?.UnknownTag, tally?.MovedDuringCount, tally?.Missing);

    private static DateTime Millisecond(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}

/// <summary>
/// One line of a count (roadmap 1.11, D19): what was expected at opening, what a scan found, or what completing it found missing.
/// Inserted once and never updated or deleted (<c>EvidenceAppendOnlyGuard</c>, and triggers on PostgreSQL). Not a custody event:
/// it moves nothing. It keeps where the system placed the item at that moment, as of which event of its chain, so the comparison
/// can be read after the item moves on.
/// </summary>
public sealed class EvidenceInventoryLine : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceInventoryId { get; private set; }

    /// <summary>1 for the count's first line, then one more for each; unique in the count. A tag's outcome is its last line's.</summary>
    public int Sequence { get; private set; }

    public EvidenceInventoryResult Result { get; private set; }

    /// <summary>The tag: the expected item's, or as scanned (upper-cased).</summary>
    public string TagNumber { get; private set; } = string.Empty;

    /// <summary>The agency's item with that tag; null for <see cref="EvidenceInventoryResult.UnknownTag"/>.</summary>
    public Guid? EvidenceItemId { get; private set; }

    /// <summary>The item's last custody event when the line was recorded.</summary>
    public int? ItemSequence { get; private set; }

    /// <summary>Where the system had the item when the line was recorded: its status, and its location when it was in one.</summary>
    public EvidenceStatus? ItemStatus { get; private set; }
    public Guid? ItemLocationId { get; private set; }
    public string? ItemLocationPath { get; private set; }

    /// <summary>The location it was scanned in; null for a line no scan made.</summary>
    public Guid? ScannedLocationId { get; private set; }
    public string? ScannedLocationPath { get; private set; }

    /// <summary>When the server recorded the line: the scan's time for a scanned tag.</summary>
    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;

    private EvidenceInventoryLine() { }

    internal static EvidenceInventoryLine Create(EvidenceInventory count, int sequence, EvidenceInventoryResult result, string tag,
        EvidenceCountedItem? item, EvidenceLocationRef? scannedIn, EvidencePerson by, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > EvidenceTags.MaxLength || (item is not null && item.TagNumber != tag))
            throw new DomainException(EvidenceInventory.ScansCode, "Name the tag as it is printed.");
        return new EvidenceInventoryLine
        {
            Id = Guid.NewGuid(),
            JurisdictionId = count.JurisdictionId,
            AgencyId = count.AgencyId,
            EvidenceInventoryId = count.Id,
            Sequence = sequence,
            Result = result,
            TagNumber = tag,
            EvidenceItemId = item?.Id,
            ItemSequence = item?.LastSequence,
            ItemStatus = item?.Status,
            ItemLocationId = item?.Location?.Id,
            ItemLocationPath = item?.Location?.Path,
            ScannedLocationId = scannedIn?.Id,
            ScannedLocationPath = scannedIn?.Path,
            RecordedAtUtc = now,
            RecordedByUserId = by.UserId,
            RecordedByName = by.Name,
        };
    }
}
