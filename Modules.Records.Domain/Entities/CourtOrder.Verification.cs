using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A letter about an order that went out: which one, when and how (roadmap 1.20, D10). The paper itself is printed from the order and never kept here, and
/// who recorded it is in the audit trail. Kept when the order is reduced (D28): a kind, a day and a method say nothing of the person.
/// </summary>
public sealed class CourtOrderLetter
{
    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>One of <see cref="CourtOrders.LetterKinds"/>. An order has one row of each kind at most.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The day it went, on the agency's calendar.</summary>
    public DateOnly SentOn { get; private set; }

    /// <summary>One of <see cref="CourtOrders.Methods"/>.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary>
    /// It answered the order as it first arrived, and a corrected one came after it (<see cref="CourtOrder.ReceiveOrder"/>, D6): what the law asks for now is
    /// not answered by it. Its day does not say so, since both can be of one day.
    /// </summary>
    public bool IsOfEarlierReceipt { get; private set; }

    private CourtOrderLetter() { }

    internal CourtOrderLetter(Guid orderId, string kind, DateOnly sentOn, string method) =>
        (Id, OrderId, Kind, SentOn, Method) = (Guid.NewGuid(), orderId, kind, sentOn, method);

    internal void Replace(DateOnly sentOn, string method) => (SentOn, Method, IsOfEarlierReceipt) = (sentOn, method, false);

    /// <summary>A corrected order arrived after it.</summary>
    internal void OrderCameAgain() => IsOfEarlierReceipt = true;
}

/// <summary>What the caller has to know to reduce an order (<see cref="CourtOrder.IsReduced"/>).</summary>
/// <param name="KeepsCourtReference">The agency's <c>CourtOrderKeepsCourtReference</c>: the court and the cause number stay.</param>
/// <param name="RetainedPeople">
/// By line, whose record is retained and closed: the name record the order's person was matched to on it. The order forgets the person, and somebody still
/// has to be told when the person is arrested again (D16).
/// </param>
public sealed record CourtOrderReduction(bool KeepsCourtReference, IReadOnlyDictionary<Guid, Guid> RetainedPeople)
{
    private static readonly IReadOnlyDictionary<Guid, Guid> Nobody = new Dictionary<Guid, Guid>();

    /// <summary>
    /// The cases that were set aside, each of a report the order takes a person out of. Nothing else says that the order left such a case as it is, and the
    /// check of the audit trail would take what was done to it for something the order had emptied.
    /// </summary>
    public IReadOnlySet<Guid> CasesLeft { get; init; } = new HashSet<Guid>();

    /// <summary>For an order that keeps no record closed.</summary>
    public static CourtOrderReduction Of(bool keepsCourtReference) => new(keepsCourtReference, Nobody);
}

/// <summary>
/// How an order ends once it is carried out, or once nothing was found (roadmap 1.20 PR 10a; specification 3.3, D10, D27, D28 and amendment B15 (f)): the
/// letters it owes are recorded as sent, somebody verifies it, and the register forgets the person of an order that took records away.
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>What the trail says when an order that found no records ends (D28). One that was carried out says that it is verified.</summary>
    private const string Ended = "ended";

    private readonly List<CourtOrderLetter> _letters = [];

    /// <summary>The letters that were recorded as sent.</summary>
    public IReadOnlyList<CourtOrderLetter> Letters => _letters.AsReadOnly();

    /// <summary>
    /// The order has ended and the register no longer knows whom it was about (D28): the name, the date of birth, the court and its cause number, the
    /// matters, the records set aside and everything that was typed are gone. Its number, kind, dates, steps, counts and letters stay, and so does each
    /// line's record type and internal id, which the carried-out journal is compared with, and the internal id of a case left as it is on a report that has a
    /// line (<see cref="CourtOrderReduction.CasesLeft"/>). It takes no change any more, but for the steps of a record
    /// retained and closed.
    /// </summary>
    public bool IsReduced { get; private set; }

    /// <summary>
    /// The entry of the carried-out journal that says the order was reduced, by which a restored backup that has it whole is reduced again (D29). Null for an
    /// order that was reduced again without one that can be relied on.
    /// </summary>
    public Guid? ReductionJournalEntryId { get; private set; }

    /// <summary>
    /// When the last of what the order took was gone, where that was not in the transaction that carried it out: a file deleted afterwards, what a request
    /// that was running then wrote, or what a restored backup had brought back. A backup made before then can still hold it, so the certificate counts the
    /// last day of the backups from here (D27). Written by the system beside the order's own version: nothing that somebody was shown changes with it.
    /// </summary>
    public DateTime? LastClearedAtUtc { get; private set; }

    /// <summary>
    /// The letters that can be recorded on the order as it stands, whether the law asks for them or not: those that say what became of it, and the
    /// certificate of one that was carried out. One that is verified and stays whole can still have its certificate printed (<see cref="EnsureCertificatePossible"/>),
    /// so that it went can be recorded too.
    /// </summary>
    public IReadOnlyList<string> PossibleLetters
    {
        get
        {
            if (IsInspection || IsReduced || IsPersonForgotten)
                return [];
            switch (Status)
            {
                case CourtOrders.NoRecords:
                    return [CourtOrders.NoRecordsLetter];
                case CourtOrders.CannotIdentify:
                    return [CourtOrders.CannotIdentifyLetter];
                case CourtOrders.CarriedOut:
                    var letters = new List<string>();
                    // An order can seal nothing, where it reaches none of the records on it (B15 (e)): there is no seal to tell the court of.
                    if (!IsLifted && _scopeLines.Any(l => l.Disposition == CourtOrders.Seal))
                        letters.Add(CourtOrders.SealingVerifiedLetter);
                    if (_scopeLines.Any(l => l.Disposition == CourtOrders.Remove))
                        letters.Add(CourtOrders.ReturnOfRecordsLetter);
                    if (_scopeLines.Any(l => l.Disposition == CourtOrders.Obliterate))
                        letters.Add(CourtOrders.ObliterationLetter);
                    letters.Add(CourtOrders.CertificateLetter);
                    return letters;
                case CourtOrders.Verified:
                    return [CourtOrders.CertificateLetter];
                default:
                    return [];
            }
        }
    }

    /// <summary>
    /// The letters the law of the order's kind asks for and nobody recorded as sent since the order arrived (D10). None for a kind with no law on file, and
    /// none for a sealing order that was lifted before its letter went, or that sealed nothing: there is no seal to verify.
    /// </summary>
    public IReadOnlyList<string> LettersOwed
    {
        get
        {
            var owes = CourtOrderKinds.FindAny(KindCode)?.OwesLetters;
            return owes is null ? [] : [.. PossibleLetters.Where(k => owes.Contains(k) && !_letters.Any(l => l.Kind == k && !l.IsOfEarlierReceipt))];
        }
    }

    /// <summary>Whether the search is asked again before the order ends (B15 (f)): the letter of a sealing order says that every record is sealed.</summary>
    public bool EndWaitsForCandidates => Effect == CourtOrders.Seal && !IsLifted && Status == CourtOrders.CarriedOut;

    /// <summary>
    /// What still has to happen before the order can be verified (D27): each one of <see cref="CourtOrders.VerificationWaits"/>, and empty for one that can
    /// be, or has ended.
    /// </summary>
    /// <param name="undecidedCandidates">What the search finds now that nobody decided; it holds up a sealing order alone.</param>
    /// <param name="filesWait">
    /// Whether a file of a removed record waits to be deleted. One can also be found once the order is said to be carried out: a request that was running
    /// then had stored it.
    /// </param>
    public IReadOnlyList<string> VerificationWaitsFor(int undecidedCandidates, bool filesWait)
    {
        if (IsReduced || IsInspection || (CarriedOutAtUtc is null && !IsFinishedBySystem && Status != CourtOrders.NoRecords))
            return [];
        var waits = new List<string>();
        if (IsFinishedBySystem)
            waits.Add(CourtOrders.WaitsForRestore);
        else if (FilesAreLeft(filesWait))
            waits.Add(CourtOrders.WaitsForFiles);
        if (!IsFinishedBySystem && _scopeLines.Any(l => l.DoneAtUtc is null))
            waits.Add(CourtOrders.WaitsForLines);
        if (EndWaitsForCandidates && undecidedCandidates > 0)
            waits.Add(CourtOrders.WaitsForCandidates);
        if (LettersOwed.Count > 0)
            waits.Add(CourtOrders.WaitsForLetters);
        return waits;
    }

    /// <summary>Whether a file of a record the order removed is still there: the order waits for its first ones, or another was found since.</summary>
    private bool FilesAreLeft(bool filesWait) =>
        CarriedOutAtUtc is not null && (Status == CourtOrders.Confirmed || (filesWait && Status == CourtOrders.CarriedOut));

    /// <summary>
    /// Refuses a letter the order cannot send as it stands, before it is printed or recorded. The one that says every record is sealed waits for each record
    /// found since the order was carried out (B15 (f)); each letter of an order that was carried out waits for the last file, since it says what is gone.
    /// </summary>
    /// <param name="undecidedCandidates">As for <see cref="VerificationWaitsFor"/>.</param>
    /// <param name="filesWait">As for <see cref="VerificationWaitsFor"/>.</param>
    public void EnsureLetterPossible(string kind, int undecidedCandidates, bool filesWait)
    {
        if (!CourtOrders.LetterKinds.Contains(kind))
            throw new DomainException(CourtOrders.LetterCode, $"Use one of: {string.Join(", ", CourtOrders.LetterKinds)}.");
        EnsureNotReduced();
        EnsurePersonKnown();
        EnsureNotInspection("no letter is owed for it");
        EnsureNotFinishedBySystem();
        if (FilesAreLeft(filesWait))
            throw new DomainException("court-order.status", "Files of the removed records are still being deleted. The letter can go once they are gone.");
        if (PossibleLetters.Contains(kind))
        {
            if (kind == CourtOrders.SealingVerifiedLetter)
                EnsureFoundSinceDecided(undecidedCandidates);
            return;
        }
        throw Status switch
        {
            CourtOrders.CarriedOut or CourtOrders.NoRecords or CourtOrders.CannotIdentify =>
                new DomainException(CourtOrders.LetterCode, $"\"{CourtOrders.LetterLabel(kind)}\" does not fit how this order ended."),
            CourtOrders.Verified => new DomainException("court-order.status", "The order is verified already. Only its certificate can still go."),
            _ => new DomainException("court-order.status",
                "A letter goes once the order is carried out, or once its close as no records or cannot identify is confirmed."),
        };
    }

    /// <summary>
    /// Refuses the certificate of an order that has none (D27): one that is not carried out to the last file, or whose person the register has forgotten. One that
    /// restricts or seals has it after it is verified and after it is lifted as well.
    /// </summary>
    /// <param name="filesWait">As for <see cref="VerificationWaitsFor"/>.</param>
    public void EnsureCertificatePossible(bool filesWait)
    {
        EnsureNotReduced();
        EnsurePersonKnown();
        EnsureNotInspection("no certificate is made of it");
        EnsureNotFinishedBySystem();
        if (FilesAreLeft(filesWait))
            throw new DomainException("court-order.status", "Files of the removed records are still being deleted. The certificate can be printed once they are gone.");
        if (Status is not (CourtOrders.CarriedOut or CourtOrders.Verified))
            throw new DomainException("court-order.status", "Only an order that was carried out has a certificate.");
    }

    /// <summary>
    /// Records that a letter went (D10); recorded again, the day and the method are replaced. The letter of an order that found no records ends it, and the
    /// register forgets the person (D28).
    /// </summary>
    /// <param name="today">Today on the agency's calendar.</param>
    /// <param name="undecidedCandidates">As for <see cref="VerificationWaitsFor"/>: the letter that says every record is sealed waits for them (B15 (f)).</param>
    /// <param name="filesWait">As for <see cref="VerificationWaitsFor"/>.</param>
    public void RecordLetter(
        string kind, DateOnly sentOn, string method, DateOnly today, int undecidedCandidates, bool filesWait, bool keepsCourtReference)
    {
        EnsureLetterPossible(kind, undecidedCandidates, filesWait);
        if (!CourtOrders.Methods.Contains(method))
            throw new DomainException(CourtOrders.LetterCode, $"Use one of: {string.Join(", ", CourtOrders.Methods)}.");
        if (sentOn > today)
            throw new DomainException("court-order.date", "The day the letter was sent cannot be in the future.");
        if (sentOn < ReceivedOn)
            throw new DomainException("court-order.date", "The letter cannot have been sent before the order was received.");

        if (_letters.Find(l => l.Kind == kind) is { } earlier)
        {
            if ((earlier.SentOn, earlier.Method, earlier.IsOfEarlierReceipt) == (sentOn, method, false))
                return;
            earlier.Replace(sentOn, method);
        }
        else
        {
            _letters.Add(new CourtOrderLetter(Id, kind, sentOn, method));
        }
        MarkContentChanged();
        AddDomainEvent(Changed("letter recorded as sent"));
        if (Status == CourtOrders.NoRecords && LettersOwed.Count == 0 && CourtOrders.ForgetsPerson(Effect, Status))
        {
            AddDomainEvent(Changed(Ended));
            Reduce(CourtOrderReduction.Of(keepsCourtReference));
        }
    }

    /// <summary>
    /// Somebody verifies that the order is done (D27): every line carried out, every file gone, the owed letters sent. One person does it; what is beyond the
    /// system's reach is on the certificate and does not hold the order open. An order that took records away, or took a person out of them, is reduced, and so is
    /// one whose every record another order removed (B11 (4)). An order that found no records and owes no letter ends the same way, and keeps its status.
    /// </summary>
    /// <param name="undecidedCandidates">As for <see cref="VerificationWaitsFor"/>.</param>
    /// <param name="filesWait">As for <see cref="VerificationWaitsFor"/>.</param>
    public void Verify(int undecidedCandidates, bool filesWait, CourtOrderReduction reduction, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotReduced();
        EnsureNotInspection("there is nothing to verify");
        EnsureNotFinishedBySystem();
        var waits = VerificationWaitsFor(undecidedCandidates, filesWait);
        if (waits.Contains(CourtOrders.WaitsForFiles))
            throw new DomainException("court-order.status", "Files of the removed records are still being deleted. The order can be verified once they are gone.");
        if (Status != CourtOrders.CarriedOut && !(Status == CourtOrders.NoRecords && CourtOrders.ForgetsPerson(Effect, Status)))
            throw new DomainException("court-order.status", IsOpen ? "Only an order that was carried out can be verified." : "The order has already ended.");
        if (waits.Contains(CourtOrders.WaitsForLines))
            throw new DomainException("court-order.scope", "A record on this order has not been dealt with yet.");
        if (EndWaitsForCandidates)
            EnsureFoundSinceDecided(undecidedCandidates);
        if (LettersOwed is [var owed, ..])
            throw new DomainException(CourtOrders.LetterCode, $"The law asks for a letter that is not recorded as sent yet: {CourtOrders.LetterLabel(owed)}.");

        if (Status == CourtOrders.CarriedOut)
            CloseAs(CourtOrders.Verified, null, byUserId, nowUtc);
        else
            AddDomainEvent(Changed(Ended));
        // A line that lost its person while the order was open kept their name for the journal of its carry-out.
        _scopeLines.FindAll(l => l.IsPersonOut && !CourtOrders.TakesAway(l.Disposition)).ForEach(l => l.NameNobody());
        if (CourtOrders.ForgetsPerson(Effect, Status) || HasNoRecordLeft)
            Reduce(reduction);
        else
            ForgetWhereNobodyIsLeft(reduction.KeepsCourtReference, byUserId, nowUtc);
    }

    /// <summary>
    /// Decides records the search finds since the order was carried out, which the order does not cover (B15 (f)): the records are left as they are, and the
    /// scope is not opened again. One the order does cover needs a further order, logged from the same paper. What was decided before the order was carried
    /// out stays as it was; what was set aside since can be decided again.
    /// </summary>
    /// <param name="records">Records its search finds now that the caller may open.</param>
    public void SetAsideFoundSince(IReadOnlyCollection<CourtOrderRecordRef> records, string reason, string? note, Guid byUserId, DateTime nowUtc)
    {
        EnsureNotReduced();
        EnsureNotInspection("no record is set aside from it");
        EnsureNotFinishedBySystem();
        if (Status != CourtOrders.CarriedOut || CarriedOutAtUtc is not { } carriedOut)
            throw new DomainException("court-order.status", "Only an order that is carried out and not yet verified has records found since.");
        if (records.Any(r => SetAsideFor(r) is { } earlier && !(earlier.SetAsideAtUtc > carriedOut)))
            throw new DomainException("court-order.set-aside", "A record that was set aside before the order was carried out stays as it was decided.");
        Leave(records, reason, note, byUserId, nowUtc);
        MarkContentChanged();
        AddDomainEvent(Changed("records found since the order was carried out set aside"));
    }

    /// <summary>
    /// The register forgets the person (D28). What stays of a line is what the carried-out journal is compared with after a restore; a line whose record the
    /// order lets the agency keep stays as it is, because it says why that record is closed and until when (D16).
    /// </summary>
    /// <remarks>
    /// The trail says who ended the order and when, whichever step did it: the move to verified, or that an order which found no records ended. It has no row that
    /// says the person was forgotten. Of an order that found no records nothing else there says what the order asked for (D25).
    /// </remarks>
    private void Reduce(CourtOrderReduction reduction)
    {
        ForgetSubject(reduction.KeepsCourtReference);
        ForgetAuthority();
        // Of an order that marked its records, or let somebody look at them: only one that has no record left comes here.
        Lift?.Reduce();
        (InspectorName, InspectionPurpose, InspectionReleasedTo, EvidenceLeftItemIds) = (null, null, null, null);
        _inspectionPrints.Clear();
        _setAsides.RemoveAll(a => a.RecordType != CourtOrders.CaseRecord || !reduction.CasesLeft.Contains(a.RecordId));
        foreach (var left in _setAsides)
            left.Reduce();
        foreach (var line in _scopeLines)
        {
            // Nothing was retained under an order that was never carried out.
            if (CarriedOutAtUtc is null)
                line.Empty();
            else if (line.Disposition != CourtOrders.Retain)
                line.Reduce();
            else if (line is { KeepsClosed: true, IsPersonOut: false } && reduction.RetainedPeople.TryGetValue(line.Id, out var person))
                line.KeepPerson(person);
        }
        IsReduced = true;
        ForgetRetentionOfThoseOut();
        // Whose person is where matters no more, but on a line about a record that stays: one kept closed (D16), or one that somebody was let look at.
        PersonStateToJournal &= CarriedOutAtUtc is not null && _scopeLines.Exists(l => l.PersonGone is not null);
        MarkContentChanged();
    }

    /// <summary>Whom the order is about, the court's paper, and all that was typed about either: what every order loses whose person the register forgets.</summary>
    private void ForgetSubject(bool keepsCourtReference)
    {
        (SubjectName, SubjectDateOfBirth) = (string.Empty, null);
        if (!keepsCourtReference)
            (Court, CauseNumber) = (null, null);
        (County, SignedOn, FinalOn, HearingOn, ReturnOnly) = (null, null, null, null, false);
        (DueNote, ClosedNote) = (null, null);
        ClearHold();
        ClearProposedClose();
        _matters.Clear();
    }

    /// <summary>
    /// The law a reduced order rests on goes with the rest, but not while one of its lines keeps a record closed: every print of that record names the law
    /// it is closed by (B9), and for a kind no state defines this is the only place that has it.
    /// </summary>
    private void ForgetAuthority()
    {
        if (!_scopeLines.Any(l => l.KeepsClosed))
            Authority = null;
    }

    /// <summary>
    /// The carried-out journal says in this entry that the order was reduced: named with the reduction, in its save, so that an entry no order names is known
    /// for an attempt that was undone.
    /// </summary>
    public void ReductionSaidBy(Guid journalEntryId)
    {
        if (!IsReduced || ReductionJournalEntryId is not null || journalEntryId == Guid.Empty)
            throw new InvalidOperationException("Only an order that is reduced has one entry that says so.");
        ReductionJournalEntryId = journalEntryId;
    }

    /// <summary>Refuses what cannot be asked of an order the register has reduced (D28): what it would be read from is gone.</summary>
    public void EnsureNotReduced()
    {
        if (IsReduced)
            throw new DomainException(CourtOrders.ReducedCode,
                "This order has ended, and the register no longer keeps whom it was about. Nothing on it can be changed.");
    }

    /// <summary>As for <see cref="EnsureCandidatesDecided"/>, on an order whose scope is done: the refusal gives the count and nothing else.</summary>
    private static void EnsureFoundSinceDecided(int undecidedCandidates)
    {
        if (undecidedCandidates > 0)
            throw new DomainException("court-order.candidates-undecided",
                (undecidedCandidates == 1
                    ? "The search finds one record that nobody has decided since the order was carried out. "
                    : $"The search finds {undecidedCandidates} records that nobody has decided since the order was carried out. ")
                + "Set aside what the order does not cover, and log the same paper as a further order for what it does.");
    }
}
