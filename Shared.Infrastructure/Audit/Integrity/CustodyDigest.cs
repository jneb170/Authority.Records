using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Records.Application.ReadModels;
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
    /// The key the row names cannot be read here (its Data Protection key lost, or no key of this installation has its id), or
    /// the row's format version is one this build does not know (an older image after a rollback): "could not be checked",
    /// never "verified" and never "failed".
    /// </summary>
    CouldNotBeChecked,
}

/// <summary>A change row's custody digest: the HMAC, the custody key it was made with and the canonical form's version.</summary>
public sealed record CustodyDigestStamp(string Digest, Guid KeyId, int Version);

/// <summary>
/// The keyed digest of an evidence custody event (roadmap 1.11, D21; "What the digest covers" in
/// <c>Documents/specs/1.11-evidence-custody.md</c>): the HMAC-SHA256, under the custody key (<see cref="AuditCustodyKeyRing"/>), of
/// the event's canonical form. <c>AppDbContext</c> puts it in the event's change row in the save that inserts the event, with the
/// key's id and the format version, so the MAC'd audit trail vouches for the custody table; <see cref="CheckAsync"/> recomputes it
/// from the rows as they are now, for the chain-of-custody print (PR 7b).
/// </summary>
/// <remarks>
/// <para>
/// <b>What it covers.</b> Every column of the event row, its ids and sequence included; free text too (reasons, names as recorded),
/// which the digest reveals nothing of. The <see cref="EvidenceCustodyKind.Submitted"/> event's form also covers what the item is and
/// never changes: its tag, property item, report (owner type, owner id, report item number) and intake copy, read from the item.
/// What a reclassification may change (reason, category, class, seizure basis, pawnshop flag) is kept on the events themselves (the
/// values at intake on <c>Submitted</c>, old and new on each <c>ReclassifyConfirmed</c>), so the item's columns are checked against
/// the chain by its replay (<c>EvidenceChainReplay.Replay(chain).State</c> against <c>EvidenceItem.State</c>), not by the digest.
/// </para>
/// <para>
/// <b>Versions.</b> The form is written with <see cref="AuditCanonical.Writer"/>: each value with its name, type and length, times
/// to the millisecond, an amount or weight at its column's scale, so a row read back from PostgreSQL or SQLite gives the bytes it
/// was digested from. A column added later to the event table (or to what <c>Submitted</c> covers) is a new version, with its own
/// label, and events digested before it are checked under theirs: never edit <see cref="Version1"/>.
/// </para>
/// </remarks>
public static class CustodyDigest
{
    /// <summary>The format version new digests are made with.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The change row payload's properties (none is typed text, so the payload scrubber leaves them as they are).</summary>
    public const string DigestProperty = "CustodyDigest";
    public const string KeyIdProperty = "CustodyDigestKeyId";
    public const string VersionProperty = "CustodyDigestVersion";

    /// <summary>The payload property naming the event a change row is about (<c>EvidenceCustodyEventRecordedDomainEvent</c>).</summary>
    private const string EventIdProperty = "CustodyEventId";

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
    /// read, or a version this build does not know, <see cref="CustodyDigestCheck.CouldNotBeChecked"/>. Whether the row itself
    /// is as written is 1.4's verifier's to say (its MAC), and whether every change row of the item has its event, the print's.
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

        if (changeRow.AggregateId != item.Id || EventIdOf(changeRow.Payload) != custodyEvent.Id
            || Read(changeRow.Payload) is not { } stamp || stamp.Version < 1)
            return CustodyDigestCheck.Differs;
        if (stamp.Version > CurrentVersion)
            return CustodyDigestCheck.CouldNotBeChecked;

        var (state, key) = await keys.FindAsync(stamp.KeyId, cancellationToken);
        // A key id this process has not seen may be one another process made within the last minute: looked for again at
        // once, so a print never says "could not be checked" of an event whose key is there to be read.
        if (state == AuditKeyState.Unknown)
            (state, key) = await keys.FindAsync(stamp.KeyId, refreshNow: true, cancellationToken);
        if (state != AuditKeyState.Available)
            return CustodyDigestCheck.CouldNotBeChecked;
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
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, "No custody digest format of this version."),
        };
    }

    /// <summary>
    /// Version 1 (1.11 PR 3a-2): every column of the event as PR 3a-1 created the table, then, for <c>Submitted</c>, what the item
    /// is. Frozen: a column added later is version 2.
    /// </summary>
    private static byte[] Version1(EvidenceCustodyEvent e, EvidenceItem item)
    {
        var w = new AuditCanonical.Writer(AuditCanonical.CustodyEventLabel)
            .Id(nameof(e.Id), e.Id)
            .Id(nameof(e.JurisdictionId), e.JurisdictionId)
            .Id(nameof(e.AgencyId), e.AgencyId)
            .Id(nameof(e.EvidenceItemId), e.EvidenceItemId)
            .Number(nameof(e.Sequence), e.Sequence)
            .Text(nameof(e.Kind), e.Kind.ToString())
            .Time(nameof(e.OccurredAtUtc), e.OccurredAtUtc)
            .Time(nameof(e.RecordedAtUtc), e.RecordedAtUtc)
            .Flag(nameof(e.IsLateEntry), e.IsLateEntry)
            .Id(nameof(e.RecordedByUserId), e.RecordedByUserId)
            .Text(nameof(e.RecordedByName), e.RecordedByName)
            .Text(nameof(e.RecordedByNumber), e.RecordedByNumber)
            .Id(nameof(e.FromLocationId), e.FromLocationId)
            .Text(nameof(e.FromLocationPath), e.FromLocationPath)
            .Id(nameof(e.FromUserId), e.FromUserId)
            .Text(nameof(e.FromUserName), e.FromUserName)
            .Text(nameof(e.FromUserNumber), e.FromUserNumber)
            .Text(nameof(e.FromPartyCode), e.FromPartyCode)
            .Text(nameof(e.FromPartyPersonName), e.FromPartyPersonName)
            .Text(nameof(e.FromPartyPersonNumber), e.FromPartyPersonNumber)
            .Id(nameof(e.ToLocationId), e.ToLocationId)
            .Text(nameof(e.ToLocationPath), e.ToLocationPath)
            .Id(nameof(e.ToUserId), e.ToUserId)
            .Text(nameof(e.ToUserName), e.ToUserName)
            .Text(nameof(e.ToUserNumber), e.ToUserNumber)
            .Text(nameof(e.ToPartyCode), e.ToPartyCode)
            .Text(nameof(e.ToPartyPersonName), e.ToPartyPersonName)
            .Text(nameof(e.ToPartyPersonNumber), e.ToPartyPersonNumber)
            .Text(nameof(e.PurposeCode), e.PurposeCode)
            .Date(nameof(e.DueOn), e.DueOn)
            .Text(nameof(e.ExternalReference), e.ExternalReference)
            .Flag(nameof(e.SealIntact), e.SealIntact)
            .Number(nameof(e.OldQuantity), e.OldQuantity)
            .Number(nameof(e.NewQuantity), e.NewQuantity)
            .Text(nameof(e.OldPackagingCode), e.OldPackagingCode)
            .Text(nameof(e.NewPackagingCode), e.NewPackagingCode)
            .Text(nameof(e.OldSealNumber), e.OldSealNumber)
            .Text(nameof(e.NewSealNumber), e.NewSealNumber)
            .Amount(nameof(e.OldCurrencyAmount), e.OldCurrencyAmount, EvidencePackage.CurrencyScale)
            .Amount(nameof(e.NewCurrencyAmount), e.NewCurrencyAmount, EvidencePackage.CurrencyScale)
            .Amount(nameof(e.OldGrossWeight), e.OldGrossWeight, EvidencePackage.WeightScale)
            .Amount(nameof(e.NewGrossWeight), e.NewGrossWeight, EvidencePackage.WeightScale)
            .Text(nameof(e.OldWeightUnit), e.OldWeightUnit)
            .Text(nameof(e.NewWeightUnit), e.NewWeightUnit)
            .Text(nameof(e.OldCustodyReason), e.OldCustodyReason?.ToString())
            .Text(nameof(e.NewCustodyReason), e.NewCustodyReason?.ToString())
            .Text(nameof(e.OldCategoryCode), e.OldCategoryCode)
            .Text(nameof(e.NewCategoryCode), e.NewCategoryCode)
            .Text(nameof(e.OldRetentionClass), e.OldRetentionClass)
            .Text(nameof(e.NewRetentionClass), e.NewRetentionClass)
            .Text(nameof(e.OldSeizureBasis), e.OldSeizureBasis?.ToString())
            .Text(nameof(e.NewSeizureBasis), e.NewSeizureBasis?.ToString())
            .Flag(nameof(e.OldIsFromPawnshop), e.OldIsFromPawnshop)
            .Flag(nameof(e.NewIsFromPawnshop), e.NewIsFromPawnshop)
            .Id(nameof(e.WitnessUserId), e.WitnessUserId)
            .Text(nameof(e.WitnessName), e.WitnessName)
            .Text(nameof(e.WitnessNumber), e.WitnessNumber)
            .Id(nameof(e.RefersToEventId), e.RefersToEventId)
            .Id(nameof(e.CorrectsEventId), e.CorrectsEventId)
            .Text(nameof(e.Reason), e.Reason)
            .Id(nameof(e.DispositionRequestId), e.DispositionRequestId);

        var coversItem = e.Kind == EvidenceCustodyKind.Submitted;
        w.Flag("CoversItem", coversItem);
        if (coversItem)
        {
            var copy = item.IntakeCopy;
            w.Text(nameof(item.TagNumber), item.TagNumber)
                .Id(nameof(item.PropertyItemId), item.PropertyItemId)
                .Text(nameof(item.OwnerType), item.OwnerType)
                .Id(nameof(item.OwnerId), item.OwnerId)
                .Number(nameof(item.ReportItemNumber), item.ReportItemNumber)
                .Text("IntakeCopy." + nameof(copy.PropertyDescriptionCode), copy.PropertyDescriptionCode)
                .Flag("IntakeCopy." + nameof(copy.IsIdentifiable), copy.IsIdentifiable)
                .Text("IntakeCopy." + nameof(copy.ArticleTypeCode), copy.ArticleTypeCode)
                .Text("IntakeCopy." + nameof(copy.Make), copy.Make)
                .Text("IntakeCopy." + nameof(copy.Model), copy.Model)
                .Text("IntakeCopy." + nameof(copy.SerialNumberState), copy.SerialNumberState)
                .Text("IntakeCopy." + nameof(copy.SerialNumber), copy.SerialNumber)
                .Text("IntakeCopy." + nameof(copy.SerialNumberAsMarked), copy.SerialNumberAsMarked)
                .Text("IntakeCopy." + nameof(copy.OwnerAppliedNumber), copy.OwnerAppliedNumber)
                .Text("IntakeCopy." + nameof(copy.OwnerAppliedNumberAsMarked), copy.OwnerAppliedNumberAsMarked)
                .Text("IntakeCopy." + nameof(copy.Color), copy.Color)
                .Text("IntakeCopy." + nameof(copy.Size), copy.Size)
                .Text("IntakeCopy." + nameof(copy.Description), copy.Description)
                .Text("IntakeCopy." + nameof(copy.GunTypeCode), copy.GunTypeCode)
                .Text("IntakeCopy." + nameof(copy.GunMakeCode), copy.GunMakeCode)
                .Text("IntakeCopy." + nameof(copy.Caliber), copy.Caliber)
                .Amount("IntakeCopy." + nameof(copy.BarrelLength), copy.BarrelLength, IntakeCopyBarrelLengthScale)
                .Number("IntakeCopy." + nameof(copy.SourceRecordNumber), copy.SourceRecordNumber)
                .Time("IntakeCopy." + nameof(copy.CopiedAtUtc), copy.CopiedAtUtc)
                .Id("IntakeCopy." + nameof(copy.CopiedByUserId), copy.CopiedByUserId)
                .Flag("IntakeCopy." + nameof(copy.TakenFromVehicle), copy.TakenFromVehicle);
        }
        return w.ToArray();
    }

    /// <summary>The scale of the intake copy's barrel length column (<c>EvidenceItemConfiguration</c>: precision 4, scale 1).</summary>
    internal const int IntakeCopyBarrelLengthScale = 1;

    private static Guid? EventIdOf(string? payload)
    {
        using var json = Parse(payload);
        return json is not null && json.RootElement.TryGetProperty(EventIdProperty, out var id)
            && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var eventId)
                ? eventId
                : null;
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
