using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>What checking one custody event against its change row found (roadmap 1.11, D21).</summary>
public enum CustodyDigestCheck
{
    /// <summary>The event, and for <see cref="EvidenceCustodyKind.Submitted"/> what the item is, are as the row's digest says.</summary>
    Matches,

    /// <summary>
    /// They are not: a column of the event (or of what <see cref="EvidenceCustodyKind.Submitted"/> covers of the item) changed,
    /// or the row is another event's, or it carries no digest. The chain-of-custody print names the event as failed.
    /// </summary>
    Differs,

    /// <summary>
    /// The key the row names cannot be read here: its Data Protection key is lost. "Could not be checked", never "verified" and never "failed".
    /// </summary>
    CouldNotBeChecked,

    /// <summary>
    /// No key of this installation has the id the row names, or its format version is one this build does not know (an older image after a
    /// rollback). Anybody can write such a value, so it is "could not be checked" only in a row the audit trail vouches for, and a failure in
    /// any other.
    /// </summary>
    KeyOrFormUnknown,
}

/// <summary>A change row's custody digest: the HMAC, the custody key it was made with and the canonical form's version.</summary>
public sealed record CustodyDigestStamp(string Digest, Guid KeyId, int Version);

/// <summary>
/// The keyed digest of an evidence custody event (roadmap 1.11, D21; "What the digest covers" in
/// <c>Documents/specs/1.11-evidence-custody.md</c>): the HMAC-SHA256, under the custody key (<see cref="AuditCustodyKeyRing"/>), of
/// the event's canonical form. <c>AppDbContext</c> puts it in the event's change row in the save that inserts the event, with the
/// key's id and the format version, so the MAC'd audit trail vouches for the custody table; <see cref="CheckAsync"/> recomputes it
/// from the rows as they are now, for the chain-of-custody print (<see cref="EvidenceChainVerifier"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>What it covers.</b> Every column of the event row, its ids and sequence included; free text too (reasons, names as recorded),
/// which the digest reveals nothing of. The <see cref="EvidenceCustodyKind.Submitted"/> event's form also covers what the item is and
/// never changes: its jurisdiction, agency and owning unit, tag, property item, report (owner type, owner id, report item number)
/// and intake copy, read from the item; and the check refuses an event whose tenant is not its item's.
/// What a reclassification may change (reason, category, class, seizure basis, pawnshop flag) is kept on the events themselves (the
/// values at intake on <c>Submitted</c>, old and new on each <c>ReclassifyConfirmed</c>), so the item's columns are checked against
/// the chain by its replay (<c>EvidenceChainReplay.Replay(chain).State</c> against <c>EvidenceItem.State</c>), not by the digest.
/// </para>
/// <para>
/// <b>Versions.</b> The form is written with <see cref="AuditCanonical.Writer"/>: each value with its name, type and length, times
/// to the millisecond, an amount or weight at its column's scale, so a row read back from PostgreSQL or SQLite gives the bytes it
/// was digested from. A column added later to the event table (or to what <c>Submitted</c> covers) is a new version, with its own
/// label, and events digested before it are checked under theirs, the new column then being empty: never edit what a version writes.
/// </para>
/// </remarks>
public static class CustodyDigest
{
    /// <summary>The format version new digests are made with.</summary>
    public const int CurrentVersion = 4;

    /// <summary>The change row payload's properties (none is typed text, so the payload scrubber leaves them as they are).</summary>
    public const string DigestProperty = "CustodyDigest";
    public const string KeyIdProperty = "CustodyDigestKeyId";
    public const string VersionProperty = "CustodyDigestVersion";

    /// <summary>The payload property naming the event a change row is about (<c>EvidenceCustodyEventRecordedDomainEvent</c>).</summary>
    private const string EventIdProperty = nameof(EvidenceCustodyEventRecordedDomainEvent.CustodyEventId);
    private const string SequenceProperty = nameof(EvidenceCustodyEventRecordedDomainEvent.Sequence);
    private const string KindProperty = nameof(EvidenceCustodyEventRecordedDomainEvent.Kind);

    /// <summary>The digest of <paramref name="custodyEvent"/> under <paramref name="key"/>, in the current version.</summary>
    /// <param name="item">The event's item: what a <see cref="EvidenceCustodyKind.Submitted"/> event covers of it.</param>
    public static CustodyDigestStamp Stamp(AuditIntegrityKey key, EvidenceCustodyEvent custodyEvent, EvidenceItem item)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Purpose != AuditKeyPurposes.Custody)
            throw new InvalidOperationException($"A custody digest is made with a {AuditKeyPurposes.Custody} key, not with a key of purpose {key.Purpose}.");
        return new CustodyDigestStamp(key.Mac(Canonical(custodyEvent, item, CurrentVersion)), key.Id, CurrentVersion);
    }

    /// <summary><paramref name="payload"/>, a change row's JSON object, with <paramref name="stamp"/> added.</summary>
    public static string WithStamp(string payload, CustodyDigestStamp stamp)
    {
        if (JsonNode.Parse(payload) is not JsonObject properties)
            throw new InvalidOperationException("A custody event's change row payload is a JSON object.");
        properties[DigestProperty] = stamp.Digest;
        properties[KeyIdProperty] = stamp.KeyId;
        properties[VersionProperty] = stamp.Version;
        return properties.ToJsonString();
    }

    /// <summary>The stamp a change row's payload carries, or null when it carries none (or not as written).</summary>
    public static CustodyDigestStamp? Read(string? payload)
    {
        using var json = Parse(payload);
        if (json is null)
            return null;
        var root = json.RootElement;
        return root.TryGetProperty(DigestProperty, out var digest) && digest.ValueKind == JsonValueKind.String
            && root.TryGetProperty(KeyIdProperty, out var key) && key.ValueKind == JsonValueKind.String && key.TryGetGuid(out var keyId)
            && root.TryGetProperty(VersionProperty, out var version) && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out var number)
                ? new CustodyDigestStamp(digest.GetString()!, keyId, number)
                : null;
    }

    /// <summary>
    /// Recomputes <paramref name="custodyEvent"/>'s digest as the rows are now and compares it with the one its change row carries.
    /// A row that is not this event's, or carries no digest, <see cref="CustodyDigestCheck.Differs"/>; a key this host cannot
    /// read, <see cref="CustodyDigestCheck.CouldNotBeChecked"/>, and one it does not have, or a version this build does not know,
    /// <see cref="CustodyDigestCheck.KeyOrFormUnknown"/>. Whether the row itself
    /// is as written, and whether every change row of the item has its event, <see cref="EvidenceChainVerifier"/> says.
    /// </summary>
    public static async Task<CustodyDigestCheck> CheckAsync(
        AuditCustodyKeyRing keys, EvidenceCustodyEvent custodyEvent, EvidenceItem item, AuditLogReadModel changeRow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(custodyEvent);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(changeRow);
        if (custodyEvent.EvidenceItemId != item.Id)
            throw new ArgumentException("The item passed is not the event's.", nameof(item));

        // The row must be this event's, and the event of this item's tenant: an item moved to another agency (its row's agency
        // changed past the context) fails every event, not only the submission that covers it.
        if (changeRow.AggregateId != item.Id || EventIdOf(changeRow.Payload) != custodyEvent.Id
            || custodyEvent.JurisdictionId != item.JurisdictionId || custodyEvent.AgencyId != item.AgencyId
            || Read(changeRow.Payload) is not { } stamp || stamp.Version < 1
            || (stamp.Version < 2 && (custodyEvent.ReviewOn is not null || custodyEvent.DestructionMethodCode is not null))
            || (stamp.Version < 3 && custodyEvent.Attestations is not null)
            || (stamp.Version < 4 && (custodyEvent.RecipientName is not null || custodyEvent.ReceivedByName is not null || custodyEvent.IdentificationSeen is not null)))
            return CustodyDigestCheck.Differs;
        if (stamp.Version > CurrentVersion)
            return CustodyDigestCheck.KeyOrFormUnknown;

        var (state, key) = await keys.FindAsync(stamp.KeyId, cancellationToken);
        // A key id this process has not seen may be one another process made within the last minute: looked for again at
        // once, so a print never says "could not be checked" of an event whose key is there to be read.
        if (state == AuditKeyState.Unknown)
            (state, key) = await keys.FindAsync(stamp.KeyId, refreshNow: true, cancellationToken);
        if (state != AuditKeyState.Available)
            return state == AuditKeyState.Unknown ? CustodyDigestCheck.KeyOrFormUnknown : CustodyDigestCheck.CouldNotBeChecked;
        return key!.Verifies(Canonical(custodyEvent, item, stamp.Version), stamp.Digest)
            ? CustodyDigestCheck.Matches
            : CustodyDigestCheck.Differs;
    }

    /// <summary>The canonical form of <paramref name="custodyEvent"/> in <paramref name="version"/>.</summary>
    internal static byte[] Canonical(EvidenceCustodyEvent custodyEvent, EvidenceItem item, int version)
    {
        ArgumentNullException.ThrowIfNull(custodyEvent);
        ArgumentNullException.ThrowIfNull(item);
        return version switch
        {
            1 => Version1(custodyEvent, item),
            2 => Version2(custodyEvent, item),
            3 => Version3(custodyEvent, item),
            4 => Version4(custodyEvent, item),
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, "No custody digest format of this version."),
        };
    }

    /// <summary>
    /// Version 1 (1.11 PR 3a-2): every column of the event as PR 3a-1 created the table, then, for <c>Submitted</c>, what the item
    /// is: its tenant and owning unit, tag, property item, report and intake copy, which the save guard holds fixed
    /// (<c>EvidenceAppendOnlyGuard.FixedItemProperties</c>). Frozen, as each later one is, and so is what they write below: the field names are
    /// written out rather than taken from the properties, so a renamed property changes no byte, and a column added later is a new
    /// version's own. <c>CustodyDigestTests</c> pins the bytes of each with a known answer.
    /// </summary>
    private static byte[] Version1(EvidenceCustodyEvent e, EvidenceItem item)
    {
        var w = new AuditCanonical.Writer(AuditCanonical.CustodyEventLabel);
        WriteFirstColumns(w, e);
        WriteItem(w, e, item);
        return w.ToArray();
    }

    /// <summary>Version 2 (1.11 PR 5a-2): with the review day and the method of destruction, which a disposition carried out records.</summary>
    private static byte[] Version2(EvidenceCustodyEvent e, EvidenceItem item)
    {
        var w = new AuditCanonical.Writer(AuditCanonical.CustodyEventLabelV2);
        WriteFirstColumns(w, e);
        w.Date("ReviewOn", e.ReviewOn).Text("DestructionMethodCode", e.DestructionMethodCode);
        WriteItem(w, e, item);
        return w.ToArray();
    }

    /// <summary>Version 3 (1.11 PR 5b-1): with what whoever carried a disposition out attested, where a state's law asks it.</summary>
    private static byte[] Version3(EvidenceCustodyEvent e, EvidenceItem item)
    {
        var w = new AuditCanonical.Writer(AuditCanonical.CustodyEventLabelV3);
        WriteFirstColumns(w, e);
        w.Date("ReviewOn", e.ReviewOn).Text("DestructionMethodCode", e.DestructionMethodCode).Text("Attestations", e.Attestations);
        WriteItem(w, e, item);
        return w.ToArray();
    }

    /// <summary>Version 4 (1.11 PR 5b-2): with whom an item was given back to, who took it and the kind of identification they showed.</summary>
    private static byte[] Version4(EvidenceCustodyEvent e, EvidenceItem item)
    {
        var w = new AuditCanonical.Writer(AuditCanonical.CustodyEventLabelV4);
        WriteFirstColumns(w, e);
        w.Date("ReviewOn", e.ReviewOn).Text("DestructionMethodCode", e.DestructionMethodCode).Text("Attestations", e.Attestations)
            .Text("RecipientName", e.RecipientName).Text("ReceivedByName", e.ReceivedByName).Text("IdentificationSeen", e.IdentificationSeen?.ToString());
        WriteItem(w, e, item);
        return w.ToArray();
    }

    /// <summary>The columns the event table was made with.</summary>
    private static void WriteFirstColumns(AuditCanonical.Writer w, EvidenceCustodyEvent e) =>
        w.Id("Id", e.Id)
            .Id("JurisdictionId", e.JurisdictionId)
            .Id("AgencyId", e.AgencyId)
            .Id("EvidenceItemId", e.EvidenceItemId)
            .Number("Sequence", e.Sequence)
            .Text("Kind", e.Kind.ToString())
            .Time("OccurredAtUtc", e.OccurredAtUtc)
            .Time("RecordedAtUtc", e.RecordedAtUtc)
            .Flag("IsLateEntry", e.IsLateEntry)
            .Id("RecordedByUserId", e.RecordedByUserId)
            .Text("RecordedByName", e.RecordedByName)
            .Text("RecordedByNumber", e.RecordedByNumber)
            .Id("FromLocationId", e.FromLocationId)
            .Text("FromLocationPath", e.FromLocationPath)
            .Id("FromUserId", e.FromUserId)
            .Text("FromUserName", e.FromUserName)
            .Text("FromUserNumber", e.FromUserNumber)
            .Text("FromPartyCode", e.FromPartyCode)
            .Text("FromPartyPersonName", e.FromPartyPersonName)
            .Text("FromPartyPersonNumber", e.FromPartyPersonNumber)
            .Id("ToLocationId", e.ToLocationId)
            .Text("ToLocationPath", e.ToLocationPath)
            .Id("ToUserId", e.ToUserId)
            .Text("ToUserName", e.ToUserName)
            .Text("ToUserNumber", e.ToUserNumber)
            .Text("ToPartyCode", e.ToPartyCode)
            .Text("ToPartyPersonName", e.ToPartyPersonName)
            .Text("ToPartyPersonNumber", e.ToPartyPersonNumber)
            .Text("PurposeCode", e.PurposeCode)
            .Date("DueOn", e.DueOn)
            .Text("ExternalReference", e.ExternalReference)
            .Flag("SealIntact", e.SealIntact)
            .Number("OldQuantity", e.OldQuantity)
            .Number("NewQuantity", e.NewQuantity)
            .Text("OldPackagingCode", e.OldPackagingCode)
            .Text("NewPackagingCode", e.NewPackagingCode)
            .Text("OldSealNumber", e.OldSealNumber)
            .Text("NewSealNumber", e.NewSealNumber)
            .Amount("OldCurrencyAmount", e.OldCurrencyAmount, CurrencyScale)
            .Amount("NewCurrencyAmount", e.NewCurrencyAmount, CurrencyScale)
            .Amount("OldGrossWeight", e.OldGrossWeight, WeightScale)
            .Amount("NewGrossWeight", e.NewGrossWeight, WeightScale)
            .Text("OldWeightUnit", e.OldWeightUnit)
            .Text("NewWeightUnit", e.NewWeightUnit)
            .Text("OldCustodyReason", e.OldCustodyReason?.ToString())
            .Text("NewCustodyReason", e.NewCustodyReason?.ToString())
            .Text("OldCategoryCode", e.OldCategoryCode)
            .Text("NewCategoryCode", e.NewCategoryCode)
            .Text("OldRetentionClass", e.OldRetentionClass)
            .Text("NewRetentionClass", e.NewRetentionClass)
            .Text("OldSeizureBasis", e.OldSeizureBasis?.ToString())
            .Text("NewSeizureBasis", e.NewSeizureBasis?.ToString())
            .Flag("OldIsFromPawnshop", e.OldIsFromPawnshop)
            .Flag("NewIsFromPawnshop", e.NewIsFromPawnshop)
            .Id("WitnessUserId", e.WitnessUserId)
            .Text("WitnessName", e.WitnessName)
            .Text("WitnessNumber", e.WitnessNumber)
            .Id("RefersToEventId", e.RefersToEventId)
            .Id("CorrectsEventId", e.CorrectsEventId)
            .Text("Reason", e.Reason)
            .Id("DispositionRequestId", e.DispositionRequestId);

    /// <summary>What the item is, for the event that took it in.</summary>
    private static void WriteItem(AuditCanonical.Writer w, EvidenceCustodyEvent e, EvidenceItem item)
    {
        var coversItem = e.Kind == EvidenceCustodyKind.Submitted;
        w.Flag("CoversItem", coversItem);
        if (coversItem)
        {
            var copy = item.IntakeCopy;
            w.Id("Item.JurisdictionId", item.JurisdictionId)
                .Id("Item.AgencyId", item.AgencyId)
                .Id("Item.OwningUnitId", item.OwningUnitId)
                .Text("TagNumber", item.TagNumber)
                .Id("PropertyItemId", item.PropertyItemId)
                .Text("OwnerType", item.OwnerType)
                .Id("OwnerId", item.OwnerId)
                .Number("ReportItemNumber", item.ReportItemNumber)
                .Text("IntakeCopy.PropertyDescriptionCode", copy.PropertyDescriptionCode)
                .Flag("IntakeCopy.IsIdentifiable", copy.IsIdentifiable)
                .Text("IntakeCopy.ArticleTypeCode", copy.ArticleTypeCode)
                .Text("IntakeCopy.Make", copy.Make)
                .Text("IntakeCopy.Model", copy.Model)
                .Text("IntakeCopy.SerialNumberState", copy.SerialNumberState)
                .Text("IntakeCopy.SerialNumber", copy.SerialNumber)
                .Text("IntakeCopy.SerialNumberAsMarked", copy.SerialNumberAsMarked)
                .Text("IntakeCopy.OwnerAppliedNumber", copy.OwnerAppliedNumber)
                .Text("IntakeCopy.OwnerAppliedNumberAsMarked", copy.OwnerAppliedNumberAsMarked)
                .Text("IntakeCopy.Color", copy.Color)
                .Text("IntakeCopy.Size", copy.Size)
                .Text("IntakeCopy.Description", copy.Description)
                .Text("IntakeCopy.GunTypeCode", copy.GunTypeCode)
                .Text("IntakeCopy.GunMakeCode", copy.GunMakeCode)
                .Text("IntakeCopy.Caliber", copy.Caliber)
                .Amount("IntakeCopy.BarrelLength", copy.BarrelLength, IntakeCopyBarrelLengthScale)
                .Number("IntakeCopy.SourceRecordNumber", copy.SourceRecordNumber)
                .Time("IntakeCopy.CopiedAtUtc", copy.CopiedAtUtc)
                .Id("IntakeCopy.CopiedByUserId", copy.CopiedByUserId)
                .Flag("IntakeCopy.TakenFromVehicle", copy.TakenFromVehicle);
        }
    }

    // The scales each decimal is written at: its column's when version 1 was made, written out so that a later change of a
    // column's scale changes no byte of an event already digested (CustodyDigestTests checks them against the model).
    internal const int CurrencyScale = 2;
    internal const int WeightScale = 3;
    internal const int IntakeCopyBarrelLengthScale = 1;

    /// <summary>The event a change row's payload names, or null when it names none: altered, or emptied by the application (<see cref="AuditTombstoner"/>).</summary>
    internal static Guid? EventIdOf(string? payload)
    {
        using var json = Parse(payload);
        return json is not null && json.RootElement.TryGetProperty(EventIdProperty, out var id)
            && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var eventId)
                ? eventId
                : null;
    }

    /// <summary>The place in the chain and the kind of act a change row's payload says its event has.</summary>
    internal static (int? Sequence, string? Kind) PlaceOf(string? payload)
    {
        using var json = Parse(payload);
        return json is null ? (null, null) : (
            json.RootElement.TryGetProperty(SequenceProperty, out var sequence) && sequence.ValueKind == JsonValueKind.Number && sequence.TryGetInt32(out var number)
                ? number : null,
            json.RootElement.TryGetProperty(KindProperty, out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() : null);
    }

    /// <summary>The payload as a JSON object, or null when it is none.</summary>
    private static JsonDocument? Parse(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
            return null;
        try
        {
            var json = JsonDocument.Parse(payload);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
                return json;
            json.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
