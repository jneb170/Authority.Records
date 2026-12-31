using System.Globalization;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>What an inspection order says beside what every order says (D19, amendment B12): who may see the sealed records, why, and until when.</summary>
/// <param name="InspectorKind">One of the kinds of inspector the order's kind can name (<see cref="CourtOrderKind.Inspectors"/>).</param>
/// <param name="InspectorName">The person or the office the order names. Never in an event or an audit message.</param>
/// <param name="Purpose">What the order allows the inspection for, in the order's words.</param>
/// <param name="EndsOn">The last day the order allows it, on the agency's calendar.</param>
/// <param name="ReleasedTo">
/// Where the court ordered the records released after the inspection (Texas: Family Code 58.260(b)), the petitioner they are released to; null where it did
/// not.
/// </param>
public sealed record CourtOrderInspectionDetails(string? InspectorKind, string? InspectorName, string? Purpose, DateOnly? EndsOn, string? ReleasedTo = null);

/// <summary>
/// One print of a record under an inspection order (D19), kept on the order with what the order said when it was made: the order is the record of who was
/// shown a sealed record, and a later correction of whom it names changes nothing about a paper that is out. The output log's row names the order alone.
/// </summary>
public sealed class CourtOrderInspectionPrint
{
    public Guid OrderId { get; private set; }

    /// <summary>The id of its row in the output log, which has its number, when it was made, by whom, and whether it was handed out.</summary>
    public Guid Id { get; private set; }

    /// <summary>The line of the order whose record was printed.</summary>
    public Guid LineId { get; private set; }

    public string InspectorKind { get; private set; } = string.Empty;

    /// <summary>Whom the order let see the records. Never in an event or an audit message, as the rest of what was typed from the order.</summary>
    public string InspectorName { get; private set; } = string.Empty;

    public string Purpose { get; private set; } = string.Empty;
    public DateOnly EndsOn { get; private set; }

    /// <summary>The petitioner the copy was released to by the court; null for a copy made to be inspected.</summary>
    public string? ReleasedTo { get; private set; }

    private CourtOrderInspectionPrint() { }

    internal CourtOrderInspectionPrint(Guid orderId, Guid outputId, Guid lineId, string inspectorKind, string inspectorName, string purpose, DateOnly endsOn, string? releasedTo)
    {
        OrderId = orderId;
        Id = outputId;
        LineId = lineId;
        InspectorKind = inspectorKind;
        InspectorName = inspectorName;
        Purpose = purpose;
        EndsOn = endsOn;
        ReleasedTo = releasedTo;
    }
}

// The inspection order (roadmap 1.20; 3.3 D19, amendment B12). It changes no record and gives nobody a wider read: it lets a custodian of records print the
// sealed records it lists for the person it names, until its last day. It runs Received, then CarriedOut when a custodian opens it, then Verified when the
// inspection is over. No scope is confirmed and no second person is asked: the custodian is the one person the law lets reach these records, and every
// print is logged against the order. Its own close never reduces it: it is the record of who was shown a sealed record. Once other orders have removed every
// record it lists it is reduced as any order left with no record is (B11 (4)), and forgets whom it named and for whom each print was made.
public sealed partial class CourtOrder
{
    /// <summary>For an inspection order: which kind of inspector it names (<see cref="CourtOrderKind.Inspectors"/>); null for every other order.</summary>
    public string? InspectorKind { get; private set; }

    /// <summary>For an inspection order: the person or the office it lets see the records. Never in an event or an audit message.</summary>
    public string? InspectorName { get; private set; }

    /// <summary>For an inspection order: what the inspection is allowed for. Never in an event.</summary>
    public string? InspectionPurpose { get; private set; }

    /// <summary>For an inspection order: the last day on which a record is printed under it.</summary>
    public DateOnly? InspectionEndsOn { get; private set; }

    /// <summary>
    /// For an inspection order: the petitioner the court ordered the records released to after the inspection (Texas: Family Code 58.260(b)); null where it did
    /// not. A print is then marked as released to them. Never in an event.
    /// </summary>
    public string? InspectionReleasedTo { get; private set; }

    /// <summary>Whether the order lets somebody see sealed records and does nothing else (D19).</summary>
    public bool IsInspection => Effect == CourtOrders.Inspect;

    private readonly List<CourtOrderInspectionPrint> _inspectionPrints = [];

    /// <summary>For an inspection order: every print made under it (<see cref="CourtOrderInspectionPrint"/>), in no order.</summary>
    public IReadOnlyList<CourtOrderInspectionPrint> InspectionPrints => _inspectionPrints.AsReadOnly();

    /// <summary>
    /// Whether the paper goes to somebody who is not a criminal justice agency (B12): what the law keeps from such a person is left out of it. It does where
    /// the inspector is one, or of a kind the order's kind no longer knows, and where the court released the records to anybody but the prosecutor, court or
    /// department that inspects them, because nothing says what else a petitioner is: the narrower print is the safe one.
    /// </summary>
    public bool InspectionCopyIsPrivate =>
        IsInspection && (Kind().FindInspector(InspectorKind) is not { IsCriminalJustice: true }
                         || (InspectionReleasedTo is { } petitioner && !string.Equals(petitioner, InspectorName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Corrects whom an inspection order names, why, and until when, while the order is open: a court extends an inspection, or orders a release after it.</summary>
    public void SetInspection(CourtOrderInspectionDetails details)
    {
        EnsureInspection();
        if (!IsOpen)
            throw new DomainException("court-order.status", "The order is closed.");
        ApplyInspection(Kind(), details);
        // Opened, all that is left is to close it when the inspection is over: that is the day it is worked to.
        if (Status == CourtOrders.CarriedOut)
            WorkToInspectionEnd();
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("inspection details corrected"));
    }

    /// <summary>
    /// A custodian of records opens the order (D19): from now until its last day the records it lists can be printed for the person it names. There is no scope
    /// to confirm, because nothing is changed.
    /// </summary>
    /// <param name="scopeVersion">The list of records the custodian was shown.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    public void OpenInspection(Guid scopeVersion, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        EnsureInspection();
        if (Status != CourtOrders.Received)
            throw new DomainException("court-order.status", Status == CourtOrders.Noticed
                ? "Only a petition has been noticed. Record that the order itself arrived first."
                : "Only a received inspection order can be opened.");
        if (IsOnHold)
            throw new DomainException("court-order.hold", "The order is on hold.");
        EnsureScopeAsShown(scopeVersion);
        if (_scopeLines.Count == 0)
            throw new DomainException("court-order.scope", "No record is on this order. Put the sealed records the order lists on it first.");
        EnsureInspectionNotEnded(today);
        foreach (var line in _scopeLines)
            line.Opened(nowUtc);
        CarriedOutAtUtc = nowUtc;
        CarriedOutByUserId = byUserId;
        WorkToInspectionEnd();
        SetStatus(CourtOrders.CarriedOut);
    }

    /// <summary>
    /// The line whose record is to be printed for the inspector, or a refusal: the order is open, its last day has not passed (D19), and no other order took the
    /// person out of the record or removed it since (PR 10c). Whether the record is still sealed is the application's to ask.
    /// </summary>
    /// <param name="today">Today on the agency's calendar.</param>
    public CourtOrderScopeLine EnsureInspectionPrints(Guid lineId, DateOnly today)
    {
        EnsureInspection();
        if (Status != CourtOrders.CarriedOut)
            throw new DomainException("court-order.status", IsOpen
                ? "A custodian of records opens the inspection order before anything is printed under it."
                : "The inspection order is closed.");
        EnsureInspectionNotEnded(today);
        return LineStillOfPerson(lineId);
    }

    /// <summary>A line whose record is still there and still names the order's person. Of any other nothing is printed: what is left on it is other people's.</summary>
    private CourtOrderScopeLine LineStillOfPerson(Guid lineId)
    {
        var line = Line(lineId);
        return line.IsEndedAsRemoved || line.IsPersonOut
            ? throw new DomainException(CourtOrders.PersonCode, "Another order took the person out of this record, or removed it. Nothing is printed of it.")
            : line;
    }

    /// <summary>
    /// A custodian of records says whose record a line's is, or corrects it: the person whom a copy for somebody who is not a criminal justice agency is about, so
    /// that it is known who on the record is another juvenile (B12). While the order is open, before it is opened and after: a court can release the records to
    /// the petitioner later. The scope is the same one, and nobody is named in the event.
    /// </summary>
    /// <returns>
    /// Whether it changed. What was answered of the order's texts was read with somebody else in mind then, or with nobody, and has to go, of its other lines too:
    /// a text can be on more than one.
    /// </returns>
    public bool NamePersonOfInspectionLine(Guid lineId, Guid nameId)
    {
        EnsureInspection();
        if (!IsOpen)
            throw new DomainException("court-order.status", "The order is closed.");
        if (nameId == Guid.Empty)
            throw new DomainException(CourtOrders.PersonCode, "Say whose record it is.");
        var line = LineStillOfPerson(lineId);
        if (line.PersonNameId == nameId)
            return false;
        line.KeepPerson(nameId);
        ClearProposedClose();
        MarkContentChanged();
        AddDomainEvent(Changed("whose record a line is about was said"));
        return true;
    }

    /// <summary>
    /// Refuses the review of what a copy for somebody who is not a criminal justice agency prints, unless this is an open order whose copy goes to such a person
    /// (<see cref="InspectionCopyIsPrivate"/>). It can be done before the order is opened. An order on hold may be read for: nothing is printed by it.
    /// </summary>
    /// <param name="scopeVersion">The list of records the custodian was shown; null to only read.</param>
    public void EnsureInspectionTextsCanBeReviewed(Guid? scopeVersion = null)
    {
        EnsureInspection();
        if (!IsOpen)
            throw new DomainException("court-order.status", "The order is closed.");
        if (!InspectionCopyIsPrivate)
            throw new DomainException(CourtOrders.InspectionCode,
                "The records are printed whole for a criminal justice agency. Only a copy for anybody else is read through first.");
        if (scopeVersion is { } shown)
            EnsureScopeAsShown(shown);
    }

    /// <summary>
    /// A record was printed for the inspector: kept with what the order says now (<see cref="CourtOrderInspectionPrint"/>), in the save that logs the paper.
    /// It gives the order a new version, so that a correction, a close or a lift of the seal made at the same moment refuses one of the two.
    /// </summary>
    /// <param name="outputId">The print's row in the output log.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    public void AddInspectionPrint(Guid lineId, Guid outputId, DateOnly today)
    {
        var line = EnsureInspectionPrints(lineId, today);
        _inspectionPrints.Add(new CourtOrderInspectionPrint(
            Id, outputId, line.Id, InspectorKind!, InspectorName!, InspectionPurpose!, InspectionEndsOn!.Value, InspectionReleasedTo));
        MarkContentChanged();
    }

    /// <summary>
    /// A custodian of records closes the order (D19, B12): the inspection is over, with no letter owed; or, before it was opened, the order was logged in
    /// error or the court took it back, which takes saying why. One custodian closes it: nothing was changed that a second person would check.
    /// </summary>
    public void CloseInspection(string? note, Guid byUserId, DateTime nowUtc)
    {
        EnsureInspection();
        var text = Clean(note, CourtOrders.NoteMaxLength, "court-order.note");
        switch (Status)
        {
            case CourtOrders.CarriedOut:
                CloseAs(CourtOrders.Verified, text, byUserId, nowUtc);
                break;
            case CourtOrders.Noticed or CourtOrders.Received:
                if (text is null)
                    throw new DomainException("court-order.note", "Say why the order is closed before any record was printed under it.");
                CloseAs(CourtOrders.Withdrawn, text, byUserId, nowUtc);
                break;
            default:
                throw new DomainException("court-order.status", "The order is closed.");
        }
    }

    /// <summary>
    /// The seal came off a record it lists (a sealing order was lifted), or another order removed one: an open inspection order that lists nothing sealed any more has nothing left to show
    /// and closes (B12). One that still lists a sealed record stays open for it; a print of the others is refused because they are not sealed.
    /// </summary>
    /// <param name="stillSealed">Those of the records it lists that are sealed now, by whichever order, a case by its report.</param>
    /// <param name="byUserId">Null for the check after a restore, which ends what another order removed again.</param>
    /// <returns>Whether the order closed.</returns>
    public bool SealLifted(IReadOnlySet<Guid> stillSealed, Guid? byUserId, DateTime nowUtc)
    {
        if (!IsInspection || !IsOpen || _scopeLines.Count == 0)
            return false;
        if (_scopeLines.Any(l => stillSealed.Contains(l.RecordId)))
        {
            // Whatever is being done with the order now was begun while the record was sealed: an opening or a print of it is refused with the lift.
            MarkContentChanged();
            return false;
        }
        CloseAs(Status == CourtOrders.CarriedOut ? CourtOrders.Verified : CourtOrders.Withdrawn, CourtOrders.InspectionSealLiftedNote, byUserId, nowUtc);
        return true;
    }

    /// <summary>The queue lists open orders by the date each is worked to: an opened inspection is due to be closed after its last day.</summary>
    private void WorkToInspectionEnd()
    {
        DueOn = InspectionEndsOn;
        DueBasis = CourtOrders.InspectionEndBasis;
        DueSetByHand = false;
        DueNote = null;
    }

    private void EnsureInspection()
    {
        if (!IsInspection)
            throw new DomainException(CourtOrders.InspectionCode, "Only an inspection order is worked this way.");
    }

    /// <summary>Refuses a step that only an order with a scope to confirm takes: an inspection order is opened and closed by a custodian of records.</summary>
    private void EnsureNotInspection(string step)
    {
        if (IsInspection)
            throw new DomainException(CourtOrders.InspectionCode,
                $"An inspection order changes no record, so {step}. A custodian of records opens it, prints the records for the person it names, and closes it.");
    }

    private void EnsureInspectionNotEnded(DateOnly today)
    {
        if (InspectionEndsOn is not { } ends)
            throw new DomainException(CourtOrders.InspectionCode, "Give the last day the order allows the inspection.");
        if (ends < today)
            throw new DomainException(CourtOrders.InspectionEndedCode,
                $"The inspection this order allows ended on {ends.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}. Nothing is printed under it after that day. "
                + "If the court allowed more time, correct the order's last day.");
    }

    /// <summary>What an inspection order must say, and what no other order may: asked when it is logged and whenever it is corrected.</summary>
    private void ApplyInspection(CourtOrderKind kind, CourtOrderInspectionDetails? details)
    {
        if (kind.Effect != CourtOrders.Inspect)
        {
            if (details is not null)
                throw new DomainException(CourtOrders.InspectionCode, "Only an inspection order names somebody who may see sealed records.");
            return;
        }

        var inspectors = kind.Inspectors ?? [];
        if (details is null || kind.FindInspector(details.InspectorKind) is null)
            throw new DomainException(CourtOrders.InspectionCode,
                $"Say whom the order lets see the records: {string.Join(", ", inspectors.Select(i => i.Code))}.");
        var name = Clean(details.InspectorName, CourtOrders.InspectorNameMaxLength, CourtOrders.InspectionCode)
            ?? throw new DomainException(CourtOrders.InspectionCode, "Name the person or the office the order lets see the records.");
        var purpose = Clean(details.Purpose, CourtOrders.InspectionPurposeMaxLength, CourtOrders.InspectionCode)
            ?? throw new DomainException(CourtOrders.InspectionCode, "Say what the order allows the inspection for.");
        if (details.EndsOn is not { } ends)
            throw new DomainException(CourtOrders.InspectionCode,
                "Give the last day the order allows the inspection. Where the order gives none, give the day the inspection is to be over; it can be corrected.");
        InspectorKind = details.InspectorKind;
        InspectorName = name;
        InspectionPurpose = purpose;
        InspectionEndsOn = ends;
        InspectionReleasedTo = Clean(details.ReleasedTo, CourtOrders.InspectorNameMaxLength, CourtOrders.InspectionCode);
    }
}
