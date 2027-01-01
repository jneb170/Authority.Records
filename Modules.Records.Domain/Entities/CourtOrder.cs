using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The order as the court wrote it (decision D4). The subject's driver licence and social security numbers are on the
/// paper and are not stored here: the clerk searches the name index with them.
/// </summary>
/// <param name="Authority">For a generic kind: the law the order itself cites.</param>
/// <param name="ReturnOnly">The order was entered under a provision that does not allow obliteration (D14).</param>
public sealed record CourtOrderDetails(
    string? Court, string? CauseNumber, string? County, DateOnly? SignedOn, DateOnly? FinalOn,
    string SubjectName, DateOnly? SubjectDateOfBirth, string? Authority, bool ReturnOnly);

/// <summary>When and how the order arrived (decision D5). The statutory dates run from <paramref name="ReceivedOn"/>.</summary>
/// <param name="From">One of <see cref="CourtOrders.Senders"/>.</param>
/// <param name="By">One of <see cref="CourtOrders.Methods"/>.</param>
public sealed record CourtOrderReceipt(DateOnly ReceivedOn, string From, string By);

/// <summary>One matter as the order lists it: an arrest, or an instance of conduct (decision D4).</summary>
public sealed record CourtOrderMatterDetails(
    string Description, DateOnly? ArrestOrConductOn, DateOnly? OffenseOn, string? CaseNumber, string? ArrestingAgency,
    string? StateTrackingNumber);

/// <summary>A matter an order lists. Typed from the order; nothing matches on it by itself.</summary>
public sealed class CourtOrderMatter
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public DateOnly? ArrestOrConductOn { get; private set; }
    public DateOnly? OffenseOn { get; private set; }
    public string? CaseNumber { get; private set; }
    public string? ArrestingAgency { get; private set; }

    /// <summary>The number the state repository gave the arrest (Texas: the DPS incident number, art. 66.251(b)(1)).</summary>
    public string? StateTrackingNumber { get; private set; }

    private CourtOrderMatter() { }

    internal CourtOrderMatter(Guid orderId, CourtOrderMatterDetails details)
    {
        Id = Guid.NewGuid();
        OrderId = orderId;
        Description = details.Description;
        ArrestOrConductOn = details.ArrestOrConductOn;
        OffenseOn = details.OffenseOn;
        CaseNumber = details.CaseNumber;
        ArrestingAgency = details.ArrestingAgency;
        StateTrackingNumber = details.StateTrackingNumber;
    }
}

/// <summary>One of the person's entries on a report that stays, which its line takes off it (<see cref="CourtOrders.NeedsInvolvements"/>).</summary>
public sealed class CourtOrderLineInvolvement
{
    public Guid LineId { get; private set; }

    /// <summary>The involvement. Its row is gone once the order is carried out, and nothing points at it then.</summary>
    public Guid InvolvementId { get; private set; }

    private CourtOrderLineInvolvement() { }

    internal CourtOrderLineInvolvement(Guid lineId, Guid involvementId) => (LineId, InvolvementId) = (lineId, involvementId);
}

/// <summary>What a line of a mistaken identity says besides whom it concerns (D17).</summary>
/// <param name="Basis">One of <see cref="CourtOrders.IdentityBases"/>.</param>
/// <param name="SubstituteNameId">Who was really arrested or cited, or should have been; null when nobody knows.</param>
/// <param name="ProtectionOrderNamedWrongPerson">Of an arrest: whether the protection order that arose from it named the wrong person too.</param>
public sealed record CourtOrderIdentity(string? Basis, Guid? SubstituteNameId = null, bool? ProtectionOrderNamedWrongPerson = null);

/// <summary>What was decided about one detail learned from a record (D17), and which content of it was read.</summary>
/// <param name="Decision">One of <see cref="CourtOrders.RowDecisions"/>.</param>
public sealed record CourtOrderRowChoice(Guid RowId, string Digest, string Decision);

/// <summary>
/// The decision about one detail of a name record, or one vehicle link, that was learned from the line's record and stands on the name
/// record of somebody other than the wrongly named person (D17). It holds for the content that was read, whose digest it keeps: a row
/// that was changed or moved since is undecided again.
/// </summary>
public sealed class CourtOrderLineRowDecision
{
    public Guid LineId { get; private set; }

    /// <summary>The row, in whichever table of name details or vehicle links: only its own id is kept.</summary>
    public Guid RowId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.RowDecisions"/>.</summary>
    public string Decision { get; private set; } = string.Empty;

    public string Digest { get; private set; } = string.Empty;

    private CourtOrderLineRowDecision() { }

    internal CourtOrderLineRowDecision(Guid lineId, Guid rowId) => (LineId, RowId) = (lineId, rowId);

    internal bool Decide(string decision, string digest)
    {
        if (Decision == decision && Digest == digest)
            return false;
        (Decision, Digest) = (decision, digest);
        return true;
    }
}

/// <summary>What a custodian of records decided about one field of a name on a record that is to be sealed (B7), and which content of it was read.</summary>
/// <param name="Field">One of <see cref="CourtOrders.NameFields"/>.</param>
/// <param name="Clear">True to empty the field when the order is carried out, false to keep it.</param>
public sealed record CourtOrderNameFieldChoice(Guid NameId, string Field, string Digest, bool Clear);

/// <summary>
/// One field of a name record itself (its FBI number, its local number, its fingerprint classification, its method of operation) on a line that seals a
/// record the name is on (B7). Until the order is carried out it is the decision to clear or to keep, for the content that was read, whose digest it
/// holds: a field changed since is undecided again. Once it is carried out only the cleared ones are left, each with what it held, so that a lift can put
/// it back. The order is a custodian's alone by then (D21), and the line keeps it until the lift, or until another order removes its record (B11 (4)).
/// The decision covers what the field held before as well (roadmap 1.29, D16): those values stay in the name's history, closed by the line
/// (<see cref="Common.History.IndexFact.ClosedByOrderLineId"/>), and the line names the field for them also where it was empty and kept nothing.
/// </summary>
public sealed class CourtOrderLineNameField
{
    public Guid LineId { get; private set; }
    public Guid NameId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.NameFields"/>.</summary>
    public string Field { get; private set; } = string.Empty;

    public bool Clear { get; private set; }

    /// <summary>Of the content the decision was made on; empty once the order is carried out (a short value's digest can be guessed).</summary>
    public string Digest { get; private set; } = string.Empty;

    /// <summary>What the field held when the seal emptied it; null before that, and where only past values of it were closed.</summary>
    public string? Kept { get; private set; }

    private CourtOrderLineNameField() { }

    internal CourtOrderLineNameField(Guid lineId, Guid nameId, string field) => (LineId, NameId, Field) = (lineId, nameId, field);

    internal bool Decide(bool clear, string digest)
    {
        if (Clear == clear && Digest == digest)
            return false;
        (Clear, Digest) = (clear, digest);
        return true;
    }

    internal void Cleared(string? value) => (Kept, Digest) = (value, string.Empty);
}

/// <summary>
/// One record a person decided the order covers, and what is to happen to it (decisions D8, D11). Carrying the order out
/// is the carrying out of its lines; nothing happens to a record that is not on one.
/// </summary>
public sealed class CourtOrderScopeLine
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.RecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>The record's number when it was added, for the two people who check the scope against the paper.</summary>
    public long? RecordNumber { get; private set; }

    /// <summary>One of <see cref="CourtOrders.Dispositions"/> that the order's effect allows on the record type.</summary>
    public string Disposition { get; private set; } = string.Empty;

    /// <summary>The person the line concerns, where the record stays and holds other people (<see cref="CourtOrders.NeedsPerson"/>).</summary>
    public Guid? PersonNameId { get; private set; }

    private readonly List<CourtOrderLineInvolvement> _involvements = [];

    /// <summary>For <see cref="CourtOrders.ReIdentify"/>: how the person came to be named on the record, one of <see cref="CourtOrders.IdentityBases"/>.</summary>
    public string? IdentityBasis { get; private set; }

    /// <summary>
    /// For <see cref="CourtOrders.ReIdentify"/>: the name record of whoever was really arrested or cited, who takes the person's place on the
    /// record. Null when nobody knows: the place is then left empty.
    /// </summary>
    public Guid? SubstituteNameId { get; private set; }

    /// <summary>
    /// For <see cref="CourtOrders.ReIdentify"/> on an arrest: true when the clerk says that a protection order which arose from it named the
    /// wrong person too, so that it no longer points at the arrest. It is the court's order, so left unsaid nothing of it changes.
    /// </summary>
    public bool? ProtectionOrderNamedWrongPerson { get; private set; }

    private readonly List<CourtOrderLineRowDecision> _rowDecisions = [];

    /// <summary>For <see cref="CourtOrders.ReIdentify"/>: what was decided about each detail learned from the record that is on somebody else's name record.</summary>
    public IReadOnlyList<CourtOrderLineRowDecision> RowDecisions => _rowDecisions.AsReadOnly();

    private readonly List<CourtOrderLineNameField> _nameFields = [];

    /// <summary>
    /// For a line that seals: what a custodian decided of the fields of the names on its record that say by themselves that the person was booked (B7),
    /// and, once it is carried out, what the cleared ones held.
    /// </summary>
    public IReadOnlyList<CourtOrderLineNameField> NameFields => _nameFields.AsReadOnly();

    /// <summary>For an incident the person is taken out of: which of their entries on it go (<see cref="CourtOrders.NeedsInvolvements"/>). Empty otherwise.</summary>
    public IReadOnlyList<CourtOrderLineInvolvement> Involvements => _involvements.AsReadOnly();

    /// <summary>
    /// The order's retention clause, why the record is exempt, or why removing it is impracticable (what the notice to the
    /// court says), as the disposition asks (<see cref="CourtOrders.NeedsNote"/>). Never in an event.
    /// </summary>
    public string? Note { get; private set; }

    /// <summary>
    /// The adviser's instruction, where the line needs one whatever its disposition (D12: a known juvenile's record under a
    /// kind whose law does not reach one; D14: removing whole a report that concerns someone else, or a record that is not
    /// the person's). A field of its own, so a retained or obliterated line's note never stands for it (the owner, 6
    /// December 2026). The agency's, not the court's: never in an event, nor in the notice to the court.
    /// </summary>
    public string? Instruction { get; private set; }

    /// <summary>For <see cref="CourtOrders.Retain"/>: true when the retained record is closed to ordinary use (D16); null otherwise.</summary>
    public bool? RetainClosed { get; private set; }

    public Guid AddedByUserId { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    /// <summary>
    /// When the line was carried out: its record is gone, or the person is out of it, or it is marked, or it was left alone because the order keeps it in
    /// ordinary use. Every line of an order is done together (D31).
    /// </summary>
    public DateTime? DoneAtUtc { get; private set; }

    /// <summary>
    /// The entry of the carried-out journal (D29) that says which rows went with this line, or that its record was marked. The journal is written before the
    /// records are deleted for good, so only the entry named here was carried out: another entry of the same line was left by
    /// an attempt that was rolled back, and nothing it names may be deleted on its word.
    /// </summary>
    public Guid? JournalEntryId { get; private set; }

    /// <summary>
    /// For a line whose record was removed: the record was restricted or deleted then, so not everyone who reads that kind of
    /// record could open it. It can no longer be asked, and the line, with the copies that left, must stay closed to them (D8).
    /// Known before the record goes when a restored backup's order is removed again a part at a time: what goes first can be
    /// what said so.
    /// </summary>
    public bool WasRestricted { get; private set; }

    /// <summary>
    /// The record was under a court's seal when the line was carried out: sealed before, by another order, or by this line. Like
    /// <see cref="WasRestricted"/> it can no longer be asked once the record is gone, and no permission for a category opens a seal: such a line is a
    /// custodian's of records to read (D18).
    /// </summary>
    public bool WasSealed { get; private set; }

    /// <summary>
    /// For a record retained and closed (D16): what lifts the retention, as typed from the order or the law it cites (Texas: the person is again arrested
    /// or charged for the same transaction, Code of Criminal Procedure art. 55A.302(d)(1)). Kept when the line ends as lifted. Never in an event.
    /// </summary>
    public string? LiftCondition { get; private set; }

    /// <summary>
    /// For a record retained and closed: the day a custodian of records looks at the line again (B3), from the order's clause, on the agency's calendar.
    /// Null where the clause gives none (<see cref="NoReviewDate"/>), before anybody said, and once the line has ended.
    /// </summary>
    public DateOnly? ReviewOn { get; private set; }

    /// <summary>For a record retained and closed: somebody read the clause and it gives no day to look again (B3).</summary>
    public bool NoReviewDate { get; private set; }

    /// <summary>The ending that was asked for and waits for a second person (D16, D32): one of <see cref="CourtOrders.RetainedLineEndings"/>. Null when none waits.</summary>
    public string? EndAskedAs { get; private set; }

    /// <summary>
    /// What was typed for the ending: the new arrest or charge, or the later order. It cites that and names nobody. Kept once the line has ended as lifted,
    /// because the record lives on in ordinary use (D16). Never in an event.
    /// </summary>
    public string? EndAuthority { get; private set; }

    public Guid? EndAskedByUserId { get; private set; }
    public DateTime? EndAskedAtUtc { get; private set; }

    /// <summary>How the retained line ended: one of <see cref="CourtOrders.RetainedLineEndings"/>. Null while it is in force.</summary>
    public string? EndedAs { get; private set; }

    public DateTime? EndedAtUtc { get; private set; }
    public Guid? EndedByUserId { get; private set; }

    /// <summary>
    /// The entry of the carried-out journal (D29) that says the line ended. Set while the line has not ended only after a restored backup lost its ending
    /// (B6): the check takes no seal off, and a custodian of records ends the line again (<see cref="IsEndToRepeat"/>).
    /// </summary>
    public Guid? EndJournalEntryId { get; private set; }

    /// <summary>The order lets the agency keep the record, closed to ordinary use (D16).</summary>
    public bool IsRetainedClosed => Disposition == CourtOrders.Retain && RetainClosed == true;

    /// <summary>Carrying the line out seals its record: a line of an order that seals, or a record retained and closed inside an order to destroy (D16, D18).</summary>
    public bool Seals => Disposition == CourtOrders.Seal || IsRetainedClosed;

    /// <summary>A record retained and closed whose line was carried out and has not ended: the line keeps the seal on its record (B11).</summary>
    public bool KeepsClosed => IsRetainedClosed && DoneAtUtc is not null && EndedAtUtc is null;

    /// <summary>Another order removed the record: the line says nothing any more but which kind of record it was, by its internal id (B11 (4)).</summary>
    public bool IsEndedAsRemoved => EndedAs == CourtOrders.EndedAsRemoved;

    /// <summary>
    /// What a later order did to the order's person on this record (PR 10c): <see cref="CourtOrders.PersonIsOut"/>, <see cref="CourtOrders.PersonInDoubt"/>, or
    /// null while nothing is known to have changed. The record stays, and so does the line's mark or seal on it.
    /// </summary>
    public string? PersonGone { get; private set; }

    /// <summary>The person the order is about is not on the record any more: a later order took them out of it, or their name record is gone.</summary>
    public bool IsPersonOut => PersonGone == CourtOrders.PersonIsOut;

    /// <summary>A later order took somebody out of the record who may be the person the order is about. Somebody has to look.</summary>
    public bool IsPersonInDoubt => PersonGone == CourtOrders.PersonInDoubt;

    /// <summary>The carried-out journal says that the line ended, and a restored backup has it in force (B6).</summary>
    public bool IsEndToRepeat => EndedAtUtc is null && EndJournalEntryId is not null;

    private CourtOrderScopeLine() { }

    internal CourtOrderScopeLine(Guid orderId, string recordType, Guid recordId, long? recordNumber, Guid byUserId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        OrderId = orderId;
        RecordType = recordType;
        RecordId = recordId;
        RecordNumber = recordNumber;
        AddedByUserId = byUserId;
        AddedAtUtc = nowUtc;
    }

    /// <summary>
    /// A line of an order that is written again after a restore (<see cref="CourtOrder.WriteAgain"/>), carried out as it was: one that marked its record for
    /// an order of nondisclosure, or one that sealed it, with what the seal emptied of a name again (B6).
    /// </summary>
    internal static CourtOrderScopeLine WrittenAgain(Guid orderId, CourtOrderMarkedLine line, DateTime carriedOutAtUtc)
    {
        var written = new CourtOrderScopeLine
        {
            Id = line.LineId, OrderId = orderId, RecordType = line.RecordType, RecordId = line.RecordId,
            Disposition = line.Disposition,
            PersonNameId = line.PersonNameId, AddedAtUtc = carriedOutAtUtc, DoneAtUtc = carriedOutAtUtc, JournalEntryId = line.Marked.JournalEntryId,
            WasRestricted = line.Marked.WasRestricted, WasSealed = line.Marked.WasSealed || line.Disposition == CourtOrders.Seal,
        };
        written.KeepAgain(line.Marked.Cleared ?? []);
        return written;
    }

    /// <summary>As the carried-out journal has it, whatever a restored backup had decided of it (<see cref="CourtOrder.MarkAgain"/>).</summary>
    internal void MarkedAgain(CourtOrderMarkedLine line, DateTime carriedOutAtUtc)
    {
        Decide(CourtOrders.Restrict, line.PersonNameId, Note, retainClosed: null, Instruction, [], identity: null);
        (DoneAtUtc, JournalEntryId, WasRestricted) = (carriedOutAtUtc, line.Marked.JournalEntryId, line.Marked.WasRestricted);
    }

    /// <summary>
    /// As the carried-out journal has it (<see cref="CourtOrder.SealAgain"/>): the line sealed its record, and keeps what the check emptied of a name again.
    /// What the backup had decided about a name's fields is gone with it: the journal says which were emptied, and those were.
    /// </summary>
    internal void SealedAgain(CourtOrderMarkedLine line, DateTime carriedOutAtUtc)
    {
        Decide(CourtOrders.Seal, personNameId: null, Note, retainClosed: null, Instruction, [], identity: null);
        (DoneAtUtc, JournalEntryId, WasRestricted, WasSealed) = (carriedOutAtUtc, line.Marked.JournalEntryId, line.Marked.WasRestricted, true);
        KeepAgain(line.Marked.Cleared ?? []);
    }

    /// <summary>As the carried-out journal has it (<see cref="CourtOrder.NoteRetainedLineSealedAgain"/>): the line keeps its record closed, and what the check emptied of a name again.</summary>
    internal void KeptClosedAgain(CourtOrderLineRemoval said)
    {
        (JournalEntryId, WasRestricted, WasSealed) = (said.JournalEntryId, WasRestricted || said.WasRestricted, true);
        KeepAgain(said.Cleared ?? []);
    }

    /// <summary>
    /// As the carried-out journal has it, on an order that ended since (<see cref="CourtOrder.CarryOutAsJournaled"/>). A record retained and closed has no entry
    /// here yet: the check that seals it again names it (<see cref="CourtOrder.NoteRetainedLineSealedAgain"/>), with what it empties of a name.
    /// </summary>
    /// <param name="today">The day a custodian of records looks at a closed record whose line gives none: what lifts the retention is on no journal.</param>
    internal void DoneAsJournaled(CourtOrderMarkedLine line, DateTime carriedOutAtUtc, DateOnly today)
    {
        var closed = line.Disposition == CourtOrders.Retain;
        (Disposition, RetainClosed, DoneAtUtc) = (line.Disposition, closed ? true : null, carriedOutAtUtc);
        (JournalEntryId, WasRestricted, WasSealed) = (closed ? null : line.Marked.JournalEntryId, WasRestricted || line.Marked.WasRestricted, WasSealed || line.Marked.WasSealed);
        ForgetRows();
        if (closed && ReviewOn is null && !NoReviewDate)
            ReviewOn = today;
    }

    /// <summary>A line that exempts its record, of an order that the check carried out again: the journal has no entry of it, and it is left as the backup has it.</summary>
    internal void LeftAgain(DateTime carriedOutAtUtc) => DoneAtUtc = carriedOutAtUtc;

    private void KeepAgain(IReadOnlyList<CourtOrderClearedNameField> cleared)
    {
        _nameFields.RemoveAll(f => !cleared.Any(c => c.NameId == f.NameId && c.Field == f.Field));
        foreach (var field in cleared)
            Keep(field.NameId, field.Field, field.Value);
    }

    internal void Decide(
        string disposition, Guid? personNameId, string? note, bool? retainClosed, string? instruction, IReadOnlyCollection<Guid> involvementIds,
        CourtOrderIdentity? identity)
    {
        // Whose a detail is was judged for these people and this mistake: another of any is judged anew.
        if (personNameId != PersonNameId || identity?.Basis != IdentityBasis || identity?.SubstituteNameId != SubstituteNameId)
            _rowDecisions.Clear();
        var seals = disposition == CourtOrders.Seal || (disposition == CourtOrders.Retain && retainClosed == true);
        if (!seals)
            _nameFields.Clear();
        // What lifts a retention and when it is looked at again are said of a record retained and closed, and of no other line.
        if (disposition != CourtOrders.Retain || retainClosed != true)
            (LiftCondition, ReviewOn, NoReviewDate) = (null, null, false);
        Disposition = disposition;
        PersonNameId = personNameId;
        IdentityBasis = identity?.Basis;
        SubstituteNameId = identity?.SubstituteNameId;
        ProtectionOrderNamedWrongPerson = identity?.ProtectionOrderNamedWrongPerson;
        _involvements.RemoveAll(i => !involvementIds.Contains(i.InvolvementId));
        _involvements.AddRange(involvementIds.Except(_involvements.Select(i => i.InvolvementId)).Select(id => new CourtOrderLineInvolvement(Id, id)));
        Note = note;
        RetainClosed = retainClosed;
        Instruction = instruction;
    }

    /// <returns>False when each was decided so already.</returns>
    internal bool DecideRows(IReadOnlyCollection<CourtOrderRowChoice> choices)
    {
        var changed = false;
        foreach (var choice in choices)
        {
            var decision = _rowDecisions.FirstOrDefault(d => d.RowId == choice.RowId);
            if (decision is null)
                _rowDecisions.Add(decision = new CourtOrderLineRowDecision(Id, choice.RowId));
            changed |= decision.Decide(choice.Decision, choice.Digest);
        }
        return changed;
    }

    /// <returns>False when each was decided so already.</returns>
    internal bool DecideNameFields(IReadOnlyCollection<CourtOrderNameFieldChoice> choices)
    {
        var changed = false;
        foreach (var choice in choices)
        {
            var field = _nameFields.FirstOrDefault(f => f.NameId == choice.NameId && f.Field == choice.Field);
            if (field is null)
                _nameFields.Add(field = new CourtOrderLineNameField(Id, choice.NameId, choice.Field));
            changed |= field.Decide(choice.Clear, choice.Digest);
        }
        return changed;
    }

    /// <summary>The inspection order the line is on was opened (D19): its record can be printed for the inspector. Nothing was done to the record.</summary>
    internal void Opened(DateTime nowUtc) => DoneAtUtc = nowUtc;

    internal void Done(CourtOrderLineRemoval? removal, DateTime nowUtc)
    {
        DoneAtUtc = nowUtc;
        JournalEntryId = removal?.JournalEntryId;
        WasRestricted = removal?.WasRestricted ?? false;
        WasSealed = removal?.WasSealed ?? false;
        ForgetRows();
        KeepCleared(removal?.Cleared ?? []);
    }

    /// <summary>
    /// Of what was decided about the names' own fields, only what the seal emptied or closed is left, with what each held (B7). A field that was kept is as it
    /// was, and its decision says nothing a lift would need.
    /// </summary>
    private void KeepCleared(IReadOnlyList<CourtOrderClearedNameField> cleared)
    {
        _nameFields.RemoveAll(f => !cleared.Any(c => c.NameId == f.NameId && c.Field == f.Field));
        foreach (var field in _nameFields)
            field.Cleared(cleared.First(c => c.NameId == field.NameId && c.Field == field.Field).Value);
    }

    /// <summary>The order was lifted: the line keeps nothing of a name any more (<see cref="CourtOrder.ConfirmLift"/>).</summary>
    internal void GiveBack() => _nameFields.Clear();

    /// <summary>
    /// Keeps a value of a name's field that was emptied (<see cref="CourtOrder.KeepNameField"/>), in the place of what the line kept of that field. Null where
    /// the field held nothing and only past values of it were closed.
    /// </summary>
    internal void Keep(Guid nameId, string field, string? value)
    {
        // The row that is there is written over, not replaced: its key is the line, the name and the field.
        var kept = _nameFields.Find(f => f.NameId == nameId && f.Field == field);
        if (kept is null)
            _nameFields.Add(kept = new CourtOrderLineNameField(Id, nameId, field));
        kept.Decide(clear: true, string.Empty);
        kept.Cleared(value);
    }

    /// <summary>The line closes past values of the field now (<see cref="CourtOrder.TakeOverPastValues"/>).</summary>
    /// <returns>False when it names the field already, for those or for what it kept.</returns>
    internal bool NotePastValues(Guid nameId, string field)
    {
        if (_nameFields.Exists(f => f.NameId == nameId && f.Field == field))
            return false;
        Keep(nameId, field, value: null);
        return true;
    }

    /// <summary>A later value of the field is kept on another line: this one keeps none any more. It goes on naming the field, for past values that it closed.</summary>
    internal void ForgetNameField(Guid nameId, string field) => _nameFields.Find(f => f.NameId == nameId && f.Field == field)?.Cleared(null);

    /// <summary>
    /// The record of a line removed again after a restore (<see cref="CourtOrder.CarryOutAgain"/>). Whatever an earlier part found
    /// restricted stays so: once the record is gone, asking again would find nothing that says it was.
    /// </summary>
    internal void DoneAgain(CourtOrderLineRemoval removal, DateTime atUtc)
    {
        DoneAtUtc = atUtc;
        JournalEntryId = removal.JournalEntryId;
        WasRestricted |= removal.WasRestricted;
        WasSealed |= removal.WasSealed;
        ForgetRows();
    }

    /// <summary>
    /// Each was dealt with as decided, so nothing is left to decide; and the digest of a short detail, such as a date of birth, can be guessed.
    /// </summary>
    private void ForgetRows() => _rowDecisions.Clear();

    internal void FoundRestricted() => WasRestricted = true;

    /// <returns>False when the line said so already.</returns>
    internal bool SetTerms(string liftCondition, DateOnly? reviewOn, bool noReviewDate)
    {
        if ((LiftCondition, ReviewOn, NoReviewDate) == (liftCondition, reviewOn, noReviewDate))
            return false;
        (LiftCondition, ReviewOn, NoReviewDate) = (liftCondition, reviewOn, noReviewDate);
        return true;
    }

    /// <returns>False when the line said so already.</returns>
    internal bool SetReview(DateOnly? reviewOn, bool noReviewDate)
    {
        if ((ReviewOn, NoReviewDate) == (reviewOn, noReviewDate))
            return false;
        (ReviewOn, NoReviewDate) = (reviewOn, noReviewDate);
        return true;
    }

    internal void AskEnd(string endAs, string authority, Guid byUserId, DateTime nowUtc) =>
        (EndAskedAs, EndAuthority, EndAskedByUserId, EndAskedAtUtc) = (endAs, authority, byUserId, nowUtc);

    /// <summary>Whoever asked takes it back; what the journal says of an ending that a restore lost stays.</summary>
    internal void TakeEndBack() => (EndAskedAs, EndAuthority, EndAskedByUserId, EndAskedAtUtc) = (null, null, null, null);

    /// <summary>
    /// The line has ended as was asked (D16). It keeps its clause, what lifted it and what was typed for the ending; it keeps nothing of a name any
    /// more, and no day to look again.
    /// </summary>
    internal void End(Guid byUserId, DateTime nowUtc, Guid journalEntryId)
    {
        (EndedAs, EndedAtUtc, EndedByUserId, EndJournalEntryId) = (EndAskedAs, nowUtc, byUserId, journalEntryId);
        EndAskedAs = null;
        (ReviewOn, NoReviewDate) = (null, false);
        // Only a line of a reduced order names the person (KeepPerson), and nobody has to be told of a new arrest any more.
        PersonNameId = null;
        GiveBack();
    }

    /// <summary>
    /// The order is reduced (D28): the line keeps its record's type and internal id, what was done and the journal's entry, and nothing that was typed or
    /// that says who the person is.
    /// </summary>
    internal void Reduce()
    {
        (RecordNumber, PersonNameId, Note, Instruction) = (null, null, null, null);
        (IdentityBasis, SubstituteNameId, ProtectionOrderNamedWrongPerson) = (null, null, null);
        _involvements.Clear();
        ForgetRows();
        GiveBack();
    }

    /// <summary>The line of an order that was never carried out, whose record another order removed: it keeps what <see cref="Reduce"/> keeps.</summary>
    /// <returns>False when there was nothing left to empty.</returns>
    internal bool Empty()
    {
        if ((RecordNumber, PersonNameId, Note, Instruction, LiftCondition) == (null, null, null, null, null)
            && _involvements.Count + _rowDecisions.Count + _nameFields.Count == 0)
            return false;
        Reduce();
        (LiftCondition, ReviewOn, NoReviewDate) = (null, null, false);
        return true;
    }

    /// <summary>
    /// Another order removed the record (<see cref="CourtOrder.RecordsRemovedElsewhere"/>). Nobody ended the line, so it names nobody; and a line that had ended as
    /// lifted loses what was typed for that as well. What the journal says of the line stays its own.
    /// </summary>
    internal void EndAsRemoved(bool wasRestricted, bool wasSealed, DateTime nowUtc)
    {
        Empty();
        TakeEndBack();
        (EndedAs, EndedAtUtc, EndedByUserId, PersonGone) = (CourtOrders.EndedAsRemoved, nowUtc, null, null);
        (WasRestricted, WasSealed) = (WasRestricted || wasRestricted, WasSealed || wasSealed);
    }

    /// <summary>A later order took the person out of the line's record, or their name record is gone: the line says nothing of them any more.</summary>
    /// <param name="keepName">
    /// Of a line of an order that is not carried out yet: the entry its carry-out writes in the journal has to name whom a line of nondisclosure concerns, and could not
    /// be read without. Verifying the order takes the name off (<see cref="NameNobody"/>).
    /// </param>
    internal void PersonOut(bool keepName)
    {
        PersonGone = CourtOrders.PersonIsOut;
        if (!keepName)
            NameNobody();
    }

    internal void NameNobody() => PersonNameId = null;

    internal void PersonDoubted() => PersonGone = CourtOrders.PersonInDoubt;

    internal void PersonStillOn() => PersonGone = null;

    /// <summary>The register forgets whom the order was about while the line's mark or seal stays (<see cref="CourtOrder.IsPersonForgotten"/>): what was typed goes.</summary>
    internal void ForgetTyped() => (Note, Instruction) = (null, null);

    /// <summary>The line lets the agency keep its record, and something was typed of that: it can speak of whom the order was about.</summary>
    public bool HasTypedRetention => Disposition == CourtOrders.Retain && (Note ?? Instruction ?? LiftCondition ?? EndAuthority) is not null;

    /// <summary>
    /// The register no longer knows whom the order was about, and nobody of theirs is on the record that the line let the agency keep: what was typed of the
    /// retention goes, with what lifts it and what was typed when it ended, since each can name the person. The line keeps its record, that it is closed and the day
    /// to look again; what is typed for an ending that waits stays until somebody has confirmed it.
    /// </summary>
    internal void ForgetRetention()
    {
        ForgetTyped();
        LiftCondition = null;
        if (EndedAtUtc is not null)
            EndAuthority = null;
    }

    /// <returns>False when the line kept nothing of any of these names.</returns>
    internal bool GiveUp(IReadOnlySet<Guid> names) => _nameFields.RemoveAll(f => names.Contains(f.NameId)) > 0;

    /// <summary>
    /// Whose record it is: of a reduced order whose line keeps a record closed, so that a new arrest of the person can still be shown to a custodian; of an
    /// inspection order, whom its copy is about (<see cref="CourtOrder.NamePersonOfInspectionLine"/>).
    /// </summary>
    internal void KeepPerson(Guid nameId) => PersonNameId = nameId;

    /// <summary>The journal says that the line ended, and nobody has ended it again (<see cref="CourtOrder.NoteRetainedLineEndToRepeat"/>).</summary>
    internal void EndSaidBy(Guid journalEntryId) => EndJournalEntryId = journalEntryId;
}

/// <summary>
/// A record the candidate search proposed that a person decided the order does not cover, and why (decision D8). Before
/// the scope is declared complete every candidate is either on a scope line or set aside, so nothing the search found is
/// left undecided. Deleted when the order is reduced (D28), but for the internal id of a case left on a report that stays.
/// </summary>
public sealed class CourtOrderSetAside
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>
    /// One of <see cref="CourtOrders.SetAsideRecordTypes"/>: a candidate (an arrest, a citation, an incident or a case) or one
    /// of the person's other records (a warrant, a protection order or a field contact), which no scope line can carry (<see cref="CourtOrders.IsOtherRecord"/>).
    /// </summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>The record's number when it was set aside, for the two people who check the scope; null for a case.</summary>
    public long? RecordNumber { get; private set; }

    /// <summary>One of <see cref="CourtOrders.SetAsideReasons"/>.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Why, where the reason needs it (<see cref="CourtOrders.SetAsideNeedsNote"/>). Never in an event.</summary>
    public string? Note { get; private set; }

    public Guid SetAsideByUserId { get; private set; }
    public DateTime SetAsideAtUtc { get; private set; }

    private CourtOrderSetAside() { }

    internal CourtOrderSetAside(
        Guid orderId, string recordType, Guid recordId, long? recordNumber, string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        OrderId = orderId;
        RecordType = recordType;
        RecordId = recordId;
        RecordNumber = recordNumber;
        Reason = reason;
        Note = note;
        SetAsideByUserId = byUserId;
        SetAsideAtUtc = nowUtc;
    }

    /// <summary>The order is reduced and the case stays named by its internal id alone: nothing that was typed or decided of it.</summary>
    internal void Reduce() => (RecordNumber, Reason, Note) = (null, CourtOrders.NotCoveredByOrder, null);

    /// <summary>The record set aside again: it takes the new reason and note, and keeps its id.</summary>
    internal void Replace(long? recordNumber, string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        RecordNumber = recordNumber;
        Reason = reason;
        Note = note;
        SetAsideByUserId = byUserId;
        SetAsideAtUtc = nowUtc;
    }
}

/// <summary>A record named by its type and id: a candidate to set aside.</summary>
public sealed record CourtOrderRecordRef(string RecordType, Guid RecordId, long? RecordNumber);

/// <summary>
/// A court order the agency received about its records (roadmap 1.20 and 3.3,
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): to destroy the records of an arrest, close them to the public,
/// seal them, or take a wrongly named person out of them. Holds the order as received, the matters it lists, the records a
/// person matched to it and what is to happen to each, and where the work stands. Numbered per agency and year
/// (<c>CO-2026-000012</c>). The register is itself a record about the person, so it holds the least that lets two people
/// check the scope against the paper (D4), and its events carry numbers and statuses only (D25).
/// </summary>
public sealed partial class CourtOrder : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    public int Year { get; private set; }
    public long Number { get; private set; }
    public string DisplayNumber => CourtOrders.FormatNumber(Year, Number);

    /// <summary>The kind's code (<see cref="CourtOrderKinds"/>), fixed when the order is logged.</summary>
    public string KindCode { get; private set; } = string.Empty;

    /// <summary>One of <see cref="CourtOrders.Effects"/>, from the kind.</summary>
    public string Effect { get; private set; } = string.Empty;

    /// <summary>For a generic kind: the law the order itself cites.</summary>
    public string? Authority { get; private set; }

    /// <summary>The court; null only where the state's repository sent the order's information on without it (D4).</summary>
    public string? Court { get; private set; }
    public string? CauseNumber { get; private set; }
    public string? County { get; private set; }
    public DateOnly? SignedOn { get; private set; }
    public DateOnly? FinalOn { get; private set; }

    /// <summary>The subject's full name as the order states it. Never in an event or an audit message.</summary>
    public string SubjectName { get; private set; } = string.Empty;

    public DateOnly? SubjectDateOfBirth { get; private set; }

    /// <summary>Obliteration is not open to this order (D14; Texas: arts. 55A.202 and 55A.203).</summary>
    public bool ReturnOnly { get; private set; }

    /// <summary>The hearing date on a petition notice, while there is no order yet.</summary>
    public DateOnly? HearingOn { get; private set; }

    /// <summary>The agency calendar date the clock counts from; null while only a petition has been noticed.</summary>
    public DateOnly? ReceivedOn { get; private set; }

    public string? ReceivedFrom { get; private set; }
    public string? ReceivedBy { get; private set; }

    /// <summary>The law's date, where the kind's law gives a count (D9); it cannot be moved.</summary>
    public DateOnly? StatutoryDueOn { get; private set; }

    /// <summary>The date the order is worked to: the law's date, an earlier date the clerk set, or the agency's target.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>What <see cref="DueOn"/> rests on: the provision, or <see cref="CourtOrders.AgencyTargetBasis"/>.</summary>
    public string? DueBasis { get; private set; }

    /// <summary>True when the clerk set <see cref="DueOn"/> by hand.</summary>
    public bool DueSetByHand { get; private set; }

    /// <summary>Why the clerk moved the date. Never in an event.</summary>
    public string? DueNote { get; private set; }

    /// <summary>The last day to tell the court the order cannot be matched, or that nothing is held, where the law sets one.</summary>
    public DateOnly? NoticeDueOn { get; private set; }

    /// <summary>One of <see cref="CourtOrders.Statuses"/>.</summary>
    public string Status { get; private set; } = CourtOrders.Received;

    /// <summary>One of <see cref="CourtOrders.HoldReasons"/> while the order is on hold (D7).</summary>
    public string? HoldReason { get; private set; }

    public string? HoldNote { get; private set; }
    public DateTime? HeldAtUtc { get; private set; }
    public Guid? HeldByUserId { get; private set; }
    public bool IsOnHold => HoldReason is not null;

    /// <summary>
    /// Changes with every change to the scope, and with a correction to what the order says (who, which court and
    /// cause, its matters) once the scope is declared, which opens it again; a confirmation names the version it
    /// confirms (D32).
    /// </summary>
    public Guid ScopeVersion { get; private set; }

    public DateTime LoggedAtUtc { get; private set; }
    public Guid LoggedByUserId { get; private set; }
    public DateTime? ScopedAtUtc { get; private set; }
    public Guid? ScopedByUserId { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }

    /// <summary>
    /// When the order was carried out: its records are deleted. The status follows once their files are gone too (D31), so an
    /// order can be carried out and still <see cref="CourtOrders.Confirmed"/> for a moment, or for as long as a file cannot be
    /// deleted.
    /// </summary>
    public DateTime? CarriedOutAtUtc { get; private set; }
    public Guid? CarriedOutByUserId { get; private set; }

    /// <summary>
    /// Since when the system waits to remove the order's records again: a restored backup brought the order back as it was before it
    /// was carried out, and something stands in the way of a record (<see cref="AwaitRemovalAgain"/>). Null once it is finished.
    /// </summary>
    public DateTime? RemovalAwaitedSinceUtc { get; private set; }

    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }

    /// <summary>Why the order was closed without an effect. Never in an event.</summary>
    public string? ClosedNote { get; private set; }

    /// <summary>
    /// A close without an effect that someone proposed and a second person has not yet confirmed (D6): one of
    /// <see cref="CourtOrders.ClosingOutcomes"/>.
    /// </summary>
    public string? ProposedOutcome { get; private set; }

    public string? ProposedNote { get; private set; }
    public DateTime? ProposedAtUtc { get; private set; }
    public Guid? ProposedByUserId { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<CourtOrderMatter> _matters = [];
    public IReadOnlyList<CourtOrderMatter> Matters => _matters.AsReadOnly();

    private readonly List<CourtOrderScopeLine> _scopeLines = [];
    public IReadOnlyList<CourtOrderScopeLine> ScopeLines => _scopeLines.AsReadOnly();

    private readonly List<CourtOrderSetAside> _setAsides = [];

    /// <summary>The candidates a person decided the order does not cover (D8).</summary>
    public IReadOnlyList<CourtOrderSetAside> SetAsides => _setAsides.AsReadOnly();

    public bool IsOpen => CourtOrders.IsOpen(Status);

    /// <summary>
    /// True while the order's details and scope can still change: it was never carried out, not even before a restored backup
    /// (<see cref="IsFinishedBySystem"/>).
    /// </summary>
    public bool IsBeforeCarryOut =>
        CarriedOutAtUtc is null && !IsFinishedBySystem
        && Status is CourtOrders.Noticed or CourtOrders.Received or CourtOrders.Scoped or CourtOrders.Confirmed;

    private CourtOrder() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Logs an order, or with no <paramref name="receipt"/> a petition or hearing notice that came before one (D6).
    /// </summary>
    /// <param name="kind">A kind the agency's state offers.</param>
    /// <param name="targetDays">The agency's target (<c>CourtOrderTargetDays</c>), used where the kind's law gives no count.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    /// <param name="inspection">For an inspection order, whom it names, why and until when (D19); null for every other order.</param>
    /// <param name="ofRetainedLineId">The line of an earlier order whose record, kept closed, this one destroys (<see cref="OfRetainedLineId"/>); null for every other order.</param>
    public static CourtOrder Log(
        Guid jurisdictionId, Guid agencyId, int year, long number, CourtOrderKind kind, CourtOrderDetails details,
        CourtOrderReceipt? receipt, DateOnly? hearingOn, IEnumerable<CourtOrderMatterDetails> matters, int targetDays,
        DateOnly today, Guid byUserId, DateTime nowUtc, CourtOrderInspectionDetails? inspection = null, Guid? ofRetainedLineId = null)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A court order belongs to an agency.");
        if (year <= 0 || number <= 0)
            throw new ArgumentException("A court order needs its number.");
        if (ofRetainedLineId == Guid.Empty)
            throw new ArgumentException("The line whose record is destroyed is named by its id.", nameof(ofRetainedLineId));
        if (ofRetainedLineId is not null && kind.Effect != CourtOrders.Remove)
            throw new DomainException("court-order.kind", "Only an order that destroys records removes one that is kept closed. Choose such a kind.");

        var order = new CourtOrder
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Year = year,
            Number = number,
            KindCode = kind.Code,
            Effect = kind.Effect,
            Status = receipt is null ? CourtOrders.Noticed : CourtOrders.Received,
            ScopeVersion = Guid.NewGuid(),
            LoggedAtUtc = nowUtc,
            LoggedByUserId = byUserId,
            OfRetainedLineId = ofRetainedLineId,
        };
        order.ApplyDetails(kind, details, receipt?.From, today);
        order.ApplyInspection(kind, inspection);
        order.HearingOn = hearingOn;
        if (receipt is not null)
            order.ApplyReceipt(kind, receipt, targetDays, today);
        foreach (var matter in matters)
            order.AddMatterCore(matter, today);

        order.MarkContentChanged();
        order.AddDomainEvent(new CourtOrderLoggedDomainEvent(order.Id, year, number, order.Status));
        return order;
    }

    /// <summary>Corrects the order's details as received. The kind is fixed: an order logged under the wrong kind is withdrawn and logged again.</summary>
    public void Update(CourtOrderDetails details, DateOnly? hearingOn, DateOnly today)
    {
        EnsureBeforeCarryOut();
        var kind = Kind();
        if (details.ReturnOnly && _scopeLines.Any(l => l.Disposition == CourtOrders.Obliterate))
            throw new DomainException("court-order.disposition",
                "A record on this order is to be obliterated, which a return-only order does not allow. Change that line first.");
        var before = WhatTheOrderSays();
        var subjectBefore = (SubjectName, SubjectDateOfBirth);
        ApplyDetails(kind, details, ReceivedFrom, today);
        HearingOn = hearingOn;
        // A set-aside was judged against the person the order named: corrected to someone else, every candidate is
        // decided again (D8), or a record set aside as another person's would stay decided for the person it is.
        if (subjectBefore != (SubjectName, SubjectDateOfBirth))
        {
            _setAsides.Clear();
            PersonCorrected(_scopeLines);
        }
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("details corrected"));
        if (before != WhatTheOrderSays())
        {
            AskOfEvidenceAgain();
            WhatTheOrderSaysChanged();
        }
    }

    /// <summary>
    /// Records that the order itself arrived: after a petition notice, or as a corrected order after the court was told
    /// the first could not be matched (D6). The dates run from this receipt.
    /// </summary>
    public void ReceiveOrder(CourtOrderReceipt receipt, int targetDays, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (Status is not (CourtOrders.Noticed or CourtOrders.CannotIdentify))
            throw new DomainException("court-order.status", "The order has already been received.");
        RequireCourtFor(receipt.From, Court);
        var from = Status;
        ApplyReceipt(Kind(), receipt, targetDays, today);
        foreach (var letter in _letters)
            letter.OrderCameAgain();
        Status = CourtOrders.Received;
        ClosedAtUtc = null;
        ClosedByUserId = null;
        ClosedNote = null;
        AskOfEvidenceAgain();
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, Status));
    }

    /// <summary>Corrects the day the order was received, or how; the dates are worked out again.</summary>
    public void CorrectReceipt(CourtOrderReceipt receipt, int targetDays, DateOnly today)
    {
        EnsureBeforeCarryOut();
        if (Status == CourtOrders.Noticed)
            throw new DomainException("court-order.status", "No order has been received yet. Record its receipt.");
        RequireCourtFor(receipt.From, Court);
        ApplyReceipt(Kind(), receipt, targetDays, today);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("receipt corrected"));
    }

    /// <summary>
    /// Sets the date the order is worked to by hand: any date from the day of receipt for an agency target (with the
    /// reason), and only an earlier one where the law sets the date (D9).
    /// </summary>
    public void SetDueOn(DateOnly dueOn, string? note)
    {
        EnsureBeforeCarryOut();
        if (ReceivedOn is not { } received)
            throw new DomainException("court-order.status", "No order has been received yet, so it has no date.");
        if (dueOn < received)
            throw new DomainException("court-order.date", "The date cannot be before the day the order was received.");
        if (StatutoryDueOn is { } law && dueOn > law)
            throw new DomainException("court-order.date", $"The law sets this order's date ({DueBasis}); it can be brought forward, not moved back.");
        var reason = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (StatutoryDueOn is null && reason is null)
            throw new DomainException("court-order.note", "Say why the target date is moved.");

        DueOn = dueOn;
        DueSetByHand = true;
        DueNote = reason;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("date set"));
    }

    public Guid AddMatter(CourtOrderMatterDetails details, DateOnly today)
    {
        EnsureBeforeCarryOut();
        var matter = AddMatterCore(details, today);
        // A record set aside as one the order does not cover may be the one the new matter lists: decided again (D8). A
        // record set aside as another person's is not, since the person is the same.
        _setAsides.RemoveAll(a => a.Reason != CourtOrders.DifferentPerson);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("matter added"));
        WhatTheOrderSaysChanged();
        return matter.Id;
    }

    public void RemoveMatter(Guid matterId)
    {
        EnsureBeforeCarryOut();
        var matter = _matters.FirstOrDefault(m => m.Id == matterId)
            ?? throw new DomainException("court-order.matter", "That matter is not on this order.");
        _matters.Remove(matter);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("matter removed"));
        WhatTheOrderSaysChanged();
    }

    /// <summary>
    /// Puts a record in the order's scope with what is to happen to it (D8, D11). A change to the scope after it was
    /// declared complete returns the order to <see cref="CourtOrders.Received"/> and voids the confirmation (D6).
    /// </summary>
    /// <param name="recordNumber">The record's number, shown to the people who check the scope.</param>
    /// <param name="instructionNeededBecause">
    /// Why this line needs the adviser's instruction whatever its disposition, as the refusal says it, or null: a juvenile's
    /// record under an expunction kind that does not reach one (D12), or removing a report that concerns someone else as
    /// well, or a record that is not the person's (D14). The application decides it from the record, which the aggregate
    /// does not hold.
    /// </param>
    /// <param name="instruction">The adviser's instruction (<see cref="CourtOrderScopeLine.Instruction"/>); kept when given.</param>
    /// <param name="involvementIds">
    /// The person's entries on the report that are taken off it (<see cref="CourtOrders.NeedsInvolvements"/>). The application checks that each
    /// is theirs and on that report, which the aggregate does not hold.
    /// </param>
    /// <param name="identity">
    /// For <see cref="CourtOrders.ReIdentify"/>: which mistake it was and who takes the person's place. The application checks that the
    /// substitute is a standing name record of somebody else, which the aggregate does not hold.
    /// </param>
    public Guid AddScopeLine(
        string recordType, Guid recordId, long? recordNumber, string disposition, Guid? personNameId, string? note,
        bool? retainClosed, Guid byUserId, DateTime nowUtc, string? instructionNeededBecause = null, string? instruction = null,
        IReadOnlyCollection<Guid>? involvementIds = null, CourtOrderIdentity? identity = null)
    {
        EnsureBeforeCarryOut();
        if (recordId == Guid.Empty || !CourtOrders.RecordTypes.Contains(recordType))
            throw new DomainException("court-order.record",
                "Name the record: an arrest, a citation, an incident, a case, a name record or, to seal it, a field contact.");
        if (_scopeLines.Any(l => l.RecordType == recordType && l.RecordId == recordId))
            throw new DomainException("court-order.record", "That record is already on this order.");
        if (_scopeLines.Count >= CourtOrders.MaxScopeLines)
            throw new DomainException("court-order.record", $"An order holds at most {CourtOrders.MaxScopeLines} records.");

        var line = new CourtOrderScopeLine(Id, recordType, recordId, recordNumber, byUserId, nowUtc);
        Decide(line, disposition, personNameId, note, retainClosed, instruction, instructionNeededBecause, involvementIds, identity);
        _scopeLines.Add(line);
        // A candidate set aside and then put in the scope is decided once, the second way.
        _setAsides.RemoveAll(a => a.RecordType == recordType && a.RecordId == recordId);
        ScopeChanged("record added to scope");
        return line.Id;
    }

    /// <param name="instructionNeededBecause">As for <see cref="AddScopeLine"/>.</param>
    /// <param name="instruction">As for <see cref="AddScopeLine"/>: the line's decision is replaced whole.</param>
    /// <param name="involvementIds">As for <see cref="AddScopeLine"/>.</param>
    /// <param name="identity">
    /// As for <see cref="AddScopeLine"/>. What was decided about the details learned from the record is kept only while the person, the
    /// mistake and the substitute stay the same.
    /// </param>
    public void ChangeScopeLine(
        Guid lineId, string disposition, Guid? personNameId, string? note, bool? retainClosed, string? instructionNeededBecause = null,
        string? instruction = null, IReadOnlyCollection<Guid>? involvementIds = null, CourtOrderIdentity? identity = null)
    {
        EnsureBeforeCarryOut();
        var line = Line(lineId);
        var before = line.PersonNameId;
        Decide(line, disposition, personNameId, note, retainClosed, instruction, instructionNeededBecause, involvementIds, identity);
        if (personNameId is not null && personNameId != before)
            PersonCorrected([line]);
        ScopeChanged("scope line changed");
    }

    /// <summary>
    /// Decides details learned from a line's record that are on somebody else's name record (D17): each stays, goes to the one who takes the
    /// person's place, or is deleted as the wrongly named person's. It is part of the scope, so like any change to it, it opens a scope that
    /// was declared or confirmed: the second person confirms these too (D32). The application checks that each is such a row, and that its
    /// content is the one that was read, which the aggregate does not hold.
    /// </summary>
    public void DecideRows(Guid lineId, IReadOnlyCollection<CourtOrderRowChoice> choices)
    {
        EnsureBeforeCarryOut();
        var line = Line(lineId);
        if (line.Disposition != CourtOrders.ReIdentify)
            throw new DomainException(CourtOrders.RowsCode, "Only on a record a wrongly named person is taken off are the details learned from it decided one by one.");
        // Saying it later would clear what is decided here.
        if (line.IdentityBasis is null)
            throw new DomainException(CourtOrders.IdentityCode, IdentityUnsaid);
        if (choices.Count == 0 || choices.Any(c => c.RowId == Guid.Empty || c.Digest.Length != CourtOrders.DigestLength)
            || choices.DistinctBy(c => c.RowId).Count() != choices.Count)
            throw new DomainException(CourtOrders.RowsCode, "Name each detail once, with what was read of it.");
        if (choices.Any(c => !CourtOrders.RowDecisions.Contains(c.Decision)))
            throw new DomainException(CourtOrders.RowsCode, $"Use one of: {string.Join(", ", CourtOrders.RowDecisions)}.");
        if (line.SubstituteNameId is null && choices.Any(c => c.Decision == CourtOrders.MoveRow))
            throw new DomainException(CourtOrders.RowsCode, "The line names nobody who takes the person's place, so there is no name record to move a detail to.");
        if (line.RowDecisions.Select(d => d.RowId).Union(choices.Select(c => c.RowId)).Count() > CourtOrders.MaxLineRows)
            throw new DomainException(CourtOrders.RowsCode, $"At most {CourtOrders.MaxLineRows} details are decided on one record.");
        if (line.DecideRows(choices))
            ScopeChanged("scope line changed");
    }

    /// <summary>
    /// Decides, on a line that seals a record, what becomes of the fields of the names on it that say by themselves that the person was booked (B7): each is
    /// emptied when the order is carried out, or kept. Part of the scope, so like any change to it, it opens a scope that was declared or confirmed. The
    /// application checks that each is such a field of a name on the record, and that its content is the one that was read, which the aggregate does not hold.
    /// </summary>
    public void DecideNameFields(Guid lineId, IReadOnlyCollection<CourtOrderNameFieldChoice> choices)
    {
        EnsureBeforeCarryOut();
        var line = Line(lineId);
        if (!line.Seals)
            throw new DomainException(CourtOrders.NameFieldsCode, "Only on a record that is to be sealed is it decided what the names on it keep.");
        if (choices.Count == 0 || choices.Any(c => c.NameId == Guid.Empty || c.Digest.Length != CourtOrders.DigestLength)
            || choices.DistinctBy(c => (c.NameId, c.Field)).Count() != choices.Count)
            throw new DomainException(CourtOrders.NameFieldsCode, "Name each field once, with what was read of it.");
        if (choices.Any(c => !CourtOrders.NameFields.Contains(c.Field)))
            throw new DomainException(CourtOrders.NameFieldsCode, $"Use one of: {string.Join(", ", CourtOrders.NameFields)}.");
        if (line.NameFields.Select(f => (f.NameId, f.Field)).Union(choices.Select(c => (c.NameId, c.Field))).Count() > CourtOrders.MaxLineNameFields)
            throw new DomainException(CourtOrders.NameFieldsCode, $"At most {CourtOrders.MaxLineNameFields} fields are decided on one record.");
        if (line.DecideNameFields(choices))
            ScopeChanged("scope line changed");
    }

    public void RemoveScopeLine(Guid lineId)
    {
        EnsureBeforeCarryOut();
        _scopeLines.Remove(Line(lineId));
        ScopeChanged("record taken out of scope");
    }

    /// <summary>
    /// Decides these candidates outside the scope, with one reason (D8): another person's records, or the person's but not
    /// the matters the order reaches, or another reason; or, for the person's other records (a warrant, a protection
    /// order), which no line can carry, that the order reaches them and the agency deals with them by hand (PR 3b). A
    /// record already set aside takes the new reason. Like a change to the scope, it opens a scope that was declared or
    /// confirmed: the confirmer confirms what was left out as well as what is in.
    /// </summary>
    /// <param name="records">Candidates the caller may open; a record on a scope line is refused (take it out first).</param>
    public void SetAside(IReadOnlyCollection<CourtOrderRecordRef> records, string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        EnsureBeforeCarryOut();
        Leave(records, reason, note, byUserId, nowUtc);
        ScopeChanged("candidates set aside");
    }

    private CourtOrderSetAside? SetAsideFor(CourtOrderRecordRef record) =>
        _setAsides.Find(a => a.RecordType == record.RecordType && a.RecordId == record.RecordId);

    /// <summary>Checks and keeps the decision that the order leaves these records alone, before the order is carried out or after.</summary>
    private void Leave(IReadOnlyCollection<CourtOrderRecordRef> records, string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        if (records.Count == 0)
            throw new DomainException("court-order.record", "Name the records to set aside.");
        if (!CourtOrders.SetAsideReasons.Contains(reason))
            throw new DomainException("court-order.set-aside", $"Use one of: {string.Join(", ", CourtOrders.SetAsideReasons)}.");
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (CourtOrders.SetAsideNeedsNote(reason) && text is null)
            throw new DomainException("court-order.note", reason == CourtOrders.HandledByHand
                ? "Say how these records are dealt with outside the register, and by whom."
                : "Say why the order does not cover these records.");

        foreach (var record in records)
        {
            if (record.RecordId == Guid.Empty || !CourtOrders.SetAsideRecordTypes.Contains(record.RecordType))
                throw new DomainException("court-order.record",
                    "Name the record: an arrest, a citation, an incident, a case, a warrant, a protection order or a field contact.");
            // Handled by hand is for a record no scope line can carry; a record the order covers through a line goes on one, a field
            // contact under an order to seal among them.
            if (reason == CourtOrders.HandledByHand && !CourtOrders.IsOtherRecord(Effect, record.RecordType))
                throw new DomainException("court-order.set-aside",
                    Effect == CourtOrders.Seal
                        ? "Only a warrant or a protection order is handled by hand under this order. Put a record the order covers in its scope."
                        : "Only a warrant, a protection order or a field contact is handled by hand. Put a record the order covers in its scope.");
            if (_scopeLines.Any(l => l.RecordType == record.RecordType && l.RecordId == record.RecordId))
                throw new DomainException("court-order.record", "A record is in this order's scope. Take it out of the scope before setting it aside.");
        }

        var distinct = records.DistinctBy(r => (r.RecordType, r.RecordId)).ToList();
        var kept = _setAsides.Count(a => !distinct.Any(r => r.RecordType == a.RecordType && r.RecordId == a.RecordId));
        if (kept + distinct.Count > CourtOrders.MaxSetAsides)
            throw new DomainException("court-order.record", $"An order holds at most {CourtOrders.MaxSetAsides} records set aside.");

        foreach (var record in distinct)
        {
            if (SetAsideFor(record) is { } earlier)
                earlier.Replace(record.RecordNumber, reason, text, byUserId, nowUtc);
            else
                _setAsides.Add(new CourtOrderSetAside(Id, record.RecordType, record.RecordId, record.RecordNumber, reason, text, byUserId, nowUtc));
        }
    }

    /// <summary>Takes a set-aside back: its record is a candidate to decide again.</summary>
    public void RemoveSetAside(Guid setAsideId)
    {
        EnsureBeforeCarryOut();
        _setAsides.Remove(SetAsideOf(setAsideId));
        ScopeChanged("set-aside taken back");
    }

    /// <summary>The clerk declares that every record the order covers is on it (D6).</summary>
    /// <param name="undecidedCandidates">
    /// The records the candidate search finds now that are neither on a scope line nor set aside, those the caller cannot
    /// open included (D8): the scope is not complete while one is.
    /// </param>
    public void DeclareScopeComplete(Guid byUserId, DateTime nowUtc, int undecidedCandidates)
    {
        EnsureNotInspection("it has no scope for a second person to confirm");
        if (Status != CourtOrders.Received)
            throw new DomainException("court-order.status", "Only a received order whose scope is still open can be declared complete.");
        // A scope is a line or a record the order reaches that no line can carry, handled by hand (PR 3b): an order whose
        // only match is the person's warrant is neither "no records" nor left without a way forward.
        if (_scopeLines.Count == 0 && !_setAsides.Any(a => a.Reason == CourtOrders.HandledByHand))
            throw new DomainException("court-order.scope", "No record is on this order. If the agency holds none, close it as no records.");
        // A scope is judged against the matters the order lists (D4: one or more), so it cannot be declared without one.
        if (_matters.Count == 0)
            throw new DomainException("court-order.matter", "List the arrest or conduct the order covers before declaring its scope complete.");
        EnsureCandidatesDecided(undecidedCandidates);
        EnsureIdentitiesSaid();
        EnsureRetainedTermsSaid();
        SetStatus(CourtOrders.Scoped);
        ScopedAtUtc = nowUtc;
        ScopedByUserId = byUserId;
    }

    /// <summary>Opens a scope that was declared complete, voiding its confirmation.</summary>
    public void ReopenScope()
    {
        EnsureBeforeCarryOut();
        if (Status is not (CourtOrders.Scoped or CourtOrders.Confirmed))
            throw new DomainException("court-order.status", "The scope is not closed.");
        ClearScopeSteps();
        SetStatus(CourtOrders.Received);
    }

    /// <summary>
    /// A second person confirms the scope they were shown (D32): refused when the scope changed since, when the order is
    /// on hold, and, where the agency requires another user, for the person who declared it complete.
    /// </summary>
    /// <param name="undecidedCandidates">As for <see cref="DeclareScopeComplete"/>, counted again: a record entered since the scope was declared is decided before it is confirmed.</param>
    public void Confirm(Guid scopeVersion, Guid byUserId, bool anotherUserRequired, DateTime nowUtc, int undecidedCandidates)
    {
        if (Status != CourtOrders.Scoped)
            throw new DomainException("court-order.status", "Only a scope that was declared complete can be confirmed.");
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is on hold.");
        if (scopeVersion != ScopeVersion)
            throw new DomainException("court-order.scope.stale", "The scope has changed since it was shown. Read it again before confirming.");
        if (anotherUserRequired && byUserId == ScopedByUserId)
            throw new DomainException("court-order.second-person", "The scope must be confirmed by someone other than the person who declared it complete.");
        EnsureCandidatesDecided(undecidedCandidates);
        EnsureIdentitiesSaid();
        EnsureRetainedTermsSaid();
        SetStatus(CourtOrders.Confirmed);
        ConfirmedAtUtc = nowUtc;
        ConfirmedByUserId = byUserId;
    }

    /// <summary>
    /// Refuses a step that acts on the confirmed scope before the order may be carried out: confirmed by the second person
    /// (D6), not on hold (D7) and, where it takes a record or a person away for good, final on the agency's calendar (D5),
    /// since a removal cannot be undone if the order is reversed.
    /// </summary>
    /// <param name="today">Today on the agency's calendar.</param>
    public void EnsureReadyToCarryOut(DateOnly today)
    {
        if (CarriedOutAtUtc is not null)
            throw new DomainException("court-order.status", "The order has already been carried out.");
        EnsureNotFinishedBySystem();
        if (Status != CourtOrders.Confirmed)
            throw new DomainException("court-order.status", "Only an order whose scope is confirmed can be carried out.");
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is on hold.");
        // Asked at confirmation too: an order confirmed before the terms were asked for has none.
        EnsureRetainedTermsSaid();
        if (!CourtOrders.NeedsFinalDate(Effect))
            return;
        if (FinalOn is not { } final)
            throw new DomainException("court-order.date", "Record the date the order became final before it is carried out.");
        if (final > today)
            throw new DomainException("court-order.date", "The order is not final yet.");
    }

    /// <summary>
    /// Refuses the review of the texts of records that stay (D23) unless the scope is confirmed and is the one shown: until then
    /// nobody knows which records go, so nobody can say which texts are left to read. An order on hold may be read for: it changes nothing.
    /// </summary>
    public void EnsureTextsCanBeReviewed(Guid? scopeVersion = null)
    {
        if (CarriedOutAtUtc is not null)
            throw new DomainException("court-order.status", "The order has already been carried out.");
        EnsureNotFinishedBySystem();
        if (Status != CourtOrders.Confirmed)
            throw new DomainException("court-order.status", "The texts are read once the scope is confirmed.");
        if (scopeVersion is { } shown)
            EnsureScopeAsShown(shown);
    }

    /// <summary>
    /// Records that every line was carried out, in the transaction that did it (D31): all of them or none. With files still to
    /// delete the order stays <see cref="CourtOrders.Confirmed"/> until <see cref="FilesDeleted"/>. The one event says that the
    /// order was carried out, its effect and how many lines it had, and names no record (D25).
    /// </summary>
    /// <param name="scopeVersion">The scope the person who carries it out was shown.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    /// <param name="removals">For each line whose record was removed, what the executor says of it.</param>
    /// <param name="filesToDelete">Whether files remain to be deleted once the transaction is committed.</param>
    public void CarryOut(
        Guid scopeVersion, DateOnly today, IReadOnlyDictionary<Guid, CourtOrderLineRemoval> removals, bool filesToDelete, Guid byUserId,
        DateTime nowUtc)
    {
        EnsureReadyToCarryOut(today);
        EnsureScopeAsShown(scopeVersion);
        // A record kept in ordinary use, or exempt from a seal, is left as it is: nothing was done that a journal could say. One retained and closed
        // was sealed (D16), and the journal says so.
        if (_scopeLines.Any(l => (l.Seals || l.Disposition is not (CourtOrders.Retain or CourtOrders.Exempt)) && !removals.ContainsKey(l.Id)))
            throw new InvalidOperationException("A line that takes a record away, or a person out of one, or marks one, needs its journal entry.");
        foreach (var line in _scopeLines)
            line.Done(removals.GetValueOrDefault(line.Id), nowUtc);
        ClearProposedClose();
        CarriedOutAtUtc = nowUtc;
        CarriedOutByUserId = byUserId;
        if (!filesToDelete)
            Status = CourtOrders.CarriedOut;
        MarkContentChanged();
        AddDomainEvent(new CourtOrderCarriedOutDomainEvent(Id, Year, Number, Effect, _scopeLines.Count));
    }

    /// <summary>
    /// Whether this is an order as it stood just before it was carried out, by what the carried-out journal says went with it: its
    /// lines that remove a record, or take a person out of one, are exactly <paramref name="removedLines"/>, and nothing else is left to do on it. A hold does not
    /// count: the journal says that the order was carried out, so one in the backup had been released by then.
    /// </summary>
    public bool WasCarriedOutAs(IReadOnlyCollection<Guid> removedLines) =>
        CarriedOutAtUtc is null && Status == CourtOrders.Confirmed && removedLines.Count > 0
        && _scopeLines.All(l => l.Disposition == CourtOrders.Retain || (CourtOrders.TakesAway(l.Disposition) && removedLines.Contains(l.Id)))
        && removedLines.All(id => _scopeLines.Any(l => l.Id == id));

    /// <summary>
    /// As above, and each line says what the journal says it did: a scope that was changed after the backup, to take a person out of a report
    /// rather than remove it, is not the one that was carried out. Neither is one that keeps closed a record the journal does not say was sealed, or
    /// that keeps in ordinary use one it does (PR 7b-3): the register would say that a record is closed which is open, or the other way round.
    /// </summary>
    /// <param name="closedLines">The lines whose record the journal says was sealed when the order was carried out: retained and closed.</param>
    public bool WasCarriedOutAs(IReadOnlyDictionary<Guid, string> removedLines, IReadOnlySet<Guid> closedLines) =>
        WasCarriedOutAs(removedLines.Keys.ToList()) && _scopeLines.All(l => !removedLines.TryGetValue(l.Id, out var disposition) || disposition == l.Disposition)
        && closedLines.SetEquals(_scopeLines.Where(l => l.IsRetainedClosed).Select(l => l.Id));

    /// <summary>
    /// A restored backup brought the order back as it was before it was carried out, with its records, and the system removed
    /// them again on the word of the carried-out journal (D29). Its dates are asked of nobody a second time: the journal is
    /// written only for an order that met them. Who carried it out is not in the journal, so it is not known any more. While
    /// something stands in the way of some lines, the others go first: the order says so of each line, and is carried out with the last.
    /// </summary>
    /// <param name="removedLines">Every line the journal says went with the order.</param>
    /// <param name="removals">Those whose record is gone again now.</param>
    /// <param name="restricted">Those of <paramref name="removedLines"/> whose record not everyone could open, just before this.</param>
    /// <param name="carriedOutAtUtc">When the journal says it was carried out.</param>
    public void CarryOutAgain(
        IReadOnlyCollection<Guid> removedLines, IReadOnlyDictionary<Guid, CourtOrderLineRemoval> removals, IReadOnlySet<Guid> restricted,
        DateTime carriedOutAtUtc)
    {
        if (!WasCarriedOutAs(removedLines) || removals.Count == 0 || removals.Keys.Any(id => !removedLines.Contains(id)))
            throw new InvalidOperationException("The order is not as it was when it was carried out.");
        foreach (var line in _scopeLines.Where(l => restricted.Contains(l.Id)))
            line.FoundRestricted();
        foreach (var line in _scopeLines.Where(l => removals.ContainsKey(l.Id)))
            line.DoneAgain(removals[line.Id], carriedOutAtUtc);
        ClearHold();
        ClearProposedClose();
        MarkContentChanged();
        if (_scopeLines.Any(l => removedLines.Contains(l.Id) && l.JournalEntryId is null))
        {
            AddDomainEvent(Changed("partly carried out again after a restored backup"));
            return;
        }
        foreach (var line in _scopeLines.Where(l => !removedLines.Contains(l.Id)))
            line.Done(null, carriedOutAtUtc);
        CarriedOutAtUtc = carriedOutAtUtc;
        RemovalAwaitedSinceUtc = null;
        Status = CourtOrders.CarriedOut;
        AddDomainEvent(Changed("carried out again after a restored backup"));
    }

    /// <summary>
    /// The order was carried out before a restored backup brought its records back, and something stands in the way of removing one of
    /// them, or all, again: from now on the order is the system's to finish (<see cref="IsFinishedBySystem"/>).
    /// </summary>
    /// <param name="removedLines">Every line the journal says went with the order.</param>
    public void AwaitRemovalAgain(IReadOnlyCollection<Guid> removedLines, DateTime nowUtc)
    {
        if (!WasCarriedOutAs(removedLines) || RemovalAwaitedSinceUtc is not null)
            throw new InvalidOperationException("The order is not as it was when it was carried out, or is waited for already.");
        RemovalAwaitedSinceUtc = nowUtc;
        ClearHold();
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("left to the system after a restored backup"));
    }

    /// <summary>
    /// The order was carried out once, and the system is removing its records again after a restore (<see cref="AwaitRemovalAgain"/>,
    /// <see cref="CarryOutAgain"/>): nobody else changes or ends it. A change to its scope would lose which copies left, a close would say
    /// that nothing was done and leave the records, and there is nothing left to hold.
    /// </summary>
    public bool IsFinishedBySystem =>
        CarriedOutAtUtc is null && Status == CourtOrders.Confirmed && (RemovalAwaitedSinceUtc is not null || _scopeLines.Any(l => l.JournalEntryId is not null));

    /// <summary>Refuses a step of a person's on an order that is the system's to finish (<see cref="IsFinishedBySystem"/>).</summary>
    private void EnsureNotFinishedBySystem()
    {
        if (IsFinishedBySystem)
            throw new DomainException("court-order.status",
                "This order was carried out, and a restored backup brought its records back. The system removes them again and finishes the order "
                + "by itself once nothing stands in the way. Until then the order cannot be changed, held, closed or carried out.");
    }

    /// <summary>Every file of the removed records is gone: the order is carried out (D31).</summary>
    public void FilesDeleted()
    {
        if (CarriedOutAtUtc is null || Status != CourtOrders.Confirmed)
            throw new DomainException("court-order.status", "The order has no files left to delete.");
        SetStatus(CourtOrders.CarriedOut);
    }

    /// <summary>Refuses to act on a scope that changed since it was shown (D32).</summary>
    public void EnsureScopeAsShown(Guid scopeVersion)
    {
        if (scopeVersion != ScopeVersion)
            throw new DomainException("court-order.scope.stale", "The scope has changed since it was shown. Read it again before carrying the order out.");
    }

    /// <summary>Puts the order on hold (D7): it cannot be confirmed or carried out, and its date keeps counting.</summary>
    public void Hold(string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        if (!IsOpen)
            throw new DomainException("court-order.status", "The order is closed.");
        if (CarriedOutAtUtc is not null)
            throw new DomainException("court-order.status", "The order has been carried out, so there is nothing left to hold.");
        EnsureNotFinishedBySystem();
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is already on hold.");
        if (!CourtOrders.HoldReasons.Contains(reason))
            throw new DomainException("court-order.hold", $"Use one of: {string.Join(", ", CourtOrders.HoldReasons)}.");
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (reason == CourtOrders.OtherHold && text is null)
            throw new DomainException("court-order.note", "Say why the order is on hold.");
        HoldReason = reason;
        HoldNote = text;
        HeldAtUtc = nowUtc;
        HeldByUserId = byUserId;
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("put on hold"));
    }

    public void ReleaseHold()
    {
        if (!IsOnHold)
            throw new DomainException("court-order.hold", "The order is not on hold.");
        ClearHold();
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("hold released"));
    }

    /// <summary>
    /// Proposes closing the order without an effect (D6): the agency holds nothing it covers, the court was told the order
    /// does not let the records be found, or it was logged in error, denied or reversed before anything was carried out.
    /// The close takes effect when a second person confirms it (<see cref="ConfirmClose"/>): "no records" on an order
    /// to destroy records is the one answer that makes an order vanish with nothing done. Only a petition notice that
    /// never became an order is withdrawn here, in one step.
    /// </summary>
    /// <param name="undecidedCandidates">
    /// As for <see cref="DeclareScopeComplete"/>. "No records" and "cannot identify" need a search that left nothing
    /// undecided (D6, D8); a withdrawal does not look at candidates.
    /// </param>
    public void ProposeClose(string outcome, string? note, Guid byUserId, DateTime nowUtc, int undecidedCandidates)
    {
        if (!CourtOrders.ClosingOutcomes.Contains(outcome))
            throw new DomainException("court-order.status", $"Use one of: {string.Join(", ", CourtOrders.ClosingOutcomes)}.");
        EnsureNotInspection("no second person confirms its close");
        EnsureNotFinishedBySystem();
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (outcome == CourtOrders.Withdrawn)
        {
            if (!IsBeforeCarryOut)
                throw new DomainException("court-order.status", "An order can be withdrawn only before anything was carried out.");
            if (text is null)
                throw new DomainException("court-order.note", "Say why the order is withdrawn.");
        }
        else
        {
            if (Status != CourtOrders.Received)
                throw new DomainException("court-order.status", "Only a received order whose scope is still open can be closed this way.");
            if (_scopeLines.Count > 0)
                throw new DomainException("court-order.scope", "Records are on this order. Take them out of its scope first.");
            EnsureNothingHandledByHand();
            EnsureCandidatesDecided(undecidedCandidates);
        }

        if (outcome == CourtOrders.Withdrawn && Status == CourtOrders.Noticed)
        {
            CloseAs(outcome, text, byUserId, nowUtc);
            return;
        }

        ProposedOutcome = outcome;
        ProposedNote = text;
        ProposedAtUtc = nowUtc;
        ProposedByUserId = byUserId;
        MarkContentChanged();
        AddDomainEvent(Changed("close proposed"));
    }

    /// <summary>
    /// A second person confirms the close they were shown (D6, D32). <paramref name="outcome"/> is the outcome the
    /// confirmer read; a proposal that changed since, or was cancelled, is refused.
    /// </summary>
    /// <param name="undecidedCandidates">As for <see cref="ProposeClose"/>, counted again at confirmation.</param>
    public void ConfirmClose(string outcome, Guid byUserId, bool anotherUserRequired, DateTime nowUtc, int undecidedCandidates)
    {
        if (ProposedOutcome is not { } proposed)
            throw new DomainException("court-order.status", "No close is proposed on this order.");
        if (outcome != proposed)
            throw new DomainException("court-order.scope.stale", "The proposed close has changed since it was shown. Read it again before confirming.");
        if (anotherUserRequired && byUserId == ProposedByUserId)
            throw new DomainException("court-order.second-person", "The close must be confirmed by someone other than the person who proposed it.");
        // The order may have moved on since the proposal only through a change, which clears it; this is a second guard.
        if (proposed != CourtOrders.Withdrawn && (Status != CourtOrders.Received || _scopeLines.Count > 0))
            throw new DomainException("court-order.status", "The order can no longer be closed this way.");
        if (proposed == CourtOrders.Withdrawn && !IsBeforeCarryOut)
            throw new DomainException("court-order.status", "An order can be withdrawn only before anything was carried out.");
        if (proposed != CourtOrders.Withdrawn)
        {
            EnsureNothingHandledByHand();
            EnsureCandidatesDecided(undecidedCandidates);
        }
        CloseAs(proposed, ProposedNote, byUserId, nowUtc);
    }

    /// <summary>
    /// A record set aside as <see cref="CourtOrders.HandledByHand"/> is one the order reaches (PR 3b), so the agency does
    /// hold a record it covers: the order is not closed as no records or cannot identify while such a set-aside stands.
    /// </summary>
    private void EnsureNothingHandledByHand()
    {
        if (_setAsides.Any(a => a.Reason == CourtOrders.HandledByHand))
            throw new DomainException("court-order.scope",
                "A record set aside from this order is one it reaches, handled outside the register, so the order cannot be "
                + "closed as no records or cannot identify. Take that set-aside back first.");
    }

    /// <summary>Takes back a proposed close.</summary>
    public void CancelProposedClose()
    {
        if (ProposedOutcome is null)
            throw new DomainException("court-order.status", "No close is proposed on this order.");
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("proposed close cancelled"));
    }

    /// <summary>Refuses a change made against an older version (#278), and every change of an order the register has reduced (D28).</summary>
    public void EnsureVersion(Guid? expected)
    {
        EnsureNotReduced();
        EnsureRetainedLineVersion(expected);
    }

    /// <summary>
    /// The same for a step of a record retained and closed: its line goes on until somebody ends it, also on an order that is reduced (D16).
    /// </summary>
    public void EnsureRetainedLineVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("court order");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    /// <summary>
    /// The journal's entry about the person moves no version by itself: where the order's own answer changed too, whoever changed it says so, and where somebody only
    /// has to look, a new version would tell of that to those who are not asked (<see cref="RecordsRemovedElsewhere"/>).
    /// </summary>
    public bool IsSavedSeparately(string column) => column == nameof(PersonJournalEntryId);

    private CourtOrderKind Kind() =>
        CourtOrderKinds.FindAny(KindCode) ?? throw new DomainException("court-order.kind", "The order's kind is not known.");

    /// <summary>
    /// Refuses a change once the order is carried out, closed or the system's to finish. Asked before a request looks at a line or a record too: a line may be
    /// hidden from the caller by then, and a refusal that turned on it would say which record it is on.
    /// </summary>
    public void EnsureBeforeCarryOut()
    {
        EnsureNotFinishedBySystem();
        if (!IsBeforeCarryOut)
            throw new DomainException("court-order.status", "The order can no longer be changed.");
    }

    private CourtOrderScopeLine Line(Guid lineId) =>
        _scopeLines.FirstOrDefault(l => l.Id == lineId)
        ?? throw new DomainException("court-order.record", "That record is not on this order.");

    private const string IdentityUnsaid = "A line in this scope does not say how the person came to be named on the record. Change the line and say so.";

    /// <summary>A line that was added before it was asked which mistake it is about has to say so before anybody approves it (D17).</summary>
    public void EnsureIdentitiesSaid()
    {
        if (_scopeLines.Any(l => CourtOrders.NeedsIdentityBasis(l.Disposition) && l.IdentityBasis is null))
            throw new DomainException(CourtOrders.IdentityCode, IdentityUnsaid);
    }

    private CourtOrderSetAside SetAsideOf(Guid setAsideId) =>
        _setAsides.FirstOrDefault(a => a.Id == setAsideId)
        ?? throw new DomainException("court-order.record", "That record is not set aside on this order.");

    /// <summary>
    /// D8: nothing the search found is left undecided. The refusal gives the count and nothing else (D25: no person, number
    /// or record type).
    /// </summary>
    private static void EnsureCandidatesDecided(int undecidedCandidates)
    {
        if (undecidedCandidates > 0)
            throw new DomainException("court-order.candidates-undecided",
                undecidedCandidates == 1
                    ? "One record the search found is still undecided: put it in the scope or set it aside."
                    : $"{undecidedCandidates} records the search found are still undecided: put each in the scope or set it aside.");
    }

    private void CloseAs(string outcome, string? note, Guid? byUserId, DateTime nowUtc)
    {
        ClearHold();
        ClearProposedClose();
        ClosedAtUtc = nowUtc;
        ClosedByUserId = byUserId;
        ClosedNote = note;
        SetStatus(outcome);
    }

    private void ClearHold()
    {
        HoldReason = null;
        HoldNote = null;
        HeldAtUtc = null;
        HeldByUserId = null;
    }

    private void ClearProposedClose()
    {
        ProposedOutcome = null;
        ProposedNote = null;
        ProposedAtUtc = null;
        ProposedByUserId = null;
    }

    private static void RequireCourtFor(string? receivedFrom, string? court)
    {
        if (court is null && CourtOrders.NeedsCourt(receivedFrom))
            throw new DomainException("court-order.court", "Name the court.");
    }

    private void ApplyDetails(CourtOrderKind kind, CourtOrderDetails details, string? receivedFrom, DateOnly today)
    {
        var court = Clean(details.Court, CourtOrders.CourtMaxLength, "court-order.court");
        RequireCourtFor(receivedFrom, court);
        var subject = Clean(details.SubjectName, CourtOrders.SubjectNameMaxLength, "court-order.subject")
            ?? throw new DomainException("court-order.subject", "Give the person's name as the order states it.");
        var authority = Clean(details.Authority, CourtOrders.AuthorityMaxLength, "court-order.authority");
        if (kind.NeedsAuthority && authority is null)
            throw new DomainException("court-order.authority", "Cite the law the order itself cites.");
        if (details.ReturnOnly && kind.Effect != CourtOrders.Remove)
            throw new DomainException("court-order.kind", "Only an order to destroy records can be return-only.");
        foreach (var (date, what) in new[] { (details.SignedOn, "signed"), (details.FinalOn, "final") })
        {
            if (date is { } d && d > today)
                throw new DomainException("court-order.date", $"The order cannot be {what} on a day that has not come yet.");
        }
        if (details.SignedOn is { } signedOn && details.FinalOn is { } finalOn && finalOn < signedOn)
            throw new DomainException("court-order.date", "The order cannot be final before the day it was signed.");
        if (details.SubjectDateOfBirth is { } dob && dob > today)
            throw new DomainException("court-order.date", "The date of birth cannot be in the future.");
        if (ReceivedOn is { } received && details.SignedOn is { } signed && signed > received)
            throw new DomainException("court-order.date", "The order cannot be signed after the day it was received.");

        Court = court;
        CauseNumber = Clean(details.CauseNumber, CourtOrders.CauseNumberMaxLength, "court-order.cause");
        County = Clean(details.County, CourtOrders.CountyMaxLength, "court-order.county");
        SignedOn = details.SignedOn;
        FinalOn = details.FinalOn;
        SubjectName = subject;
        SubjectDateOfBirth = details.SubjectDateOfBirth;
        Authority = kind.NeedsAuthority ? authority : null;
        ReturnOnly = details.ReturnOnly;
    }

    private void ApplyReceipt(CourtOrderKind kind, CourtOrderReceipt receipt, int targetDays, DateOnly today)
    {
        if (receipt.ReceivedOn > today)
            throw new DomainException("court-order.date", "The order cannot be received on a day that has not come yet.");
        if (SignedOn is { } signed && signed > receipt.ReceivedOn)
            throw new DomainException("court-order.date", "The order cannot be received before the day it was signed.");
        if (!CourtOrders.Senders.Contains(receipt.From))
            throw new DomainException("court-order.receipt", $"Say who sent it: {string.Join(", ", CourtOrders.Senders)}.");
        if (!CourtOrders.Methods.Contains(receipt.By))
            throw new DomainException("court-order.receipt", $"Say how it arrived: {string.Join(", ", CourtOrders.Methods)}.");
        if (targetDays < 1)
            throw new ArgumentOutOfRangeException(nameof(targetDays));

        ReceivedOn = receipt.ReceivedOn;
        ReceivedFrom = receipt.From;
        ReceivedBy = receipt.By;

        // D9: the law's date where the kind's law gives a count, else the agency's target, labelled as one. A date the
        // clerk set by hand is kept only while it still fits.
        StatutoryDueOn = CourtOrderDates.StatutoryDueOn(kind.DateRule, receipt.ReceivedOn);
        NoticeDueOn = CourtOrderDates.NoticeDueOn(kind.DateRule, receipt.ReceivedOn);
        var keepHandDate = DueSetByHand && DueOn is { } hand && hand >= receipt.ReceivedOn
                           && (StatutoryDueOn is not { } law || hand <= law);
        if (!keepHandDate)
        {
            DueOn = StatutoryDueOn ?? CourtOrderDates.TargetDueOn(receipt.ReceivedOn, targetDays);
            DueSetByHand = false;
            DueNote = null;
        }
        DueBasis = StatutoryDueOn is null ? CourtOrders.AgencyTargetBasis : kind.DateRule.Basis;
    }

    private CourtOrderMatter AddMatterCore(CourtOrderMatterDetails details, DateOnly today)
    {
        if (_matters.Count >= CourtOrders.MaxMatters)
            throw new DomainException("court-order.matter", $"An order lists at most {CourtOrders.MaxMatters} matters.");
        var description = Clean(details.Description, CourtOrders.MatterDescriptionMaxLength, "court-order.matter")
            ?? throw new DomainException("court-order.matter", "Say what the matter is, as the order lists it.");
        if (details.ArrestOrConductOn is { } on && on > today || details.OffenseOn is { } offense && offense > today)
            throw new DomainException("court-order.date", "A matter's dates cannot be in the future.");

        var matter = new CourtOrderMatter(Id, details with
        {
            Description = description,
            CaseNumber = Clean(details.CaseNumber, CourtOrders.CauseNumberMaxLength, "court-order.matter"),
            ArrestingAgency = Clean(details.ArrestingAgency, CourtOrders.ArrestingAgencyMaxLength, "court-order.matter"),
            StateTrackingNumber = Clean(details.StateTrackingNumber, CourtOrders.TrackingNumberMaxLength, "court-order.matter"),
        });
        _matters.Add(matter);
        return matter;
    }

    /// <summary>
    /// Refuses a disposition that the order's effect does not allow on a record of this type. The application asks it before it looks at who is on
    /// the record: what is refused anyway must not tell that on the way.
    /// </summary>
    public void EnsureDispositionAllowed(string recordType, string disposition)
    {
        var allowed = CourtOrders.AllowedDispositions(Effect, recordType, ReturnOnly);
        if (!allowed.Contains(disposition))
            throw new DomainException("court-order.disposition",
                allowed.Count == 0
                    ? "This kind of order does not reach that kind of record."
                    : $"For this record, use one of: {string.Join(", ", allowed)}.");
    }

    private void Decide(
        CourtOrderScopeLine line, string disposition, Guid? personNameId, string? note, bool? retainClosed, string? instruction,
        string? instructionNeededBecause, IReadOnlyCollection<Guid>? involvementIds, CourtOrderIdentity? identity)
    {
        EnsureDispositionAllowed(line.RecordType, disposition);

        var needsPerson = CourtOrders.NeedsPerson(disposition, line.RecordType);
        if (needsPerson && (personNameId is null || personNameId == Guid.Empty))
            throw new DomainException("court-order.person", "Name the person the order concerns on this record.");

        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        if (CourtOrders.NeedsNote(disposition) && text is null)
            throw new DomainException("court-order.note",
                disposition switch
                {
                    CourtOrders.Retain => "Quote the order's retention clause.",
                    CourtOrders.Obliterate => "Say why removing the whole record is impracticable; the court is told so.",
                    _ => "Say why the record is exempt.",
                });
        // D12, D14: the adviser's instruction, whatever the disposition, in its own field: a retained or obliterated line's
        // note is the court's clause or reason and does not stand for it (the owner, 6 December 2026). The reason is the
        // refusal's text.
        var instructionText = Clean(instruction, CourtOrders.InstructionMaxLength, "court-order.instruction");
        if (instructionNeededBecause is not null && instructionText is null)
            throw new DomainException("court-order.instruction", instructionNeededBecause);
        if (disposition == CourtOrders.Retain && retainClosed is null)
            throw new DomainException("court-order.disposition", "Say whether the retained record is closed or stays in ordinary use.");

        var needsInvolvements = CourtOrders.NeedsInvolvements(disposition, line.RecordType);
        var involvements = needsInvolvements ? (involvementIds ?? []).Distinct().ToList() : [];
        if (needsInvolvements && (involvementIds is null || involvements.Contains(Guid.Empty)))
            throw new DomainException(CourtOrders.InvolvementCode, "Say which of the person's entries on the report are taken off it.");
        if (involvements.Count > CourtOrders.MaxLineInvolvements)
            throw new DomainException(CourtOrders.InvolvementCode, $"A line takes at most {CourtOrders.MaxLineInvolvements} entries off a report.");

        var mistake = CourtOrders.NeedsIdentityBasis(disposition) ? Identity(line, personNameId!.Value, identity) : null;
        if (mistake?.SubstituteNameId is { } substitute && RemovesName(substitute))
            throw new DomainException(CourtOrders.SubstituteCode,
                "This order removes the name record of whoever takes the person's place on a record. Pick another, or leave that name record out of the order.");

        // Whose record a line of an inspection order is was said by a step of its own (NamePersonOfInspectionLine), and stays said.
        line.Decide(disposition, needsPerson ? personNameId : disposition == CourtOrders.Inspect ? line.PersonNameId : null, text,
            disposition == CourtOrders.Retain ? retainClosed : null, instructionText, involvements, mistake);
    }

    /// <summary>
    /// Whether the order removes this name record, which then cannot take a wrongly named person's place on one of its lines (D17). A name record that is
    /// put on the order after it was picked is not refused, since that would tell whoever adds it what a line says that they may not read: the
    /// scope waits instead, as for a name record that was deleted.
    /// </summary>
    public bool RemovesName(Guid nameId) =>
        _scopeLines.Any(l => l.RecordType == CourtOrders.NameRecord && l.RecordId == nameId && l.Disposition == CourtOrders.Remove);

    /// <summary>D17: which mistake it was, always said; who takes the person's place, or that nobody knows; and of an arrest, whether a protection order is wrong too.</summary>
    private static CourtOrderIdentity Identity(CourtOrderScopeLine line, Guid personNameId, CourtOrderIdentity? identity)
    {
        if (identity?.Basis is not { } basis || !CourtOrders.IdentityBases.Contains(basis))
            throw new DomainException(CourtOrders.IdentityCode,
                $"Say how the person came to be named on this record: {string.Join(", ", CourtOrders.IdentityBases)}.");
        if (identity.SubstituteNameId == Guid.Empty || identity.SubstituteNameId == personNameId)
            throw new DomainException(CourtOrders.SubstituteCode, CourtOrders.SamePersonNote);
        return line.RecordType == CourtOrders.ArrestRecord ? identity : identity with { ProtectionOrderNamedWrongPerson = null };
    }

    private void ScopeChanged(string what)
    {
        ClearProposedClose();
        ScopeVersion = Guid.NewGuid();
        MarkContentChanged();
        AddDomainEvent(Changed(what));
        if (Status is CourtOrders.Scoped or CourtOrders.Confirmed)
        {
            ClearScopeSteps();
            var from = Status;
            Status = CourtOrders.Received;
            AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, Status));
        }
    }

    /// <summary>
    /// What a scope is judged against: who the order is about, which court and cause, the law it cites and whether it
    /// is return-only. The day it became final and a hearing date are not part of it: they are typed later and change
    /// nothing about which records the order reaches.
    /// </summary>
    private (string?, string?, string?, DateOnly?, string, DateOnly?, string?, bool) WhatTheOrderSays() =>
        (Court, CauseNumber, County, SignedOn, SubjectName, SubjectDateOfBirth, Authority, ReturnOnly);

    /// <summary>
    /// A scope is declared and confirmed against what the order says, so a correction to that, or to its matters,
    /// opens a scope that was declared or confirmed again, as a change to the scope itself does (D32): it is declared
    /// against the corrected order and confirmed by someone else. Otherwise the person who made the order about
    /// someone else could confirm, alone, a scope nobody had judged against it.
    /// </summary>
    private void WhatTheOrderSaysChanged()
    {
        // Also while the scope is open: what was answered for a text of a record that stays (D23, B8) was answered about the order as it read then, and a
        // scope opened again keeps its version until something changes (reopening it by hand, or putting a text's record on an order that seals).
        ScopeVersion = Guid.NewGuid();
        if (Status is not (CourtOrders.Scoped or CourtOrders.Confirmed))
            return;
        ClearScopeSteps();
        var from = Status;
        Status = CourtOrders.Received;
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, Status));
    }

    private void ClearScopeSteps()
    {
        ScopedAtUtc = null;
        ScopedByUserId = null;
        ConfirmedAtUtc = null;
        ConfirmedByUserId = null;
    }

    private void SetStatus(string status)
    {
        ClearProposedClose();
        var from = Status;
        Status = status;
        // It holds no evidence any more, so nothing is asked of what it leaves to another order.
        if (!IsOpen)
            EvidenceLeftItemIds = null;
        MarkContentChanged();
        AddDomainEvent(new CourtOrderStatusChangedDomainEvent(Id, Year, Number, from, status));
    }

    private CourtOrderChangedDomainEvent Changed(string what) => new(Id, Year, Number, what);

    private static string? Clean(string? value, int maxLength, string code)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: var length } && length > maxLength)
            throw new DomainException(code, $"At most {maxLength} characters.");
        return trimmed;
    }
}
