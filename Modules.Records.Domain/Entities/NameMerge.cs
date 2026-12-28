using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The record of one merge of two Master Name Index entries (LEITSC section 2): which name
/// survived, which was retired, who merged them, why and on what evidence, and every link,
/// detail row and field value that changed, so the merge can be undone exactly.
/// <para>
/// The retired name is kept, read only, with all of its own values and its record number, which
/// still opens and points at the survivor. Reports that hold a snapshot of the name keep their
/// snapshot; only their link to the index moves.
/// </para>
/// <para>
/// Field entries hold the values a field had before and after the merge, the Social Security
/// Number included when the reviewer took it from the retired record, because undoing the merge
/// has to put the old value back. They are kept here and nowhere else: events, the audit trail
/// and the screens see field names only.
/// </para>
/// </summary>
public sealed class NameMerge : AggregateRoot, IMultiTenant
{
    public const int ReasonMaxLength = 500;
    public const int EvidenceCodesMaxLength = NameDuplicateCandidate.EvidenceCodesMaxLength;

    public Guid JurisdictionId { get; private set; }
    public Guid SurvivorNameId { get; private set; }
    public Guid RetiredNameId { get; private set; }

    /// <summary>The possible-duplicate pair the merge was made from, when it came from the review queue.</summary>
    public Guid? DuplicateCandidateId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    /// <summary>Match evidence catalogue codes, comma separated, strongest first. Codes only, never values.</summary>
    public string EvidenceCodes { get; private set; } = string.Empty;

    public Guid MergedByUserId { get; private set; }
    public DateTime MergedAtUtc { get; private set; }

    public Guid? UnmergedByUserId { get; private set; }
    public DateTime? UnmergedAtUtc { get; private set; }
    public string? UnmergeReason { get; private set; }

    public bool IsUndone => UnmergedAtUtc.HasValue;

    private readonly List<NameMergeEntry> _entries = new();
    public IReadOnlyList<NameMergeEntry> Entries => _entries;

    private NameMerge()
    {
    }

    internal NameMerge(
        Guid jurisdictionId,
        Guid survivorNameId,
        Guid retiredNameId,
        string reason,
        string? evidenceCodes,
        Guid? duplicateCandidateId,
        Guid userId,
        DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        SurvivorNameId = survivorNameId;
        RetiredNameId = retiredNameId;
        Reason = RequiredReason(reason, "merging the names");
        EvidenceCodes = TrimCodes(evidenceCodes);
        DuplicateCandidateId = duplicateCandidateId;
        MergedByUserId = userId;
        MergedAtUtc = nowUtc;
    }

    /// <summary>Notes a link or row the merge moved, added or removed, for undoing it later.</summary>
    public void Record(string kind, Guid itemId, string? detail = null)
    {
        EnsureOpenForRecording();
        if (!NameMergeEntryKinds.IsSupported(kind) || kind == NameMergeEntryKinds.Field)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of merge entry.");
        if (itemId == Guid.Empty)
            throw new ArgumentException("The moved item is required.", nameof(itemId));

        _entries.Add(new NameMergeEntry(Id, kind, itemId, fieldKey: null, previousValue: null, mergedValue: null, detail));
    }

    internal void RecordField(string fieldKey, string? previousValue, string? mergedValue)
    {
        EnsureOpenForRecording();
        _entries.Add(new NameMergeEntry(Id, NameMergeEntryKinds.Field, itemId: null, fieldKey, previousValue, mergedValue, detail: null));
    }

    /// <summary>Notes the values a merge gave a row the survivor kept (<see cref="NameMergeEntryKinds.KeptContact"/>).</summary>
    internal void RecordRowValues(string kind, Guid itemId, string? previousValue, string? mergedValue)
    {
        EnsureOpenForRecording();
        _entries.Add(new NameMergeEntry(Id, kind, itemId, fieldKey: null, previousValue, mergedValue, detail: null));
    }

    /// <summary>Entries of one kind, in the order they were recorded.</summary>
    public IEnumerable<NameMergeEntry> EntriesOf(string kind) => _entries.Where(e => e.Kind == kind);

    /// <summary>Raises the merged event for a merge that moved no link on any agency's records.</summary>
    public void Complete() => Complete(Guid.Empty, new Dictionary<Guid, int>());

    /// <summary>
    /// Raises the merged event once every move has been recorded. Called by the merge handler. Links on agency records
    /// are counted per agency (roadmap 1.3, D35): the merged event, audited in the merging user's agency, counts the
    /// changes to the names and that agency's links; each other agency whose records' links moved gets one
    /// <see cref="NameMergeLinksMovedDomainEvent"/> with its own count, audited in that agency.
    /// </summary>
    /// <param name="actorAgencyId">The merging user's agency.</param>
    /// <param name="linksMovedByAgency">How many links on each agency's records the merge moved.</param>
    public void Complete(Guid actorAgencyId, IReadOnlyDictionary<Guid, int> linksMovedByAgency)
    {
        if (DomainEvents.OfType<NameMergedDomainEvent>().Any())
            return;

        var indexChanges = _entries.Count(e => !NameMergeEntryKinds.IsReportLink(e.Kind) && NameMergeEntryKinds.IsCounted(e.Kind));
        AddDomainEvent(new NameMergedDomainEvent(
            Id, JurisdictionId, SurvivorNameId, RetiredNameId, DuplicateCandidateId,
            Reason, EvidenceCodes, indexChanges + linksMovedByAgency.GetValueOrDefault(actorAgencyId), MergedByUserId));

        foreach (var (agencyId, moved) in linksMovedByAgency.Where(x => x.Key != actorAgencyId && x.Value > 0).OrderBy(x => x.Key))
            AddDomainEvent(new NameMergeLinksMovedDomainEvent(
                Id, JurisdictionId, agencyId, SurvivorNameId, RetiredNameId, moved, MergedByUserId));
    }

    /// <summary>
    /// A court order removed a detail from one of the names (roadmap 1.20). What the two were matched on may have been that detail, and it is
    /// not kept which it was, so the merge no longer says. Its reason and everything needed to undo it stay.
    /// </summary>
    public void ForgetEvidence() => EvidenceCodes = string.Empty;

    internal void MarkUndone(string reason, Guid userId, DateTime nowUtc)
    {
        if (IsUndone)
            throw new DomainException("name.merge.undone", "This merge has already been undone.");

        UnmergeReason = RequiredReason(reason, "undoing the merge");
        UnmergedByUserId = userId;
        UnmergedAtUtc = nowUtc;
        AddDomainEvent(new NameUnmergedDomainEvent(Id, JurisdictionId, SurvivorNameId, RetiredNameId, UnmergeReason, userId));
    }

    public override void SoftDelete(Guid userId) =>
        throw new DomainException("name.merge.delete", "A merge is undone, not deleted.");

    private void EnsureOpenForRecording()
    {
        if (IsUndone)
            throw new DomainException("name.merge.undone", "This merge has already been undone.");
    }

    private static string RequiredReason(string? reason, string action)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException("name.merge.reason", $"Give a reason for {action}.");
        if (trimmed.Length > ReasonMaxLength)
            throw new DomainException("name.merge.reason", $"The reason can be at most {ReasonMaxLength} characters.");
        return trimmed;
    }

    private static string TrimCodes(string? codes)
    {
        var trimmed = codes?.Trim() ?? string.Empty;
        if (trimmed.Length <= EvidenceCodesMaxLength)
            return trimmed;

        var cut = trimmed.LastIndexOf(',', EvidenceCodesMaxLength);
        return cut > 0 ? trimmed[..cut] : trimmed[..EvidenceCodesMaxLength];
    }
}

/// <summary>One thing a merge changed. See <see cref="NameMergeEntryKinds"/>.</summary>
public sealed class NameMergeEntry : Entity
{
    public const int FieldKeyMaxLength = 50;
    public const int DetailMaxLength = 50;
    public const int ValueMaxLength = 2000;

    public Guid MergeId { get; private set; }
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The moved record or row; null for a field entry.</summary>
    public Guid? ItemId { get; private set; }

    /// <summary>A <see cref="Common.NameMergeFields"/> key, for a field entry.</summary>
    public string? FieldKey { get; private set; }

    /// <summary>The survivor's value before the merge, for a field entry.</summary>
    public string? PreviousValue { get; private set; }

    /// <summary>The value the merge gave the survivor, for a field entry.</summary>
    public string? MergedValue { get; private set; }

    /// <summary>The kind of detail row, or how a moved photo was shown ("primary,2").</summary>
    public string? Detail { get; private set; }

    private NameMergeEntry()
    {
    }

    internal NameMergeEntry(Guid mergeId, string kind, Guid? itemId, string? fieldKey, string? previousValue, string? mergedValue, string? detail)
    {
        Id = Guid.NewGuid();
        MergeId = mergeId;
        Kind = kind;
        ItemId = itemId;
        FieldKey = fieldKey;
        PreviousValue = previousValue;
        MergedValue = mergedValue;
        Detail = detail;
    }
}

public static class NameMergeEntryKinds
{
    /// <summary>A field the survivor took from the retired record.</summary>
    public const string Field = "Field";

    /// <summary>A detail row (alias, identifier, address ...) moved from the retired record. Detail holds its kind.</summary>
    public const string ProfileItem = "ProfileItem";

    /// <summary>An alias the merge added to keep a name that is no longer primary.</summary>
    public const string AddedAlias = "AddedAlias";

    /// <summary>A date of birth the merge added to keep one that is no longer primary.</summary>
    public const string AddedDateOfBirth = "AddedDateOfBirth";

    /// <summary>A survivor's date of birth row the merge removed because it became the primary one.</summary>
    public const string RemovedDateOfBirth = "RemovedDateOfBirth";

    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string CaseFiling = "CaseFiling";
    public const string Involvement = "Involvement";

    /// <summary>The owner on a property involvement (roadmap 1.10, D11).</summary>
    public const string PropertyOwner = "PropertyOwner";

    /// <summary>The driver on a vehicle involvement (roadmap 1.9, D12).</summary>
    public const string VehicleDriver = "VehicleDriver";

    /// <summary>The owner on a vehicle involvement (roadmap 1.9, D12).</summary>
    public const string VehicleOwner = "VehicleOwner";

    /// <summary>An incident's NIBRS victim moved to the survivor. Detail holds the incident's id.</summary>
    public const string IncidentVictim = "IncidentVictim";

    /// <summary>An incident's NIBRS offender moved to the survivor. Detail holds the incident's id.</summary>
    public const string IncidentOffender = "IncidentOffender";

    /// <summary>A photo link moved to the survivor. Detail holds whether it was primary and its order.</summary>
    public const string Mugshot = "Mugshot";

    /// <summary>Another name's employer row that pointed at the retired business.</summary>
    public const string EmployerReference = "EmployerReference";

    /// <summary>
    /// Another organization's contact row that named the retired name (roadmap 1.13, D14). Detail holds that organization's
    /// id.
    /// </summary>
    public const string OrganizationContactReference = "OrganizationContactReference";

    /// <summary>
    /// A survivor's contact row that a merge kept once for the same contact in the same role on both organizations, taking
    /// the earlier start, the later end and the later review (roadmap 1.13, D14). Previous and merged values hold the row's
    /// start, review and end dates before and after, for the unmerge.
    /// </summary>
    public const string KeptContact = "KeptContact";

    /// <summary>A retired organization's contact row naming the survivor, which the merge removed (roadmap 1.13, D14).</summary>
    public const string RemovedContact = "RemovedContact";

    /// <summary>
    /// A protection order party moved to the survivor (roadmap 1.18, D28). Detail holds the order's id. Left out of every
    /// count a user sees: the order may be another agency's, or of a type the user cannot read.
    /// </summary>
    public const string ProtectionOrderParty = "ProtectionOrderParty";

    /// <summary>
    /// A warrant's subject moved to the survivor (roadmap 1.16, D27); the entry's item is the warrant. Left out of every
    /// count a user sees, as protection order parties are: the warrant may be another agency's, or sealed.
    /// </summary>
    public const string WarrantSubject = "WarrantSubject";

    /// <summary>
    /// A person on a field contact moved to the survivor (roadmap 1.17, D23); the entry's item is the contact's line and its
    /// detail the contact's id. Left out of every count a user sees, as protection order parties are: the contact may be another
    /// agency's, or restricted.
    /// </summary>
    public const string FieldContactPerson = "FieldContactPerson";

    /// <summary>
    /// Whom evidence goes back to, on a disposition request, moved to the survivor (roadmap 1.11, D17); the entry's item is the request. Left out
    /// of every count a user sees, as protection order parties are: the request may be another agency's.
    /// </summary>
    public const string EvidenceRecipient = "EvidenceRecipient";

    /// <summary>
    /// A person link on a vehicle moved to the survivor (roadmap 1.9, D5). Detail holds the vehicle's id. Left out of every
    /// count a user sees: the vehicle may be another agency's unidentified one, which the user cannot see.
    /// </summary>
    public const string VehiclePerson = "VehiclePerson";

    /// <summary>
    /// A file on the retired name moved to the survivor (roadmap 1.8, D35); the entry's item is the attachment and its detail
    /// the sequence it had, so the unmerge puts it back under the same reference. Left out of every count a user sees: the
    /// file may be another agency's, which no other agency may know of (D11).
    /// </summary>
    public const string Attachment = "Attachment";

    /// <summary>The kinds counted where a user sees how many changes a merge recorded.</summary>
    public static bool IsCounted(string kind) =>
        kind is not (ProtectionOrderParty or WarrantSubject or FieldContactPerson or EvidenceRecipient or VehiclePerson or Attachment);

    public static readonly IReadOnlyList<string> All =
    [
        Field, ProfileItem, AddedAlias, AddedDateOfBirth, RemovedDateOfBirth,
        Arrest, Citation, CaseFiling, Involvement, PropertyOwner, VehicleDriver, VehicleOwner, IncidentVictim, IncidentOffender, Mugshot,
        EmployerReference, ProtectionOrderParty, WarrantSubject, FieldContactPerson, EvidenceRecipient, VehiclePerson, OrganizationContactReference, KeptContact,
        RemovedContact, Attachment
    ];

    public static bool IsSupported(string? kind) => kind is not null && All.Contains(kind);

    /// <summary>
    /// The kinds that are links on an agency's records (arrests, citations, filings, people on reports, NIBRS victims and
    /// offenders), as opposed to changes to the shared index's names themselves, which every reader of the names sees.
    /// </summary>
    public static readonly IReadOnlyList<string> ReportLinks =
        [Arrest, Citation, CaseFiling, Involvement, PropertyOwner, VehicleDriver, VehicleOwner, IncidentVictim, IncidentOffender];

    /// <summary>True for a link on an agency's records (<see cref="ReportLinks"/>).</summary>
    public static bool IsReportLink(string? kind) => kind is not null && ReportLinks.Contains(kind);
}

/// <summary>
/// What an unmerge put back on the surviving name. Fields changed since the merge, and rows no
/// longer on the survivor, are left as they are and counted here so the reviewer is told.
/// </summary>
public sealed record NameUnmergeResult(int FieldsRestored, int FieldsKept, int RowsKept);
