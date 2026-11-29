using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Domain.Entities;

/// <summary>A charge line as entered (D10): an offense from the agency's catalog or as written, one of them.</summary>
public sealed record WarrantChargeInput(
    Guid? ChargeId,
    string? OffenseText,
    int Counts = 1,
    string? NcicOffenseCode = null,
    string? OriginalCaseNumber = null);

/// <summary>A warrant's facts as entered or corrected (roadmap 1.16, D3 to D13, D32).</summary>
public sealed record WarrantDetails
{
    public Guid TypeId { get; init; }
    public string WarrantNumber { get; init; } = string.Empty;
    public string? CourtCaseNumber { get; init; }
    public string IssuingCourtName { get; init; } = string.Empty;
    public string? IssuingCourtOri { get; init; }
    public string? IssuingState { get; init; }
    public string? JudgeName { get; init; }
    public DateOnly IssuedOn { get; init; }
    public DateOnly ReceivedOn { get; init; }
    public DateOnly? ExpiresOn { get; init; }

    public Guid SubjectNameId { get; init; }
    public string SubjectNameAsOnWarrant { get; init; } = string.Empty;
    public DateOnly? SubjectDateOfBirthOnWarrant { get; init; }

    public WarrantLevel Level { get; init; }
    public IReadOnlyList<WarrantChargeInput> Charges { get; init; } = [];

    public WarrantBondKind BondKind { get; init; }
    public decimal? BondAmount { get; init; }
    public Guid? BondTypeId { get; init; }
    public string? BondNote { get; init; }

    public IReadOnlyList<Guid> CautionIds { get; init; } = [];
    public string? CautionNote { get; init; }

    public ExtraditionLimit Extradition { get; init; }
    public string? ExtraditionLimits { get; init; }

    public WarrantStateFileOwner StateFileOwner { get; init; }
    public string? OwnerAgencyName { get; init; }
    public string? OwnerAgencyOri { get; init; }
    public string? NotEnteredReason { get; init; }

    public string? PaperLocation { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// A warrant this agency holds for service (roadmap 1.16, <c>Documents/specs/1.16-warrants.md</c>): an arrest warrant,
/// capias, directive to apprehend or the like. An agency record (D1), not unit-owned (D2); its subject links to the
/// shared name index (D8). Its status changes only by recorded entries (D5).
/// </summary>
/// <remarks>
/// Events carry ids, enum values and changed field names, never a name, a number as written or free text. The facts are
/// edited under the lock; what happens to the warrant is recorded without it (D26), so a clerk typing never delays an
/// officer recording service. A closing entry changes the warrant's row, whose row version (as every aggregate's) stops
/// two closings saved at once from both committing (D5).
/// </remarks>
public sealed partial class Warrant : LockableAggregateRoot<Warrant>, IMultiTenant, IAgencyOwned
{
    public const int WarrantNumberMaxLength = 50;
    public const int CourtCaseNumberMaxLength = 50;
    public const int CourtNameMaxLength = 100;
    public const int CourtOriLength = 9;
    public const int JudgeNameMaxLength = 100;
    public const int SubjectNameMaxLength = 150;
    public const int OffenseTextMaxLength = 200;
    public const int OriginalCaseNumberMaxLength = 50;
    public const int MaxCounts = 99;
    public const int MaxCharges = 20;
    public const int MaxCautions = 10;
    public const int BondNoteMaxLength = 300;
    public const int CautionNoteMaxLength = 300;
    public const int ExtraditionLimitsMaxLength = 200;
    public const int OwnerAgencyNameMaxLength = 100;
    public const int NotEnteredReasonMaxLength = 200;
    public const int PaperLocationMaxLength = 100;
    public const int NotesMaxLength = 2000;
    public const int ReasonMaxLength = 500;
    public const decimal MaxBondAmount = 99_999_999.99m;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The agency's number for the warrant record; DB-generated, seed 60000.</summary>
    public long RecordNumber { get; private set; }

    public Guid TypeId { get; private set; }
    public string WarrantNumber { get; private set; } = string.Empty;
    public string? CourtCaseNumber { get; private set; }
    public string IssuingCourtName { get; private set; } = string.Empty;
    public string? IssuingCourtOri { get; private set; }
    public string? IssuingState { get; private set; }
    public string? JudgeName { get; private set; }
    public DateOnly IssuedOn { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public DateOnly? ExpiresOn { get; private set; }

    public Guid SubjectNameId { get; private set; }
    public string SubjectNameAsOnWarrant { get; private set; } = string.Empty;
    public DateOnly? SubjectDateOfBirthOnWarrant { get; private set; }

    public WarrantLevel Level { get; private set; }

    public WarrantBondKind BondKind { get; private set; }
    public decimal? BondAmount { get; private set; }
    public Guid? BondTypeId { get; private set; }
    public string? BondNote { get; private set; }

    public string? CautionNote { get; private set; }

    public ExtraditionLimit Extradition { get; private set; }
    public string? ExtraditionLimits { get; private set; }

    public WarrantStateFileOwner StateFileOwner { get; private set; }
    public string? OwnerAgencyName { get; private set; }
    public string? OwnerAgencyOri { get; private set; }
    public string? NotEnteredReason { get; private set; }

    public string? PaperLocation { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>Where the warrant stands (D5), guarded by the row version.</summary>
    public WarrantStatus WarrantStatus { get; private set; }

    /// <summary>The incident, citation and case the warrant came from (D14); changed only by <see cref="LinkRecords"/>.</summary>
    public Guid? IncidentId { get; private set; }
    public Guid? CitationId { get; private set; }
    public Guid? CaseId { get; private set; }

    /// <summary>A sealed warrant (D21): seen only by holders of the sealed-warrant permission.</summary>
    public bool IsSealed { get; private set; }
    public string? SealedReason { get; private set; }

    /// <summary>
    /// The subject was younger than the agency's adult criminal age on the issue date (D20). Computed by the caller,
    /// which knows the date of birth and the age rule; stored for the record restrictions of roadmap 1.3, never shown.
    /// </summary>
    public bool SubjectIsJuvenile { get; private set; }

    /// <summary>Who entered the warrant, and who last changed its facts: neither may make its second-party check (D17).</summary>
    public Guid EnteredByUserId { get; private set; }
    public Guid? FactsLastEditedByUserId { get; private set; }

    public Guid? DeletedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public string? DeleteReason { get; private set; }

    private readonly List<WarrantCharge> _charges = [];
    public IReadOnlyList<WarrantCharge> Charges => _charges.AsReadOnly();

    private readonly List<WarrantCautionLine> _cautions = [];
    public IReadOnlyList<WarrantCautionLine> Cautions => _cautions.AsReadOnly();

    /// <summary>The NCIC EXL code the warrant would be entered with (D13): derived, never stored apart.</summary>
    public string ExtraditionCode() => ExtraditionCodes.For(Extradition, Level);

    /// <summary>True while the warrant commands an arrest in this agency's file (D5, D20).</summary>
    public bool IsActive() => WarrantStatus == WarrantStatus.Active;

    /// <summary>
    /// The links, the seal and the status move only by their own requests, so none of them moves the version an edit of
    /// the facts began with (#278); the row version guards the status instead: every closing changes the row, so a second
    /// closing saved at once is refused (D5).
    /// </summary>
    public override bool IsSavedSeparately(string column) =>
        column is nameof(IncidentId) or nameof(CitationId) or nameof(CaseId) or nameof(IsSealed) or nameof(SealedReason)
            or nameof(WarrantStatus) or nameof(SubjectIsJuvenile) or nameof(ValidationBaseOn) or nameof(ValidationBaseIsValidation);

    private static readonly DefaultAuthorizationPolicy<Warrant> _authorizationPolicy = new();
    protected override IAuthorizationPolicy<Warrant> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<Warrant> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<Warrant> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private Warrant() { } // EF Core materialization: must not raise events.

    internal Warrant(Guid jurisdictionId, Guid agencyId, WarrantDetails details, DateOnly agencyToday, Guid createdByUserId)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (createdByUserId == Guid.Empty)
            throw new ArgumentException("The user entering the warrant is required.", nameof(createdByUserId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        WarrantStatus = WarrantStatus.Active;
        EnteredByUserId = createdByUserId;

        ApplyFacts(details, agencyToday);
        ApplyCharges(details.Charges);
        ApplyCautions(details.CautionIds);
        RecomputeValidationBase();

        AddDomainEvent(new WarrantCreatedDomainEvent(Id, AgencyId, createdByUserId));
    }

    /// <summary>
    /// Replaces the warrant's facts, charges and cautions, under the lock. Once the warrant has closed only its notes and
    /// the paper's location may change: a closed warrant's facts are corrected by withdrawing the closing entry first.
    /// Raises one event naming the changed fields, and nothing when none changed.
    /// </summary>
    public IReadOnlyList<string> Update(WarrantDetails details, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureNotDeleted();
        EnsureCanModify(context);

        var before = Snapshot();
        var subjectBefore = SubjectNameId;
        var keptBefore = KeepsStateFileEntry();
        ApplyFacts(details, agencyToday);
        ApplyCharges(details.Charges);
        ApplyCautions(details.CautionIds);
        var after = Snapshot();
        var changed = ChangedFields(before, after);
        if (changed.Count == 0)
            return changed;

        if (!IsActive() && changed.Any(f => f is not (nameof(Notes) or nameof(PaperLocation))))
            throw new DomainException("warrant.closed",
                "This warrant is closed, so only its notes and the paper's location can change. Withdraw the closing entry to correct it.");

        // D32: while this agency's entry is recorded as in the state file, the agency keeps it; handing it over would
        // silence its check, validation and clear while the record is still there.
        if (keptBefore && !KeepsStateFileEntry() && LatestStateFileEntry() is
                { Kind: WarrantStateFileEntryKind.Entered or WarrantStateFileEntryKind.Modified or WarrantStateFileEntryKind.Located })
            throw Invalid("This agency's entry is recorded as in the state file. Record it cancelled or cleared there before saying another agency keeps it.");

        if (changed.Any(IsEntryFact))
        {
            FactsLastEditedByUserId = context.UserId;
            OnEntryFactsChanged(context.UserId);
        }

        // A different wanted person chosen on the warrant's own form is a correction like a relink (D27): kept in the
        // relink history with who, whom and when, so the trail never loses the person a warrant named.
        if (SubjectNameId != subjectBefore)
            RecordRelink(subjectBefore, SubjectNameId, "Changed with the warrant's facts", context.UserId);

        if (changed.Contains(nameof(ReceivedOn)))
            RecomputeValidationBase();

        // The charges and cautions live in other tables, so the persistence layer does not see them change the row (#278).
        MarkContentChanged();
        AddDomainEvent(new WarrantDetailsUpdatedDomainEvent(Id, changed, context.UserId));
        return changed;
    }

    /// <summary>
    /// The facts an NCIC entry carries (D17): changing any of them means the entry must be checked again. The notes,
    /// the paper's location and who keeps the state file entry are not among them.
    /// </summary>
    private static bool IsEntryFact(string field) =>
        field is not (nameof(Notes) or nameof(PaperLocation) or nameof(StateFileOwner) or nameof(OwnerAgencyName)
            or nameof(OwnerAgencyOri) or nameof(NotEnteredReason));

    /// <summary>A change of the entry's facts after its second-party check clears the check (D17, PR 3).</summary>
    partial void OnEntryFactsChanged(Guid userId);

    /// <summary>
    /// Records the incident, citation and case the warrant came from (D14). The caller checks that each named record is
    /// one the user may read; a link the user cannot read is passed through unchanged by the caller. Needs the lock.
    /// </summary>
    public bool LinkRecords(Guid? incidentId, Guid? citationId, Guid? caseId, IModificationContext context)
    {
        EnsureNotDeleted();
        EnsureCanModify(context);
        if (IncidentId == incidentId && CitationId == citationId && CaseId == caseId)
            return false;

        var changed = new List<string>(3);
        if (IncidentId != incidentId) changed.Add(nameof(IncidentId));
        if (CitationId != citationId) changed.Add(nameof(CitationId));
        if (CaseId != caseId) changed.Add(nameof(CaseId));
        IncidentId = incidentId;
        CitationId = citationId;
        CaseId = caseId;
        AddDomainEvent(new WarrantLinksChangedDomainEvent(Id, changed, context.UserId));
        return true;
    }

    /// <summary>Marks the warrant sealed (D21), with a reason. Needs the lock.</summary>
    public void Seal(string reason, IModificationContext context)
    {
        EnsureNotDeleted();
        EnsureCanModify(context);
        var text = Clean(reason, ReasonMaxLength, "The reason") ?? throw Invalid("A reason is required to seal a warrant.");
        if (IsSealed && SealedReason == text)
            return;
        IsSealed = true;
        SealedReason = text;
        AddDomainEvent(new WarrantSealedDomainEvent(Id, context.UserId));
    }

    /// <summary>Unmarks a sealed warrant (D21): every reader of warrants sees it again. Needs the lock.</summary>
    public void Unseal(IModificationContext context)
    {
        EnsureNotDeleted();
        EnsureCanModify(context);
        if (!IsSealed)
            return;
        IsSealed = false;
        SealedReason = null;
        AddDomainEvent(new WarrantUnsealedDomainEvent(Id, context.UserId));
    }

    /// <summary>Records whether the subject was a juvenile on the issue date (D20). Raises nothing: it is derived.</summary>
    public void SetSubjectIsJuvenile(bool isJuvenile) => SubjectIsJuvenile = isJuvenile;

    /// <summary>
    /// Moves the subject from <paramref name="fromNameId"/> to <paramref name="toNameId"/> for a name merge, unmerge or
    /// relink (D27), so a warrant never stays on a merged-away name. Index upkeep: it needs no lock, but refuses while
    /// another user is editing the warrant, without naming it.
    /// A merge or unmerge (<paramref name="mergeId"/> given) keeps the same person. A relink (no merge) corrects a wrong
    /// person: it needs its reason, is refused once the warrant is closed (its facts are frozen), and is an edit of what
    /// NCIC carries, so the second-party check no longer stands and the relinker cannot make it (D17).
    /// </summary>
    public void MoveSubject(Guid fromNameId, Guid toNameId, Guid? mergeId, Guid userId, TimeSpan lockTimeout, string? relinkReason = null)
    {
        if (SubjectNameId != fromNameId)
            throw new InvalidOperationException("The warrant does not name that person.");
        if (toNameId == Guid.Empty || toNameId == fromNameId)
            throw new DomainException("name.link.target", "Choose the name to move the link to.");
        EnsureNotLockedByAnother(userId, lockTimeout, "A record linked to one of these names");

        string? reason = null;
        if (mergeId is null)
        {
            reason = Clean(relinkReason, ReasonMaxLength, "The reason") ?? throw Invalid("A reason is required to relink a warrant's subject.");
            if (!IsActive())
                throw new DomainException("warrant.closed",
                    "This warrant is no longer active, so its subject cannot be changed. Withdraw its closing entry first if it was recorded in error.");
            FactsLastEditedByUserId = userId;
            OnEntryFactsChanged(userId);
            RecordRelink(fromNameId, toNameId, reason, userId);
        }

        SubjectNameId = toNameId;
        // A sealed warrant's event names neither person, the merge nor the reason, so the trail does not tie it to a
        // person for a reader who may not see it (D21); it says only that this was a relink, and the warrant's own
        // relink history keeps the rest.
        AddDomainEvent(IsSealed
            ? new WarrantSubjectMovedDomainEvent(Id, null, userId, Relinked: mergeId is null)
            : new WarrantSubjectMovedDomainEvent(Id, mergeId, userId, fromNameId, toNameId, reason, Relinked: mergeId is null));
    }

    /// <summary>
    /// Deletes a warrant entered in error, with a reason (D25): only while nothing has been recorded on it. After that
    /// it is closed as cancelled. A lock the deleter held goes with it.
    /// </summary>
    public void SoftDelete(Guid userId, string reason)
    {
        var text = Clean(reason, ReasonMaxLength, "The reason")
            ?? throw Invalid("A reason is required to delete a warrant.");
        if (IsDeleted)
            return;
        if (!IsActive() || HasHistory())
            throw new DomainException("warrant.delete.not-allowed",
                "This warrant has a history, so it cannot be deleted. Close it as cancelled (entered in error) instead.");

        base.SoftDelete(userId);
        LockedByUserId = null;
        LockedAtUtc = null;
        DeletedBy = userId;
        DeletedAtUtc = DateTime.UtcNow;
        DeleteReason = text;
        AddDomainEvent(new WarrantSoftDeletedDomainEvent(Id, userId));
    }

    public override void SoftDelete(Guid userId) =>
        throw new InvalidOperationException("A warrant is deleted with a reason.");

    /// <summary>Restores a deleted warrant. Restoring one that is not deleted changes nothing and raises nothing.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsDeleted)
            return;

        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        DeleteReason = null;
        AddDomainEvent(new WarrantRestoredDomainEvent(Id, userId));
    }

    /// <summary>True when anything has been recorded on the warrant since it was entered (D25). Extended by its history.</summary>
    public bool HasHistory()
    {
        var any = false;
        HasHistoryEntries(ref any);
        return any;
    }

    partial void HasHistoryEntries(ref bool any);

    private void ApplyFacts(WarrantDetails d, DateOnly agencyToday)
    {
        if (d.TypeId == Guid.Empty)
            throw Invalid("The warrant's type is required.");
        var number = Clean(d.WarrantNumber, WarrantNumberMaxLength, "The warrant number")
            ?? throw Invalid("The warrant number is required.");
        var court = Clean(d.IssuingCourtName, CourtNameMaxLength, "The issuing court")
            ?? throw Invalid("The issuing court is required.");
        var ori = CleanOri(d.IssuingCourtOri, "The court's ORI");
        var state = Clean(d.IssuingState, 2, "The issuing state")?.ToUpperInvariant();
        if (state is not null && UsStates.Normalize(state) is null)
            throw Invalid("The issuing state must be a two-letter state or territory code.");

        // A court in an eastern zone may have issued it after its midnight while it is still the day before here (D7).
        if (d.IssuedOn > agencyToday.AddDays(1))
            throw Invalid("The issue date cannot be in the future.");
        if (d.ReceivedOn > agencyToday)
            throw Invalid("The date received cannot be in the future.");
        if (d.ReceivedOn < d.IssuedOn.AddDays(-1))
            throw Invalid("The date received cannot be before the issue date.");
        if (d.ExpiresOn is { } expires && expires <= d.IssuedOn)
            throw Invalid("A stated expiry date must be after the issue date.");

        if (d.SubjectNameId == Guid.Empty)
            throw Invalid("The wanted person is required.");
        var subjectName = Clean(d.SubjectNameAsOnWarrant, SubjectNameMaxLength, "The name as written on the warrant")
            ?? throw Invalid("The name as written on the warrant is required.");
        if (d.SubjectDateOfBirthOnWarrant is { } dob && dob > agencyToday)
            throw Invalid("The date of birth on the warrant cannot be in the future.");

        if (!Enum.IsDefined(d.Level))
            throw Invalid("The warrant's level is not known.");
        if (!Enum.IsDefined(d.BondKind))
            throw Invalid("The bond is not known.");
        decimal? amount = null;
        Guid? bondType = null;
        if (d.BondKind == WarrantBondKind.Amount)
        {
            if (d.BondAmount is not { } value || value <= 0 || value > MaxBondAmount || decimal.Round(value, 2) != value)
                throw Invalid($"The bond amount must be more than 0 and at most {MaxBondAmount:N2}, in dollars and cents.");
            amount = value;
            bondType = d.BondTypeId;
        }
        else if (d.BondAmount is not null || d.BondTypeId is not null)
            throw Invalid("A bond amount and type are recorded only when the warrant sets an amount.");

        if (!Enum.IsDefined(d.Extradition))
            throw Invalid("The extradition limit is not known.");
        var limits = Clean(d.ExtraditionLimits, ExtraditionLimitsMaxLength, "The extradition limits");
        if (limits is null && ExtraditionCodes.NeedsLimitsText(d.Extradition))
            throw Invalid("Describe the extradition limits: NCIC carries them in its remarks for this choice.");

        if (!Enum.IsDefined(d.StateFileOwner))
            throw Invalid("Who enters the warrant in the state file is not known.");
        string? ownerName = null, ownerOri = null, notEntered = null;
        switch (d.StateFileOwner)
        {
            case WarrantStateFileOwner.OtherAgency:
                ownerName = Clean(d.OwnerAgencyName, OwnerAgencyNameMaxLength, "The entering agency's name")
                    ?? throw Invalid("Name the agency that enters the warrant in the state file.");
                ownerOri = CleanOri(d.OwnerAgencyOri, "The entering agency's ORI");
                break;
            case WarrantStateFileOwner.NotEntered:
                notEntered = Clean(d.NotEnteredReason, NotEnteredReasonMaxLength, "The reason")
                    ?? throw Invalid("Say why the warrant is not entered in the state file.");
                break;
        }
        if (d.StateFileOwner != WarrantStateFileOwner.OtherAgency
            && (!string.IsNullOrWhiteSpace(d.OwnerAgencyName) || !string.IsNullOrWhiteSpace(d.OwnerAgencyOri)))
            throw Invalid("The entering agency is named only when another agency enters the warrant.");

        TypeId = d.TypeId;
        WarrantNumber = number;
        CourtCaseNumber = Clean(d.CourtCaseNumber, CourtCaseNumberMaxLength, "The court's case number");
        IssuingCourtName = court;
        IssuingCourtOri = ori;
        IssuingState = state;
        JudgeName = Clean(d.JudgeName, JudgeNameMaxLength, "The judge's name");
        IssuedOn = d.IssuedOn;
        ReceivedOn = d.ReceivedOn;
        ExpiresOn = d.ExpiresOn;
        SubjectNameId = d.SubjectNameId;
        SubjectNameAsOnWarrant = subjectName;
        SubjectDateOfBirthOnWarrant = d.SubjectDateOfBirthOnWarrant;
        Level = d.Level;
        BondKind = d.BondKind;
        BondAmount = amount;
        BondTypeId = bondType;
        BondNote = Clean(d.BondNote, BondNoteMaxLength, "The bond note");
        CautionNote = Clean(d.CautionNote, CautionNoteMaxLength, "The caution note");
        Extradition = d.Extradition;
        ExtraditionLimits = limits;
        StateFileOwner = d.StateFileOwner;
        OwnerAgencyName = ownerName;
        OwnerAgencyOri = ownerOri;
        NotEnteredReason = notEntered;
        PaperLocation = Clean(d.PaperLocation, PaperLocationMaxLength, "The paper's location");
        Notes = Clean(d.Notes, NotesMaxLength, "The notes");
    }

    private void ApplyCharges(IReadOnlyList<WarrantChargeInput> charges)
    {
        ArgumentNullException.ThrowIfNull(charges);
        if (charges.Count == 0)
            throw Invalid("A warrant needs at least one charge.");
        if (charges.Count > MaxCharges)
            throw Invalid($"A warrant has at most {MaxCharges} charges.");

        var lines = new List<WarrantCharge>(charges.Count);
        for (var i = 0; i < charges.Count; i++)
        {
            var c = charges[i];
            var text = Clean(c.OffenseText, OffenseTextMaxLength, "The offense as written");
            if ((c.ChargeId is null) == (text is null))
                throw Invalid("Each charge is either chosen from the charge list or written out, one of them.");
            if (c.ChargeId == Guid.Empty)
                throw Invalid("Each charge is either chosen from the charge list or written out, one of them.");
            if (c.Counts is < 1 or > MaxCounts)
                throw Invalid($"A charge's count is from 1 to {MaxCounts}.");
            var off = Clean(c.NcicOffenseCode, 4, "The NCIC offense code");
            if (off is not null && (off.Length != 4 || !off.All(char.IsAsciiDigit)))
                throw Invalid("The NCIC offense code is four digits.");
            lines.Add(new WarrantCharge(Id, i + 1, c.ChargeId, text, c.Counts, off,
                Clean(c.OriginalCaseNumber, OriginalCaseNumberMaxLength, "The original case number")));
        }

        // Keep the existing rows where a line is unchanged, so an edit that touches nothing changes nothing.
        if (_charges.Count == lines.Count && _charges.OrderBy(c => c.Sequence).Zip(lines).All(p => p.First.Fingerprint() == p.Second.Fingerprint()))
            return;
        _charges.Clear();
        _charges.AddRange(lines);
    }

    private void ApplyCautions(IReadOnlyList<Guid> cautionIds)
    {
        ArgumentNullException.ThrowIfNull(cautionIds);
        if (cautionIds.Any(id => id == Guid.Empty))
            throw Invalid("A caution is not one of the agency's choices.");
        if (cautionIds.Distinct().Count() != cautionIds.Count)
            throw Invalid("Each caution may be given once.");
        if (cautionIds.Count > MaxCautions)
            throw Invalid($"A warrant has at most {MaxCautions} cautions.");

        var wanted = cautionIds.ToHashSet();
        _cautions.RemoveAll(c => !wanted.Contains(c.CautionId));
        foreach (var id in cautionIds.Where(id => _cautions.All(c => c.CautionId != id)))
            _cautions.Add(new WarrantCautionLine(Id, id));
    }

    private Dictionary<string, string?> Snapshot() => new(StringComparer.Ordinal)
    {
        [nameof(TypeId)] = TypeId.ToString(),
        [nameof(WarrantNumber)] = WarrantNumber,
        [nameof(CourtCaseNumber)] = CourtCaseNumber,
        [nameof(IssuingCourtName)] = IssuingCourtName,
        [nameof(IssuingCourtOri)] = IssuingCourtOri,
        [nameof(IssuingState)] = IssuingState,
        [nameof(JudgeName)] = JudgeName,
        [nameof(IssuedOn)] = IssuedOn.ToString("O"),
        [nameof(ReceivedOn)] = ReceivedOn.ToString("O"),
        [nameof(ExpiresOn)] = ExpiresOn?.ToString("O"),
        [nameof(SubjectNameId)] = SubjectNameId.ToString(),
        [nameof(SubjectNameAsOnWarrant)] = SubjectNameAsOnWarrant,
        [nameof(SubjectDateOfBirthOnWarrant)] = SubjectDateOfBirthOnWarrant?.ToString("O"),
        [nameof(Level)] = Level.ToString(),
        [nameof(Charges)] = string.Join(';', _charges.OrderBy(c => c.Sequence).Select(c => c.Fingerprint())),
        // Fixed scale: a stored decimal comes back as 425.00 (or "425.0" from SQLite) for an entered 425, the same amount.
        ["Bond"] = string.Join('|', BondKind, BondAmount?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), BondTypeId, BondNote),
        [nameof(Cautions)] = string.Join(';', _cautions.Select(c => c.CautionId).OrderBy(id => id)),
        [nameof(CautionNote)] = CautionNote,
        [nameof(Extradition)] = Extradition.ToString(),
        [nameof(ExtraditionLimits)] = ExtraditionLimits,
        [nameof(StateFileOwner)] = StateFileOwner.ToString(),
        [nameof(OwnerAgencyName)] = OwnerAgencyName,
        [nameof(OwnerAgencyOri)] = OwnerAgencyOri,
        [nameof(NotEnteredReason)] = NotEnteredReason,
        [nameof(PaperLocation)] = PaperLocation,
        [nameof(Notes)] = Notes,
    };

    private static List<string> ChangedFields(Dictionary<string, string?> before, Dictionary<string, string?> after) =>
        before.Where(b => !string.Equals(b.Value, after[b.Key], StringComparison.Ordinal)).Select(b => b.Key).ToList();

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "A deleted warrant cannot be changed.");
    }

    private static string? CleanOri(string? value, string what)
    {
        var ori = Clean(value, CourtOriLength, what)?.ToUpperInvariant();
        if (ori is not null && (ori.Length != CourtOriLength || !ori.All(char.IsAsciiLetterOrDigit)))
            throw Invalid($"{what} is nine letters and digits.");
        return ori;
    }

    internal static string? Clean(string? value, int maxLength, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw Invalid($"{what} is at most {maxLength} characters.");
        return trimmed;
    }

    public static DomainException Invalid(string message) => new("warrant.invalid", message);
}

/// <summary>A charge on a warrant (D10), in the order written.</summary>
public sealed class WarrantCharge
{
    public Guid Id { get; private set; }
    public Guid WarrantId { get; private set; }
    public int Sequence { get; private set; }

    /// <summary>A charge of the agency's catalog, or null when the offense is written out.</summary>
    public Guid? ChargeId { get; private set; }
    public string? OffenseText { get; private set; }
    public int Counts { get; private set; }

    /// <summary>The NCIC OFF code as entered: four digits (N4).</summary>
    public string? NcicOffenseCode { get; private set; }
    public string? OriginalCaseNumber { get; private set; }

    private WarrantCharge() { } // EF

    internal WarrantCharge(Guid warrantId, int sequence, Guid? chargeId, string? offenseText, int counts, string? ncicOffenseCode, string? originalCaseNumber)
    {
        Id = Guid.NewGuid();
        WarrantId = warrantId;
        Sequence = sequence;
        ChargeId = chargeId;
        OffenseText = offenseText;
        Counts = counts;
        NcicOffenseCode = ncicOffenseCode;
        OriginalCaseNumber = originalCaseNumber;
    }

    internal string Fingerprint() => string.Join('|', Sequence, ChargeId, OffenseText, Counts, NcicOffenseCode, OriginalCaseNumber);
}

/// <summary>A caution or medical condition on a warrant (D12): an item of the agency's <c>WarrantCaution</c> list.</summary>
public sealed class WarrantCautionLine
{
    public Guid Id { get; private set; }
    public Guid WarrantId { get; private set; }
    public Guid CautionId { get; private set; }

    private WarrantCautionLine() { } // EF

    internal WarrantCautionLine(Guid warrantId, Guid cautionId)
    {
        Id = Guid.NewGuid();
        WarrantId = warrantId;
        CautionId = cautionId;
    }
}
