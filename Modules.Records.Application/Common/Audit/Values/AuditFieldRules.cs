using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Common.Audit.Values;

/// <summary>How one field's old and new values are written.</summary>
public enum AuditFieldForm
{
    /// <summary>Not a change of the record: a concurrency token, a lock, a stamp the entry itself makes, a value worked out from another.</summary>
    Left,

    /// <summary>As it is: a date, a number, a choice, yes or no.</summary>
    Kept,

    /// <summary>The id of another row: the new one alone would do (the owner, 31 December 2026), and the old one is kept beside it.</summary>
    Key,

    /// <summary>Text, with each SSN- or phone-shaped run in it replaced, and only the part that changed when it is long.</summary>
    Text,

    /// <summary>A person's or a thing's number: its token, the same for the same number wherever it is written.</summary>
    Number,

    /// <summary>Only that it changed: a secret, a file's bytes, what a court order can take away from a record that stays.</summary>
    Said,
}

/// <param name="Form">How it is written.</param>
/// <param name="Kind">Of a number, the kind its token is made under; <see cref="AuditIdentifier.None"/> for one recorded only as "provided".</param>
public readonly record struct AuditFieldRule(AuditFieldForm Form, AuditIdentifier Kind = AuditIdentifier.None);

/// <summary>
/// How the audit log writes each field of a row whose values it keeps (<see cref="AuditValueCatalog"/>). A field is judged by its type and its name, with
/// <see cref="Named"/> for those a name says too little of. The whole list is a committed baseline (<c>AuditValueCoverageTests</c>), so how a new field
/// is written is seen in review.
/// </summary>
public static partial class AuditFieldRules
{
    private static readonly AuditFieldRule Said = new(AuditFieldForm.Said);

    private static AuditFieldRule Number(AuditIdentifier kind) => new(AuditFieldForm.Number, kind);

    private static readonly string[] RestrainedAddress = [Permissions.ProtectionOrderConfidential, Permissions.RestrictedJuvenile];

    /// <summary>The fields decided one by one, before the rules by name.</summary>
    private static readonly Dictionary<(Type Owner, string Field), AuditFieldRule> Named = new()
    {
        // An order to seal or expunge can clear these of a name that stays (CourtOrders.NameFields), and the name's earlier entries stay with it.
        // Its FBI and local numbers are tokens; these two would be readable text.
        [(typeof(Name), nameof(Name.ModusOperandi))] = Said,
        [(typeof(Name), nameof(Name.FingerprintClassification))] = Said,
        // No entry puts a pseudonym beside the name it stands for.
        [(typeof(VictimPseudonym), nameof(VictimPseudonym.Pseudonym))] = Said,
        [(typeof(VictimPseudonym), nameof(VictimPseudonym.NameId))] = Said,
        // Where a protected person lives and works, which only protection-order.confidential opens on the order itself.
        [(typeof(ProtectionOrderPlace), nameof(ProtectionOrderPlace.Description))] = Said,
        // Several values in one: the names' own changes are kept field by field when it is accepted.
        [(typeof(NameProposedUpdate), nameof(NameProposedUpdate.Values))] = Said,
        // Why two names were thought the same can rest on a report closed to the reader (1.20; 3.3 D18): the merge's own page says it.
        [(typeof(NameMerge), nameof(NameMerge.EvidenceCodes))] = Said,
        [(typeof(PreparedPublicOutput), nameof(PreparedPublicOutput.ContentJson))] = Said,
        // Where the requester is reached: on the request and its letter alone.
        [(typeof(ReleaseRequest), nameof(ReleaseRequest.RequesterContact))] = Said,
        [(typeof(ReleaseLetter), nameof(ReleaseLetter.Address))] = Said,
        // What was typed about contacts to be disposed of may say what one of them held: the proposal shows it to who may open every one of them.
        [(typeof(FieldContactDisposal), nameof(FieldContactDisposal.Reason))] = Said,
        // What was typed on a request to dispose of evidence, which the request shows only to who may see whom it goes back to and every item (1.11). Whom
        // is a key like any other: the entry is withheld where that person's record is closed to the reader.
        [(typeof(EvidenceDispositionTermsVersion), nameof(EvidenceDispositionTermsVersion.RecipientNameId))] = new(AuditFieldForm.Key),
        [(typeof(EvidenceDispositionRequest), nameof(EvidenceDispositionRequest.CancelReason))] = Said,
        [(typeof(EvidenceDispositionDecision), nameof(EvidenceDispositionDecision.Note))] = Said,

        // The ID the state issued to an operator is in no row of the audit log (1G.1, D7).
        [(typeof(LookupOperator), nameof(LookupOperator.StateUserId))] = Said,

        [(typeof(NameIdentifier), nameof(NameIdentifier.Value))] = Number(AuditIdentifier.MiscellaneousNumber),
        [(typeof(NameEmail), nameof(NameEmail.Address))] = Number(AuditIdentifier.Email),
        [(typeof(VehiclePlate), nameof(VehiclePlate.Number))] = Number(AuditIdentifier.PlateNumber),
        [(typeof(WarrantStateFileEntry), nameof(WarrantStateFileEntry.Number))] = Number(AuditIdentifier.MiscellaneousNumber),
        // An evidence tag is the agency's label on a package.
        [(typeof(EvidenceItem), nameof(EvidenceItem.TagNumber))] = new(AuditFieldForm.Text),
        // A photograph's time is a fact of it, unlike the time a copy of a person was taken.
        [(typeof(Mugshot), nameof(Mugshot.CapturedAtUtc))] = new(AuditFieldForm.Kept),
    };

    /// <summary>Kinds of row of which only that a field changed is written. A disposition's terms and sign-offs are never edited: the request keeps each version.</summary>
    private static readonly HashSet<Type> OnlySaid =
        [typeof(ProtectionOrderProtectedContact), typeof(EvidenceDispositionTermsVersion), typeof(EvidenceDispositionSignOff)];

    /// <summary>
    /// The fields that a reader who may open the record is not always shown on it, and the permissions that show them there whatever the record says. Their
    /// values are kept and shown to a holder; anybody else is told only that the field changed. <see cref="Every"/> stands for every field of a part.
    /// </summary>
    private static readonly Dictionary<(string Entity, string Field), string[]> Closed = new()
    {
        // A protected person's address (1.16, D11), and a juvenile's (1.3).
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedStreet))] = RestrainedAddress,
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedCity))] = RestrainedAddress,
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedState))] = RestrainedAddress,
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedZip))] = RestrainedAddress,
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedCounty))] = RestrainedAddress,
        [(nameof(ProtectionOrder), nameof(ProtectionOrder.RestrainedCountyCode))] = RestrainedAddress,
        [(nameof(ProtectionOrderServiceEntry), nameof(ProtectionOrderServiceEntry.Place))] = [Permissions.ProtectionOrderConfidential],
        [(nameof(Warrant), nameof(Warrant.SealedReason))] = [Permissions.WarrantConfidential],
        // What a reviewer or Records wrote to a report's author is for them and for who decides.
        [(nameof(IncidentReview), nameof(IncidentReview.Comments))] = [Permissions.IncidentApprove],
        [(nameof(SupplementReview), nameof(SupplementReview.Comments))] = [Permissions.IncidentApprove],
        [(nameof(ArrestReview), nameof(ArrestReview.Comments))] = [Permissions.ArrestApprove],
        [(nameof(IncidentReopenRequest), nameof(IncidentReopenRequest.DeclineReason))] = [Permissions.IncidentReopen],
        [(nameof(IncidentRecordsCheck), nameof(IncidentRecordsCheck.Note))] = [Permissions.IncidentRecordsCheck],
        // A copy of the vehicle index on another record goes with that index's permission, and one of the name index with that one's.
        [(nameof(ReportVehicleSnapshot), Every)] = [Permissions.VehicleRead],
        [(nameof(ReportPersonSnapshot), Every)] = [Permissions.NameRead],
        [(nameof(FieldContactPerson), Every)] = [Permissions.NameRead],
        [(nameof(FieldContactVehicle), Every)] = [Permissions.VehicleRead],
        // So do these of a property's copy where it was taken from a vehicle record (1.9, D24): a change does not say that it was, so of any.
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.Make))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.Model))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.Color))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.SerialNumber))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.SerialNumberAsMarked))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.SerialNumberState))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.OwnerAppliedNumber))] = [Permissions.VehicleRead],
        [(nameof(ReportPropertySnapshot), nameof(ReportPropertySnapshot.OwnerAppliedNumberAsMarked))] = [Permissions.VehicleRead],
        // The link itself, where the record that has it does not show it either to who may not read the other (1.9, D24; 1.16; 1.3).
        [(nameof(PropertyItem), nameof(PropertyItem.VehicleId))] = [Permissions.VehicleRead],
        [(nameof(Arrest), nameof(Arrest.PrimaryIncidentId))] = [Permissions.IncidentRead],
        [(nameof(ArrestChargeSuffix), Every)] = [Permissions.ChargeRead],
        // The lines an affidavit states, which its page lists to who may read charges alone.
        [(nameof(ArrestAffidavit), nameof(ArrestAffidavit.ChargeLineIds))] = [Permissions.ChargeRead],
        [(nameof(WarrantSubjectRelink), nameof(WarrantSubjectRelink.FromNameId))] = [Permissions.NameRead],
        [(nameof(WarrantSubjectRelink), nameof(WarrantSubjectRelink.ToNameId))] = [Permissions.NameRead],
        // Why a file was taken off a record, once it was put back (1.8, D8); while it is off, none of its values are shown (AuditLogValues.KeptRowsAsync).
        [(nameof(Attachment), nameof(Attachment.RemovedReason))] = [Permissions.RecordsDelete],
        // A child's relatives, on an arrest that may have proved an adult's and is then open to everybody who reads arrests (1.3).
        [(nameof(ArrestCustody), nameof(ArrestCustody.ParentName))] = [Permissions.RestrictedJuvenile],
        [(nameof(ArrestCustody), nameof(ArrestCustody.ParentNote))] = [Permissions.RestrictedJuvenile],
        [(nameof(ArrestCustody), nameof(ArrestCustody.ReleasedToName))] = [Permissions.RestrictedJuvenile],
    };

    private const string Every = "*";

    /// <summary>The permissions a reader needs for <paramref name="field"/> of <paramref name="entity"/>, besides those the record needs.</summary>
    public static IReadOnlyList<string> NeededFor(string entity, string field) =>
        Closed.GetValueOrDefault((entity, field)) ?? Closed.GetValueOrDefault((entity, Every)) ?? [];

    /// <summary>The fields <see cref="NeededFor"/> names, by the names an entry gives them.</summary>
    public static IEnumerable<(string Entity, string Field)> ClosedFields => Closed.Keys;

    private static readonly ConcurrentDictionary<(Type, string, Type), AuditFieldRule> Cache = new();

    /// <summary>How <paramref name="field"/> of <paramref name="owner"/>, of the type <paramref name="type"/>, is written.</summary>
    public static AuditFieldRule RuleOf(Type owner, string field, Type type) => Cache.GetOrAdd((owner, field, type), static k => Decide(k.Item1, k.Item2, k.Item3));

    private static AuditFieldRule Decide(Type owner, string field, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (Named.TryGetValue((owner, field), out var named))
            return named;
        if (Bookkeeping().IsMatch(field) || (type == typeof(Guid) && field.EndsWith("Version", StringComparison.Ordinal)))
            return new(AuditFieldForm.Left);
        if (OnlySaid.Contains(owner) || Secret().IsMatch(field))
            return Said;
        if (type == typeof(Guid))
            return new(AuditFieldForm.Key);
        if (type == typeof(string) || type == typeof(DateTime) || type == typeof(DateOnly))
        {
            if (KindOf(field) is { } kind)
                return Number(kind);
            // Where something happened or somebody lives is no number of theirs: a location's own entries have always said it.
            if (type == typeof(string) && StreetAddress().IsMatch(field))
                return new(AuditFieldForm.Text);
            if (AuditIdentifierNames.LooksLikeIdentifier(field))
                return Number(AuditIdentifier.None);
            return new(type == typeof(string) ? AuditFieldForm.Text : AuditFieldForm.Kept);
        }
        return new(type.IsEnum || type.IsPrimitive || type == typeof(decimal) || type == typeof(TimeOnly) || type == typeof(DateTimeOffset)
            ? AuditFieldForm.Kept
            : AuditFieldForm.Said);
    }

    /// <summary>The kind a field's number is tokenized under: the one its searches and requests use, so that who holds the number finds the change.</summary>
    private static AuditIdentifier? KindOf(string field) => field switch
    {
        "PlateNumber" or "PlateNumberRead" => AuditIdentifier.PlateNumber,
        "Vin" or "SerialNumber" or "SerialNumberAsMarked" or "OwnerAppliedNumber" or "OwnerAppliedNumberAsMarked" => AuditIdentifier.SerialNumber,
        "StateIdNumber" => AuditIdentifier.StateIdNumber,
        "SubjectDateOfBirthOnWarrant" => AuditIdentifier.DateOfBirth,
        "BookingNumber" or "StateTrackingNumber" or "HolderPartyPersonNumber" => AuditIdentifier.MiscellaneousNumber,
        "WarrantNumber" or "CourtCaseNumber" or "OriginalCaseNumber" or "ProsecutorCaseNumber" or "OrderNumber" or "DocketNumber" => AuditIdentifier.CourtDocumentNumber,
        _ when AuditIdentifierNames.KindOf(field) is var kind and not AuditIdentifier.None => kind,
        _ => null,
    };

    // The lock and the concurrency tokens; who and when, which the entry says itself; keys the software matches by, digests and where a file is stored; and
    // which report or agency a shared record's detail came from, which its own page tells only to who may open that report (1.9, D20).
    [GeneratedRegex(
        @"^(RowVersion|Version|LockedByUserId|LockedAtUtc|LockedByAgencyId|JurisdictionId|AgencyId|CreatedAt|CreatedBy|ModifiedAt|ModifiedBy|DeletedAtUtc|DeletedBy|" +
        @"(Recorded|Linked|Added|Logged|Created|Updated|Copied|LastCopied|Captured|LastEdited)(AtUtc|OnUtc|Utc|ByUserId)|Revision|NumbersVersion|LastSequence|" +
        @"(City|Street|CrossStreet|Unit|Name|GivenName|Nickname|LookAlike|Match|Source|TypeClosed|TypeReceived|Storage|Start)Key|" +
        @"[A-Za-z0-9]*(Digest|Sha256|Fingerprint)|FirstOpenedAtUtc|FirstChangedAtUtc|LastChangedAtUtc|StreetNumberValue|StoragePath|PublicUrl|FoldedName|Path|ScanStatus|DefaultsSeen|" +
        @"SourceOwnerId|SourceOwnerType|SourceRecordNumber|SourceNameRecordNumber|RecordedByAgencyId|CreatedFromOwnerId|CreatedFromOwnerType)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex Bookkeeping();

    [GeneratedRegex(@"Password|Passphrase|ApiKey|Secret|Token|RecoveryCode|TwoFactorCode|AuthenticatorCode|VerificationCode|Barcode", RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    [GeneratedRegex(@"(Address|AddressLine\d?|Street(Address|Name|Number)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex StreetAddress();
}
