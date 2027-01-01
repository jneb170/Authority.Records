using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// Rules the evidence item requests share (roadmap 1.11 PR 3b): which items the caller sees, finding them by id or tag, the
/// people and places an act names, the agency's picklist codes, and saving.
/// </summary>
/// <remarks>
/// <para>
/// <b>Visibility</b> (roadmap 1.11 PR 3c, D23 and D24): every read and every command that names an item goes through
/// <see cref="Visible"/>, the agency's items as <c>WhereVisibleTo</c> shows them to the caller (<c>evidence.read</c>'s scope, and
/// for an item taken in from a restricted report a custodian within that scope or a user who qualifies for the report), so an
/// item the caller may not see is refused in the words of one that does not exist (<see cref="NotFoundMessage"/>), in a batch
/// too. A rule's own check (an item already held, the item's pending acts) reads past it and answers only with the rule's code.
/// </para>
/// <para>
/// <b>By its tag alone</b> (roadmap 1.20; the owner's ruling of 23 December 2026): a custodian of evidence is told of an item from a report a
/// court sealed by its tag, its shelf and that it is under a legal hold, never why (<see cref="TagOnly"/>). They may move it and check it in;
/// every other act on it waits for a custodian of records, to whom it is an item like any other (<see cref="LegalHoldCode"/>).
/// </para>
/// </remarks>
internal static class EvidenceItemRules
{
    /// <summary>The answer for an item that does not exist, is another agency's, or the caller may not see: a 404.</summary>
    internal const string NotFoundMessage = "Evidence item record not found.";

    /// <summary>The code a batch gives an item it did not find (or the caller may not see).</summary>
    internal const string NotFoundCode = "evidence.not-found";

    /// <summary>The code of an act refused on an item the caller is told of by its tag alone (<see cref="TagOnly"/>).</summary>
    internal const string LegalHoldCode = "evidence.legal-hold";

    /// <summary>What a refusal says of such an item, whatever stands in the way: not what state it is in, nor why it is held.</summary>
    internal const string LegalHoldMessage = "The item is under a legal hold. A custodian of records does this.";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before working with its evidence.");
        return agencyId;
    }

    /// <summary>
    /// The agency's items the caller sees (D24, <c>WhereVisibleTo</c>): none outside the active agency. Tracked: callers that only
    /// read add <c>AsNoTracking</c>.
    /// </summary>
    public static IQueryable<EvidenceItem> Visible(IApplicationDbContext db, Guid agencyId) =>
        agencyId == Guid.Empty
            ? db.EvidenceItems.Where(_ => false)
            : db.EvidenceItems.WhereVisibleTo(db.Access).Where(i => i.AgencyId == agencyId);

    /// <summary>
    /// The agency's items the caller is told of by their tag, their shelf and "legal hold" alone (<c>WhereTagOnlyTo</c>). Whoever reads one
    /// from here shows nothing else of it.
    /// </summary>
    public static IQueryable<EvidenceItem> TagOnly(IApplicationDbContext db, Guid agencyId) =>
        agencyId == Guid.Empty
            ? db.EvidenceItems.Where(_ => false)
            : db.EvidenceItems.WhereTagOnlyTo(db.Access).Where(i => i.AgencyId == agencyId);

    /// <summary><see cref="Visible"/> and <see cref="TagOnly"/> together: ask <see cref="TagOnlyAmongAsync"/> which each is before it is shown.</summary>
    public static IQueryable<EvidenceItem> VisibleOrTagOnly(IApplicationDbContext db, Guid agencyId) =>
        agencyId == Guid.Empty
            ? db.EvidenceItems.Where(_ => false)
            : db.EvidenceItems.WhereVisibleOrTagOnlyTo(db.Access).Where(i => i.AgencyId == agencyId);

    /// <summary>
    /// The agency's items from a report whose seal is closed to the caller, told of or not: to decide what else must not be said, a request's
    /// reason among it, and never to show.
    /// </summary>
    public static IQueryable<EvidenceItem> SealedToCaller(IApplicationDbContext db, Guid agencyId) =>
        agencyId == Guid.Empty
            ? db.EvidenceItems.Where(_ => false)
            : db.EvidenceItems.WhereReportSealedTo(db.Access).Where(i => i.AgencyId == agencyId);

    /// <summary>The agency's items from a report a court sealed, whoever asks: for a paper that is read outside the agency (roadmap 1.20; 3.3 B9).</summary>
    public static IQueryable<EvidenceItem> OfSealedReports(IApplicationDbContext db, Guid agencyId)
    {
        var sealedRecords = SealedRecords.Ids(db);
        return db.EvidenceItems.Where(i => i.AgencyId == agencyId && agencyId != Guid.Empty && sealedRecords.Contains(i.OwnerId));
    }

    /// <summary>Which of <paramref name="itemIds"/> the caller is told of by their tag alone.</summary>
    public static async Task<IReadOnlySet<Guid>> TagOnlyAmongAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0 || !db.Access.IsToldOfSealedEvidence()
            ? new HashSet<Guid>()
            : await TagOnly(db, agencyId).Where(i => itemIds.Contains(i.Id)).Select(i => i.Id).ToHashSetAsync(cancellationToken);

    /// <summary>
    /// Which of <paramref name="itemIds"/>, which the caller sees or is told of, a paper or a file names by their tag alone: whoever prints it, their custodian of records
    /// too, since it is read by others afterwards (roadmap 1.20 PR 10d; 3.3 B9). On the screen it is <see cref="TagOnlyAmongAsync"/>.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> TagOnlyOnPaperAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0
            ? new HashSet<Guid>()
            : await OfSealedReports(db, agencyId).Where(i => itemIds.Contains(i.Id)).Select(i => i.Id).ToHashSetAsync(cancellationToken);

    /// <summary>The caller's visible item, tracked, or the refusal of <see cref="NotFoundAsync"/>.</summary>
    public static async Task<EvidenceItem> FindAsync(IApplicationDbContext db, Guid agencyId, Guid itemId, CancellationToken cancellationToken)
        => await Visible(db, agencyId).FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
           ?? throw await NotFoundAsync(db, agencyId, [itemId], cancellationToken);

    /// <summary>
    /// What an act or a print of <paramref name="itemIds"/>, not all of them the caller's to see, is refused with: that one is under a legal
    /// hold, where they are told of it by its tag, or "Evidence item record not found."
    /// </summary>
    public static async Task<Exception> NotFoundAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        (await TagOnlyAmongAsync(db, agencyId, itemIds, cancellationToken)).Count > 0
            ? new DomainException(LegalHoldCode, LegalHoldMessage)
            : new InvalidOperationException(NotFoundMessage);

    /// <summary>
    /// The items a request names, tracked, in its order (ids, then tags), each once, and a refusal for each it does not find among those
    /// the caller sees (another agency's, an unseen one and an unknown one read alike) or names twice. One they are told of by its tag alone
    /// is refused as under a legal hold, unless <paramref name="takesTagOnly"/>: it is then among the items. <c>TagOnly</c> holds them either way.
    /// </summary>
    public static async Task<(List<EvidenceItem> Items, List<EvidenceBatchRefusal> Refusals, IReadOnlyDictionary<Guid, EvidenceItem> TagOnly)> NamedAsync(IApplicationDbContext db,
        Guid agencyId, IReadOnlyList<Guid>? itemIds, IReadOnlyList<string>? itemTags, bool takesTagOnly, CancellationToken cancellationToken)
    {
        var ids = (itemIds ?? []).ToList();
        var tags = (itemTags ?? []).Select(t => EvidenceTags.NormalizePrePrinted(t) ?? t.Trim()).ToList();
        var found = await VisibleOrTagOnly(db, agencyId).Where(i => ids.Contains(i.Id) || tags.Contains(i.TagNumber)).ToListAsync(cancellationToken);
        var byId = found.ToDictionary(i => i.Id);
        var tagOnly = (await TagOnlyAmongAsync(db, agencyId, byId.Keys, cancellationToken)).ToDictionary(id => id, id => byId[id]);
        var byTag = found.ToDictionary(i => i.TagNumber, StringComparer.Ordinal);

        var items = new List<EvidenceItem>();
        var refusals = new List<EvidenceBatchRefusal>();
        var seen = new HashSet<Guid>();
        foreach (var (label, item) in ids.Select(id => (id.ToString(), byId.GetValueOrDefault(id)))
                     .Concat(tags.Select(tag => (tag, byTag.GetValueOrDefault(tag)))))
        {
            if (item is null)
                refusals.Add(new EvidenceBatchRefusal(label, NotFoundCode, NotFoundMessage));
            else if (!seen.Add(item.Id))
                refusals.Add(new EvidenceBatchRefusal(item.TagNumber, "evidence.batch.twice", "The item is named more than once."));
            else if (tagOnly.ContainsKey(item.Id) && !takesTagOnly)
                refusals.Add(OnLegalHold(item));
            else
                items.Add(item);
        }
        return (items, refusals, tagOnly);
    }

    /// <summary>The refusal, in a batch, of an item the caller is told of by its tag alone.</summary>
    public static EvidenceBatchRefusal OnLegalHold(EvidenceItem item) => new(item.TagNumber, LegalHoldCode, LegalHoldMessage);

    /// <summary>The item's whole chain, in sequence (for a correction's replay, or the chain read).</summary>
    public static Task<List<EvidenceCustodyEvent>> ChainAsync(IApplicationDbContext db, Guid agencyId, Guid itemId, CancellationToken cancellationToken)
        => db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && e.EvidenceItemId == itemId)
            .OrderBy(e => e.Sequence)
            .ToListAsync(cancellationToken);

    /// <summary>One event of the item's chain, or a refusal naming none.</summary>
    public static async Task<EvidenceCustodyEvent> EventAsync(IApplicationDbContext db, EvidenceItem item, Guid eventId, CancellationToken cancellationToken)
        => await db.EvidenceCustodyEvents.AsNoTracking()
               .FirstOrDefaultAsync(e => e.AgencyId == item.AgencyId && e.EvidenceItemId == item.Id && e.Id == eventId, cancellationToken)
           ?? throw new DomainException("evidence.event.unknown", "That event is not in this item's chain.");

    /// <summary>
    /// The person recording an act: the signed-in user with the name their account has now (kept in the event, owner, 9 December
    /// 2026). Accounts carry no badge or staff number yet, so none is recorded.
    /// </summary>
    public static async Task<EvidencePerson> ActorAsync(ITenantProvider tenant, IUserLookupService users, CancellationToken cancellationToken)
    {
        var userId = tenant.GetUserId();
        if (userId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to record a custody act.");
        var name = (await users.GetDisplayNameAsync(userId, cancellationToken))?.Trim();
        return new EvidencePerson(userId, Shorten(string.IsNullOrEmpty(name) ? userId.ToString() : name), null);
    }

    /// <summary>A name kept in an event: at most the column's length.</summary>
    internal static string Shorten(string name) =>
        name.Length <= EvidenceCustodyEvent.NameMaxLength ? name : name[..EvidenceCustodyEvent.NameMaxLength];

    /// <summary>
    /// The agency's storage location, with its path and its facts as they are now, tracked so the act can write its concurrency
    /// token; or a refusal when the agency has no such location.
    /// </summary>
    public static async Task<(EvidenceStorageLocation Location, EvidencePlace Place)> PlaceAsync(
        IApplicationDbContext db, Guid agencyId, Guid locationId, CancellationToken cancellationToken)
    {
        var location = await db.EvidenceStorageLocations.FirstOrDefaultAsync(l => l.Id == locationId && l.AgencyId == agencyId, cancellationToken)
            ?? throw new DomainException("evidence.location.unknown", "Choose the location from the agency's storage locations.");
        var above = location.AncestorsAndSelf().Where(id => id != location.Id).ToList();
        var ancestors = above.Count == 0
            ? []
            : await db.EvidenceStorageLocations.AsNoTracking()
                .Where(l => l.AgencyId == agencyId && above.Contains(l.Id))
                .ToListAsync(cancellationToken);
        return (location, EvidencePlace.Of(location, ancestors));
    }

    /// <summary>
    /// <paramref name="code"/> as an active value of the agency's picklist <paramref name="picklistType"/>, or a refusal: a client
    /// is not behind a picker, so the server checks what the screen's list limits.
    /// </summary>
    public static async Task<string> PicklistCodeAsync(IApplicationDbContext db, Guid agencyId, string picklistType, string? code,
        string errorCode, string message, CancellationToken cancellationToken)
    {
        var trimmed = code?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException(errorCode, message);
        var found = await db.PicklistItems.AsNoTracking()
            .AnyAsync(p => p.AgencyId == agencyId && p.PicklistType == picklistType && p.Value == trimmed && p.IsActive, cancellationToken);
        return found ? trimmed : throw new DomainException(errorCode, message);
    }

    /// <summary>
    /// An outside party as a value of the agency's <c>EvidenceExternalParty</c> picklist and its person as typed, or a refusal. An
    /// act taking an item to a party needs an active value; a correction naming where it really went may name one switched off since.
    /// </summary>
    public static async Task<EvidenceOutsideParty> PartyAsync(IApplicationDbContext db, Guid agencyId, EvidenceOutsidePartyInput input, bool active,
        CancellationToken cancellationToken)
    {
        var code = input.PartyCode?.Trim();
        var known = !string.IsNullOrEmpty(code) && await db.PicklistItems.AsNoTracking().AnyAsync(p => p.AgencyId == agencyId
            && p.PicklistType == PicklistTypes.EvidenceExternalParty && p.Value == code && (p.IsActive || !active), cancellationToken);
        return known
            ? EvidenceOutsideParty.Checked(new EvidenceOutsideParty(code!, input.PersonName, input.PersonNumber))
            : throw new DomainException("evidence.party", "Choose the outside party from the agency's list.");
    }

    /// <summary>
    /// The agency's date of an instant, in its own time zone: a due date is compared with the day the item went out there.
    /// </summary>
    public static DateOnly AgencyDate(IAgencyTimeZoneProvider timeZones, Guid agencyId, DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), timeZones.GetTimeZone(agencyId)));

    /// <summary>A due date is not before the day the act happened, on the agency's calendar.</summary>
    public static DateOnly CheckedDue(IAgencyTimeZoneProvider timeZones, Guid agencyId, DateOnly? dueOn, DateTime occurredUtc)
    {
        if (dueOn is not { } due)
            throw new DomainException("evidence.due", "Give the date it is due back.");
        return due < AgencyDate(timeZones, agencyId, occurredUtc)
            ? throw new DomainException("evidence.due", "The due date cannot be before the day it went out.")
            : due;
    }

    /// <summary>An entered occurred time as a UTC instant, to the millisecond the event keeps; null for now.</summary>
    public static DateTime? OccurredUtc(DateTime? occurred) => occurred is { } value
        ? value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        }
        : null;

    /// <summary>
    /// The locations items were put into by the acts just recorded (an item now in a location it was not in before), whose
    /// concurrency tokens the save writes: a move or deactivation of a location read before it then conflicts instead of leaving an
    /// item in a moved or inactive place (1.11 PR 3a-1).
    /// </summary>
    public static async Task TouchLocationsAsync(IApplicationDbContext db, Guid agencyId, IEnumerable<(EvidenceItem Item, Guid? LocationBefore)> acted,
        CancellationToken cancellationToken)
    {
        var into = acted.Where(a => a.Item.LocationId is { } now && now != a.LocationBefore)
            .Select(a => a.Item.LocationId!.Value)
            .Distinct()
            .ToList();
        if (into.Count == 0)
            return;
        var locations = await db.EvidenceStorageLocations.Where(l => l.AgencyId == agencyId && into.Contains(l.Id)).ToListAsync(cancellationToken);
        foreach (var location in locations)
        {
            // A correction's replay can put an item back where an earlier act left it: never into a location no longer in use.
            if (!location.IsActive)
                throw new DomainException("evidence.location.inactive", "That would leave the item in a location no longer in use.");
            db.TouchConcurrencyToken(location);
        }
    }

    /// <summary>The version the caller started from is the item's, or the 409 a stale save gets.</summary>
    public static void EnsureVersion(EvidenceItem item, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != item.Version)
            throw new RecordVersionConflictException("evidence item");
    }
}
