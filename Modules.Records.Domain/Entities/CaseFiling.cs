using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>A charge on a filing, copied from the charge catalog when it was chosen, with the number of counts.</summary>
/// <param name="ChargeId">The catalog charge.</param>
/// <param name="OffenseName">The catalog literal at the time, e.g. "BURGLARY OF HABITATION".</param>
/// <param name="StatuteCitation">e.g. "PC 30.02(c)(2)". Null for an agency-defined charge without one.</param>
/// <param name="OffenseLevel">The level as printed, e.g. "Felony, 2nd degree". Null when the catalog has none.</param>
/// <param name="DpsOffenseCode">The 8-digit Texas DPS offense code, when the charge has one.</param>
public sealed record CaseFilingChargeDetails(
    Guid ChargeId,
    int Counts,
    string OffenseName,
    string? StatuteCitation,
    string? OffenseLevel,
    string? DpsOffenseCode);

/// <summary>An answer to one item of the agency's packet checklist.</summary>
/// <param name="ItemCode">Value of a <c>FilingChecklistItem</c> picklist item.</param>
/// <param name="Label">The item's label at the time, printed on the packet.</param>
/// <param name="Answer">One of <see cref="CaseFilings.ChecklistAnswers"/>.</param>
/// <param name="Note">e.g. "Lab request 26-1182, results expected in March".</param>
public sealed record CaseFilingChecklistDetails(string ItemCode, string Label, string Answer, string? Note);

/// <summary>What a filing asks for: the defendant, the office, custody at filing and the charges.</summary>
/// <param name="DefendantNameId">The defendant's Master Name Index entry. One defendant per filing.</param>
/// <param name="ArrestId">The arrest this filing is for, when there is one.</param>
/// <param name="ProsecutorOfficeId">A <c>ProsecutorOffice</c> picklist item of the agency.</param>
/// <param name="CustodyStatus">One of <see cref="CaseFilings.CustodyStatuses"/>.</param>
public sealed record CaseFilingDetails(
    Guid DefendantNameId,
    Guid? ArrestId,
    Guid ProsecutorOfficeId,
    string CustodyStatus,
    IReadOnlyList<CaseFilingChargeDetails> Charges);

/// <summary>
/// One item sent to the prosecutor: a narrative, an activity-log entry or a file, with a fingerprint of
/// its content when it was sent, so a later edit or strike shows it as changed since disclosure.
/// </summary>
public sealed record CaseDisclosedItemRef(string ItemType, Guid ItemId, string Fingerprint);

/// <summary>
/// The case sent to a prosecutor's office for a charging decision, for one defendant. A case can
/// be filed more than once: two defendants, two offices, or a refiling after the prosecutor sent
/// it back. Each filing records what was asked for (charges from the catalog, custody, the office),
/// what was sent (disclosures, each with its items and a stored copy of the packet) and what came
/// back (accepted with a cause number, returned for more work, declined with a coded reason).
/// <para>
/// Created through <see cref="Case.StartFiling"/> and stored as its own row with its own
/// concurrency token, like tasks. Filing it and recording the prosecutor's answer go through the
/// case (<see cref="Case.File"/>, <see cref="Case.RecordFilingDecision"/>), because they move the
/// case's status. Nothing is removed: a draft that is not needed is discarded and kept.
/// </para>
/// <para>
/// Under Texas law (Code of Criminal Procedure art. 2A.209) an agency filing a case with the
/// district, criminal district or county attorney also gives a written statement that everything
/// art. 39.14 requires to be disclosed has been disclosed, and discloses anything found later
/// promptly. The certification on <see cref="Case.File"/> and <see cref="Case.DiscloseToProsecutor"/>
/// is that statement.
/// </para>
/// </summary>
public sealed class CaseFiling : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxNoteLength = Case.MaxReasonLength;
    public const int MaxCaseNumberLength = 50;
    public const int MaxCodeLength = 50;
    public const int MaxCharges = 25;
    public const int MaxCounts = 99;
    public const int MaxChecklistItems = 50;
    public const int MaxChecklistNoteLength = 300;
    public const int MaxChargeTextLength = 200;
    public const int MaxFingerprintLength = 64;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>1, 2, 3 ... within the case, in the order the filings were started.</summary>
    public int Number { get; private set; }

    public Guid DefendantNameId { get; private set; }
    public Guid? ArrestId { get; private set; }
    public Guid ProsecutorOfficeId { get; private set; }
    public string CustodyStatus { get; private set; } = string.Empty;

    /// <summary>One of <see cref="CaseFilings.Statuses"/>.</summary>
    public string Status { get; private set; } = CaseFilings.Draft;

    /// <summary>The returned filing this one refiles, when it is a refiling.</summary>
    public Guid? RefilesFilingId { get; private set; }

    public DateTime DraftedAtUtc { get; private set; }
    public Guid DraftedByUserId { get; private set; }

    public DateTime? FiledAtUtc { get; private set; }
    public Guid? FiledByUserId { get; private set; }

    /// <summary>One of <see cref="CaseFilings.Methods"/>.</summary>
    public string? FilingMethod { get; private set; }

    /// <summary>The prosecutor's case or cause number, entered when known.</summary>
    public string? ProsecutorCaseNumber { get; private set; }

    public DateTime? DecidedAtUtc { get; private set; }
    public Guid? DecidedByUserId { get; private set; }

    /// <summary>For a declined filing, one of <see cref="CaseFilings.DeclineReasons"/>.</summary>
    public string? DeclineReason { get; private set; }

    /// <summary>The prosecutor's words: what to do for a returned filing, the explanation of a decline.</summary>
    public string? DecisionNote { get; private set; }

    public DateTime? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedByUserId { get; private set; }

    private readonly List<CaseFilingCharge> _charges = [];

    /// <summary>The charges as filed and, once accepted, as accepted. Both are kept: a reduced charge does not overwrite the one filed.</summary>
    public IReadOnlyList<CaseFilingCharge> Charges => _charges.AsReadOnly();

    public IEnumerable<CaseFilingCharge> FiledCharges => _charges.Where(c => c.Stage == CaseFilingCharge.AsFiled).OrderBy(c => c.Sequence);

    public IEnumerable<CaseFilingCharge> AcceptedCharges => _charges.Where(c => c.Stage == CaseFilingCharge.AsAccepted).OrderBy(c => c.Sequence);

    private readonly List<CaseFilingChecklistAnswer> _checklist = [];
    public IReadOnlyList<CaseFilingChecklistAnswer> Checklist => _checklist.AsReadOnly();

    private readonly List<CaseFilingDisclosure> _disclosures = [];

    /// <summary>What was sent and when: number 1 with the filing, then each supplemental disclosure.</summary>
    public IReadOnlyList<CaseFilingDisclosure> Disclosures => _disclosures.AsReadOnly();

    private readonly List<CaseFilingDisclosedItem> _disclosedItems = [];
    public IReadOnlyList<CaseFilingDisclosedItem> DisclosedItems => _disclosedItems.AsReadOnly();

    public bool IsDraft => Status == CaseFilings.Draft;

    /// <summary>Filed and waiting for the prosecutor's answer.</summary>
    public bool IsAwaitingDecision => Status == CaseFilings.Filed;

    /// <summary>A draft, or filed and waiting: either keeps the case from being suspended or closed.</summary>
    public bool IsOpen => IsDraft || IsAwaitingDecision;

    /// <summary>Filed or accepted: the prosecutor has the case, so the duty to disclose what turns up later applies.</summary>
    public bool TakesDisclosures => Status is CaseFilings.Filed or CaseFilings.Accepted;

    private CaseFiling() { } // EF Core materialization: must not raise events.

    internal CaseFiling(Case caseRecord, int number, CaseFilingDetails details, Guid? refilesFilingId, Guid byUserId, DateTime nowUtc)
    {
        if (number < 1)
            throw new DomainException("case.filing.number", "A filing number starts at 1.");

        Id              = Guid.NewGuid();
        JurisdictionId  = caseRecord.JurisdictionId;
        AgencyId        = caseRecord.AgencyId;
        CaseId          = caseRecord.Id;
        IncidentId      = caseRecord.IncidentId;
        Number          = number;
        RefilesFilingId = refilesFilingId;
        Status          = CaseFilings.Draft;
        DraftedAtUtc    = nowUtc;
        DraftedByUserId = byUserId;

        ApplyDetails(details);

        AddDomainEvent(new CaseFilingDraftedDomainEvent(CaseId, IncidentId, Id, Number, ProsecutorOfficeId, refilesFilingId, byUserId));
    }

    /// <summary>
    /// Moves the defendant link from one Master Name Index entry to another (a merge, an unmerge
    /// or a relink), whatever the filing's status. A packet already stored keeps the defendant as
    /// it was printed.
    /// </summary>
    public void MoveDefendantLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        NameLinkRules.EnsureMove(DefendantNameId, fromNameId, toNameId, "filing");

        DefendantNameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.CaseFiling, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    /// <summary>Changes the defendant, office, custody or charges of a draft.</summary>
    public void UpdateDraft(CaseFilingDetails details, Guid byUserId, DateTime nowUtc)
    {
        EnsureDraft("changed");
        ApplyDetails(details);
        AddDomainEvent(new CaseFilingChangedDomainEvent(CaseId, IncidentId, Id, byUserId));
    }

    /// <summary>
    /// Records how each item of the agency's packet checklist is answered: included, pending (to
    /// follow) or not applicable. Replaces the earlier answers; an item not given is not answered.
    /// </summary>
    public void AnswerChecklist(IReadOnlyCollection<CaseFilingChecklistDetails> answers, Guid byUserId, DateTime nowUtc)
    {
        EnsureDraft("changed");
        ArgumentNullException.ThrowIfNull(answers);

        if (answers.Count > MaxChecklistItems)
            throw new DomainException("case.filing.checklist-size", $"A checklist has at most {MaxChecklistItems} items.");

        var rows = new List<CaseFilingChecklistAnswer>();
        foreach (var answer in answers)
        {
            var code = answer.ItemCode?.Trim();
            if (string.IsNullOrEmpty(code) || code.Length > MaxCodeLength)
                throw new DomainException("case.filing.checklist-item", "Each checklist answer needs its item.");
            if (rows.Any(r => r.ItemCode == code))
                throw new DomainException("case.filing.checklist-duplicate", "Each checklist item is answered once.");
            if (!CaseFilings.IsChecklistAnswer(answer.Answer))
                throw new DomainException("case.filing.checklist-answer", "Answer each checklist item: included, pending or not applicable.");

            var label = string.IsNullOrWhiteSpace(answer.Label) ? code : answer.Label.Trim();
            if (label.Length > MaxChargeTextLength)
                label = label[..MaxChargeTextLength];

            var note = string.IsNullOrWhiteSpace(answer.Note) ? null : answer.Note.Trim();
            if (note is { Length: > MaxChecklistNoteLength })
                throw new DomainException(
                    "case.filing.checklist-note",
                    $"Keep each checklist note under {MaxChecklistNoteLength} characters.");

            rows.Add(new CaseFilingChecklistAnswer(Id, rows.Count + 1, code, label, answer.Answer, note));
        }

        _checklist.Clear();
        _checklist.AddRange(rows);
        AddDomainEvent(new CaseFilingChangedDomainEvent(CaseId, IncidentId, Id, byUserId));
    }

    /// <summary>Checklist items still not answered.</summary>
    public IEnumerable<CaseFilingChecklistAnswer> UnansweredChecklistItems
        => _checklist.Where(a => a.Answer == CaseFilings.ChecklistMissing);

    /// <summary>A draft that will not be filed. It stays on the case, marked discarded.</summary>
    public void Discard(Guid byUserId, DateTime nowUtc)
    {
        EnsureDraft("discarded");
        Status            = CaseFilings.Discarded;
        DiscardedAtUtc    = nowUtc;
        DiscardedByUserId = byUserId;
        AddDomainEvent(new CaseFilingDiscardedDomainEvent(CaseId, IncidentId, Id, byUserId));
    }

    /// <summary>Records or corrects the prosecutor's case or cause number on a filing that has gone to them.</summary>
    public void SetProsecutorCaseNumber(string? caseNumber, Guid byUserId, DateTime nowUtc)
    {
        if (IsDraft || Status == CaseFilings.Discarded)
            throw new DomainException("case.filing.not-filed", "Only a filed case has a prosecutor's case number.");

        var value = NormalizeCaseNumber(caseNumber);
        if (value == ProsecutorCaseNumber)
            return;

        ProsecutorCaseNumber = value;
        AddDomainEvent(new CaseFilingChangedDomainEvent(CaseId, IncidentId, Id, byUserId));
    }

    /// <summary>
    /// The disclosure in which <paramref name="itemType"/> <paramref name="itemId"/> was last sent,
    /// and whether it was the same content as <paramref name="fingerprint"/>; null when never sent.
    /// </summary>
    public (CaseFilingDisclosure Disclosure, bool Unchanged)? LastDisclosureOf(string itemType, Guid itemId, string fingerprint)
    {
        var item = _disclosedItems
            .Where(i => i.ItemType == itemType && i.ItemId == itemId)
            .MaxBy(i => i.DisclosureNumber);
        if (item is null)
            return null;

        var disclosure = _disclosures.First(d => d.Number == item.DisclosureNumber);
        return (disclosure, item.Fingerprint == fingerprint);
    }

    internal CaseFilingDisclosure MarkFiled(
        string method,
        string? prosecutorCaseNumber,
        IReadOnlyCollection<CaseDisclosedItemRef> items,
        bool checklistBlocks,
        Guid byUserId,
        DateTime nowUtc)
    {
        EnsureDraft("filed");

        if (!CaseFilings.IsMethod(method))
            throw new DomainException("case.filing.method", "Say how the case was sent to the prosecutor.");

        if (!_charges.Any(c => c.Stage == CaseFilingCharge.AsFiled))
            throw new DomainException("case.filing.charges", "Add at least one charge from the charge catalog.");

        if (checklistBlocks && UnansweredChecklistItems.Any())
            throw new DomainException(
                "case.filing.checklist",
                "Answer every item on the packet checklist (included, pending or not applicable) before filing.");

        if (items.Count == 0)
            throw new DomainException("case.filing.nothing", "A filing sends at least the incident report.");

        Status               = CaseFilings.Filed;
        FiledAtUtc           = nowUtc;
        FiledByUserId        = byUserId;
        FilingMethod         = method;
        ProsecutorCaseNumber = NormalizeCaseNumber(prosecutorCaseNumber);

        var disclosure = AddDisclosure(items, byUserId, nowUtc);
        AddDomainEvent(new CaseFiledDomainEvent(
            CaseId, IncidentId, Id, Number, ProsecutorOfficeId, CustodyStatus, method,
            FiledCharges.Count(), items.Count, byUserId));
        return disclosure;
    }

    internal CaseFilingDisclosure DiscloseMore(IReadOnlyCollection<CaseDisclosedItemRef> items, Guid byUserId, DateTime nowUtc)
    {
        if (!TakesDisclosures)
            throw new DomainException(
                "case.filing.disclose-status",
                "Only a filing the prosecutor has, filed or accepted, takes a supplemental disclosure.");

        if (items.Count == 0)
            throw new DomainException("case.filing.disclose-nothing", "Choose what to disclose.");

        var disclosure = AddDisclosure(items, byUserId, nowUtc);
        AddDomainEvent(new CaseFilingDisclosedDomainEvent(CaseId, IncidentId, Id, disclosure.Number, items.Count, byUserId));
        return disclosure;
    }

    internal void Decide(
        string decision,
        string? declineReason,
        string? note,
        string? prosecutorCaseNumber,
        IReadOnlyList<CaseFilingChargeDetails>? acceptedCharges,
        Guid byUserId,
        DateTime nowUtc)
    {
        if (!IsAwaitingDecision)
            throw new DomainException(
                "case.filing.not-awaiting",
                IsDraft
                    ? "This filing hasn't been sent to the prosecutor yet."
                    : "The prosecutor's decision on this filing is already recorded.");

        if (!CaseFilings.IsDecision(decision))
            throw new DomainException("case.filing.decision", "Choose what the prosecutor decided.");

        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (text is { Length: > MaxNoteLength })
            throw new DomainException("case.filing.note-length", $"Keep the note under {MaxNoteLength} characters.");

        string? reason = null;
        switch (decision)
        {
            case CaseFilings.Declined:
                if (!CaseFilings.IsDeclineReason(declineReason))
                    throw new DomainException("case.filing.decline-reason", "Choose why the prosecutor declined.");
                reason = declineReason;
                break;
            case CaseFilings.Returned:
                if (text is null)
                    throw new DomainException("case.filing.return-note", "Say what the prosecutor asked for.");
                break;
            case CaseFilings.Accepted:
                // Null means "as filed". An empty list is not an acceptance of nothing: refuse it
                // rather than record charges the prosecutor did not take.
                if (acceptedCharges is { Count: 0 })
                    throw new DomainException("case.filing.accepted-charges", "Keep or add at least one charge the prosecutor accepted.");
                var accepted = acceptedCharges ?? FiledCharges.Select(c => c.ToDetails()).ToList();
                AddCharges(accepted, CaseFilingCharge.AsAccepted);
                break;
        }

        Status          = decision;
        DecidedAtUtc    = nowUtc;
        DecidedByUserId = byUserId;
        DeclineReason   = reason;
        DecisionNote    = text;
        if (prosecutorCaseNumber is not null)
            ProsecutorCaseNumber = NormalizeCaseNumber(prosecutorCaseNumber);

        AddDomainEvent(new CaseFilingDecidedDomainEvent(CaseId, IncidentId, Id, decision, reason, byUserId));
    }

    /// <summary>
    /// Records that a copy of the packet was generated and handed out. The export is its own row,
    /// which the caller adds to the context; its event is the audit entry for the dissemination.
    /// </summary>
    /// <param name="disclosureNumber">The stored packet sent with that disclosure; null for a preview of a draft.</param>
    /// <param name="fileCount">How many of the case's files went along with it (roadmap 1.8, D26); null for the packet alone.</param>
    public CaseFilingExport RecordExport(int? disclosureNumber, Guid byUserId, DateTime nowUtc, int? fileCount = null)
    {
        if (Status == CaseFilings.Discarded)
            throw new DomainException("case.filing.discarded", "A discarded draft has no packet.");
        if (disclosureNumber is { } n && _disclosures.All(d => d.Number != n))
            throw new DomainException("case.filing.no-disclosure", "That disclosure isn't on this filing.");
        if (disclosureNumber is null && !IsDraft)
            throw new DomainException("case.filing.preview-filed", "A filed case's packet is the copy that was sent. Choose which disclosure.");

        // A draft has sent nothing, so there are no files of a disclosure to hand out.
        if (fileCount is not null && disclosureNumber is null)
            throw new DomainException("case.filing.preview-files", "A draft's files go along once it is filed.");

        return new CaseFilingExport(this, disclosureNumber, byUserId, nowUtc, fileCount);
    }

    /// <summary>
    /// Stores the packet exactly as it was sent with disclosure <paramref name="disclosureNumber"/>.
    /// The packet is its own row, which the caller adds to the context.
    /// </summary>
    public CaseFilingPacket StorePacket(int disclosureNumber, string content, DateTime nowUtc)
        => new(this, disclosureNumber, content, nowUtc);

    private CaseFilingDisclosure AddDisclosure(IReadOnlyCollection<CaseDisclosedItemRef> items, Guid byUserId, DateTime nowUtc)
    {
        var number = _disclosures.Count + 1;
        var disclosure = new CaseFilingDisclosure(Id, number, nowUtc, byUserId, items.Count);
        _disclosures.Add(disclosure);

        var seen = new HashSet<(string, Guid)>();
        foreach (var item in items)
        {
            if (!CaseFilings.ItemTypes.Contains(item.ItemType))
                throw new DomainException("case.filing.item-type", "Only narratives, activity-log entries and files are disclosed here.");
            if (item.ItemId == Guid.Empty || string.IsNullOrWhiteSpace(item.Fingerprint) || item.Fingerprint.Length > MaxFingerprintLength)
                throw new DomainException("case.filing.item", "Each disclosed item needs its id and content fingerprint.");
            if (!seen.Add((item.ItemType, item.ItemId)))
                continue;

            _disclosedItems.Add(new CaseFilingDisclosedItem(Id, number, item.ItemType, item.ItemId, item.Fingerprint));
        }

        return disclosure;
    }

    private void ApplyDetails(CaseFilingDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);

        if (details.DefendantNameId == Guid.Empty)
            throw new DomainException("case.filing.defendant", "Choose the defendant.");
        if (details.ProsecutorOfficeId == Guid.Empty)
            throw new DomainException("case.filing.office", "Choose the prosecutor's office.");
        if (!CaseFilings.IsCustodyStatus(details.CustodyStatus))
            throw new DomainException("case.filing.custody", "Say whether the defendant is in custody.");
        if (details.Charges is not { Count: > 0 })
            throw new DomainException("case.filing.charges", "Add at least one charge from the charge catalog.");
        if (details.Charges.Count > MaxCharges)
            throw new DomainException("case.filing.charges-count", $"A filing has at most {MaxCharges} charges.");

        DefendantNameId    = details.DefendantNameId;
        ArrestId           = details.ArrestId == Guid.Empty ? null : details.ArrestId;
        ProsecutorOfficeId = details.ProsecutorOfficeId;
        CustodyStatus      = details.CustodyStatus;

        _charges.RemoveAll(c => c.Stage == CaseFilingCharge.AsFiled);
        AddCharges(details.Charges, CaseFilingCharge.AsFiled);
    }

    private void AddCharges(IReadOnlyList<CaseFilingChargeDetails> charges, string stage)
    {
        if (charges.Select(c => c.ChargeId).Distinct().Count() != charges.Count)
            throw new DomainException("case.filing.charge-duplicate", "List each charge once and give the number of counts.");

        var sequence = 0;
        foreach (var charge in charges)
        {
            if (charge.ChargeId == Guid.Empty || string.IsNullOrWhiteSpace(charge.OffenseName))
                throw new DomainException("case.filing.charge", "Choose each charge from the charge catalog.");
            if (charge.Counts is < 1 or > MaxCounts)
                throw new DomainException("case.filing.counts", $"Each charge has from 1 to {MaxCounts} counts.");

            _charges.Add(new CaseFilingCharge(Id, stage, ++sequence, charge));
        }
    }

    private void EnsureDraft(string action)
    {
        if (!IsDraft)
            throw new DomainException(
                "case.filing.not-draft",
                Status == CaseFilings.Discarded
                    ? $"This draft was discarded and can't be {action}."
                    : $"This filing has gone to the prosecutor and can't be {action}. Disclose new material or refile instead.");
    }

    private static string? NormalizeCaseNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        if (text.Length > MaxCaseNumberLength)
            throw new DomainException(
                "case.filing.case-number",
                $"The prosecutor's case number must not exceed {MaxCaseNumberLength} characters.");
        return text;
    }
}

/// <summary>A charge on a filing: as filed, or as the prosecutor accepted it. Copied from the catalog when chosen.</summary>
public sealed class CaseFilingCharge
{
    public const string AsFiled = "Filed";
    public const string AsAccepted = "Accepted";

    public Guid Id { get; private set; }
    public Guid FilingId { get; private set; }

    /// <summary><see cref="AsFiled"/> or <see cref="AsAccepted"/>.</summary>
    public string Stage { get; private set; } = AsFiled;

    public int Sequence { get; private set; }
    public Guid ChargeId { get; private set; }
    public int Counts { get; private set; }
    public string OffenseName { get; private set; } = string.Empty;
    public string? StatuteCitation { get; private set; }
    public string? OffenseLevel { get; private set; }
    public string? DpsOffenseCode { get; private set; }

    private CaseFilingCharge() { }

    internal CaseFilingCharge(Guid filingId, string stage, int sequence, CaseFilingChargeDetails details)
    {
        Id              = Guid.NewGuid();
        FilingId        = filingId;
        Stage           = stage;
        Sequence        = sequence;
        ChargeId        = details.ChargeId;
        Counts          = details.Counts;
        OffenseName     = Trim(details.OffenseName)!;
        StatuteCitation = Trim(details.StatuteCitation);
        OffenseLevel    = Trim(details.OffenseLevel);
        DpsOffenseCode  = Trim(details.DpsOffenseCode);
    }

    public CaseFilingChargeDetails ToDetails() => new(ChargeId, Counts, OffenseName, StatuteCitation, OffenseLevel, DpsOffenseCode);

    private static string? Trim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        return text.Length > CaseFiling.MaxChargeTextLength ? text[..CaseFiling.MaxChargeTextLength] : text;
    }
}

/// <summary>How one item of the agency's packet checklist was answered on a filing.</summary>
public sealed class CaseFilingChecklistAnswer
{
    public Guid Id { get; private set; }
    public Guid FilingId { get; private set; }
    public int Sequence { get; private set; }

    /// <summary>Value of the <c>FilingChecklistItem</c> picklist item.</summary>
    public string ItemCode { get; private set; } = string.Empty;

    /// <summary>The item's label when answered, so the packet reads the same after the picklist changes.</summary>
    public string Label { get; private set; } = string.Empty;

    /// <summary>One of <see cref="CaseFilings.ChecklistAnswers"/>.</summary>
    public string Answer { get; private set; } = CaseFilings.ChecklistMissing;

    public string? Note { get; private set; }

    private CaseFilingChecklistAnswer() { }

    internal CaseFilingChecklistAnswer(Guid filingId, int sequence, string itemCode, string label, string answer, string? note)
    {
        Id       = Guid.NewGuid();
        FilingId = filingId;
        Sequence = sequence;
        ItemCode = itemCode;
        Label    = label;
        Answer   = answer;
        Note     = note;
    }
}

/// <summary>
/// One sending of material to the prosecutor on a filing: number 1 goes with the filing, later ones
/// are supplemental. The officer who sent the first certified that everything required to be disclosed
/// was, but for what its packet says is not in it. What was in it is <see cref="CaseFiling.DisclosedItems"/> with this number, and the packet
/// as sent is a <see cref="CaseFilingPacket"/>.
/// </summary>
public sealed class CaseFilingDisclosure
{
    public Guid Id { get; private set; }
    public Guid FilingId { get; private set; }

    /// <summary>1 with the filing, then 2, 3 ... for each supplemental disclosure.</summary>
    public int Number { get; private set; }

    public DateTime DisclosedAtUtc { get; private set; }

    /// <summary>The agency employee with knowledge of the case who certified the disclosure.</summary>
    public Guid CertifiedByUserId { get; private set; }

    public int ItemCount { get; private set; }

    public bool IsSupplemental => Number > 1;

    private CaseFilingDisclosure() { }

    internal CaseFilingDisclosure(Guid filingId, int number, DateTime disclosedAtUtc, Guid certifiedByUserId, int itemCount)
    {
        Id                = Guid.NewGuid();
        FilingId          = filingId;
        Number            = number;
        DisclosedAtUtc    = disclosedAtUtc;
        CertifiedByUserId = certifiedByUserId;
        ItemCount         = itemCount;
    }
}

/// <summary>One narrative, activity-log entry or file sent in a disclosure, with a fingerprint of its content then.</summary>
public sealed class CaseFilingDisclosedItem
{
    public Guid Id { get; private set; }
    public Guid FilingId { get; private set; }
    public int DisclosureNumber { get; private set; }

    /// <summary>One of <see cref="CaseFilings.ItemTypes"/>.</summary>
    public string ItemType { get; private set; } = string.Empty;

    public Guid ItemId { get; private set; }

    /// <summary>A hash of the item's content when sent; a different one now means it changed since.</summary>
    public string Fingerprint { get; private set; } = string.Empty;

    private CaseFilingDisclosedItem() { }

    internal CaseFilingDisclosedItem(Guid filingId, int disclosureNumber, string itemType, Guid itemId, string fingerprint)
    {
        Id               = Guid.NewGuid();
        FilingId         = filingId;
        DisclosureNumber = disclosureNumber;
        ItemType         = itemType;
        ItemId           = itemId;
        Fingerprint      = fingerprint;
    }
}

/// <summary>
/// The packet exactly as it was sent with one disclosure: the cover sheet, charges, persons, the
/// report and supplements, the list of files, the activity log, the checklist and the disclosure statement, stored as
/// a document so a later question about what the prosecutor received can be answered from it. The
/// PDF is drawn from this copy every time, never from the record as it is now.
/// </summary>
public sealed class CaseFilingPacket : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid FilingId { get; private set; }
    public int DisclosureNumber { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>The packet's content, serialized by the application layer.</summary>
    public string Content { get; private set; } = string.Empty;

    private CaseFilingPacket() { }

    internal CaseFilingPacket(CaseFiling filing, int disclosureNumber, string content, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(filing);
        if (filing.Disclosures.All(d => d.Number != disclosureNumber))
            throw new DomainException("case.filing.no-disclosure", "That disclosure isn't on this filing.");
        if (string.IsNullOrWhiteSpace(content))
            throw new DomainException("case.filing.packet-empty", "A packet has content.");

        Id               = Guid.NewGuid();
        JurisdictionId   = filing.JurisdictionId;
        AgencyId         = filing.AgencyId;
        CaseId           = filing.CaseId;
        FilingId         = filing.Id;
        DisclosureNumber = disclosureNumber;
        CreatedAtUtc     = nowUtc;
        Content          = content;
    }
}

/// <summary>
/// A copy of a filing packet that was generated and handed out. Packets carry criminal justice
/// information, so each one is recorded (who, when, which filing and disclosure) and its event
/// writes the audit entry.
/// </summary>
public sealed class CaseFilingExport : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid FilingId { get; private set; }

    /// <summary>The disclosure whose stored packet was exported; null for a preview of a draft.</summary>
    public int? DisclosureNumber { get; private set; }

    public Guid ExportedByUserId { get; private set; }
    public DateTime ExportedAtUtc { get; private set; }

    private CaseFilingExport() { } // EF Core materialization: must not raise events.

    internal CaseFilingExport(CaseFiling filing, int? disclosureNumber, Guid byUserId, DateTime nowUtc, int? fileCount)
    {
        Id               = Guid.NewGuid();
        JurisdictionId   = filing.JurisdictionId;
        AgencyId         = filing.AgencyId;
        CaseId           = filing.CaseId;
        IncidentId       = filing.IncidentId;
        FilingId         = filing.Id;
        DisclosureNumber = disclosureNumber;
        ExportedByUserId = byUserId;
        ExportedAtUtc    = nowUtc;

        AddDomainEvent(new CaseFilingPacketExportedDomainEvent(CaseId, IncidentId, FilingId, filing.Number, disclosureNumber, byUserId, fileCount));
    }
}
