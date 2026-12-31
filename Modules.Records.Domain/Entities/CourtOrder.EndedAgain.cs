using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>How an order ended, as the carried-out journal has it (roadmap 1.20 PR 10b; specification 3.3, D28, D29).</summary>
/// <param name="JournalEntryId">The entry that says so.</param>
/// <param name="Status"><see cref="CourtOrders.Verified"/>, <see cref="CourtOrders.NoRecords"/>, or <see cref="CourtOrders.Withdrawn"/> for one whose person a later order took out of its records.</param>
/// <param name="ByUserId">Who ended it.</param>
/// <param name="ReceivedOn">The day the agency had got the order.</param>
/// <param name="Letters">Every letter that was recorded as sent by then.</param>
public sealed record CourtOrderEnded(
    Guid JournalEntryId, string Status, DateTime AtUtc, Guid? ByUserId, DateOnly? ReceivedOn, IReadOnlyList<CourtOrderEndedLetter> Letters);

/// <summary>A letter that was recorded as sent (<see cref="CourtOrderLetter"/>).</summary>
public sealed record CourtOrderEndedLetter(string Kind, DateOnly SentOn, string Method, bool IsOfEarlierReceipt);

/// <summary>
/// An order that had ended, and that a restored backup brought back as it was before, or without which the backup is (roadmap 1.20 PR 10b, D29). The register
/// had forgotten its person, and does so again on the word of the carried-out journal.
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>
    /// A restored backup has this order from before it was carried out, and the journal says that it was, and ended since. Its scope is what the journal says was
    /// carried out, whatever the backup had: a scope that was open again, a line more or a line less. A record the order let the agency keep in ordinary use has
    /// no entry in the journal, and stays as the backup has it. A line of an order that let somebody see records has none either, and neither has one of an order
    /// to seal that exempted every record it had: it stays where its record is gone, and has ended with that (B11 (4)).
    /// </summary>
    /// <param name="lines">Every line the journal has of the order. Their records are gone, or as the order left them.</param>
    /// <param name="goneRecords">Of the records on the order's own lines, those that are not there, and what can still be known of each.</param>
    /// <param name="today">On the agency's calendar: a record kept closed of which nobody said when to look again is looked at now.</param>
    public void CarryOutAsJournaled(
        IReadOnlyCollection<CourtOrderMarkedLine> lines, IReadOnlyCollection<CourtOrderGoneRecord> goneRecords, DateTime carriedOutAtUtc, DateOnly today, DateTime nowUtc)
    {
        if (CarriedOutAtUtc is not null || IsFinishedBySystem || CourtOrders.FinalOutcomes.Contains(Status) || (MarksRecords && lines.Count > 0))
            throw new InvalidOperationException("The order is not one that can have been carried out and have ended since.");
        // Such an order ended because another removed every one of its records: a line of one that is there was taken off before. Not that of an inspection order whose
        // person a later order took out of it (PR 10c).
        var endedWithItsRecords = IsInspection || MarksRecords;
        CourtOrderGoneRecord? Gone(CourtOrderScopeLine line) => goneRecords.FirstOrDefault(r => r.RecordType == line.RecordType && r.RecordId == line.RecordId);
        _scopeLines.RemoveAll(l => !lines.Any(j => j.LineId == l.Id && j.RecordType == l.RecordType && j.RecordId == l.RecordId)
                                   && !(endedWithItsRecords ? Gone(l) is not null || (IsInspection && l.IsPersonOut)
                                       : l is { Disposition: CourtOrders.Retain, RetainClosed: not true } && lines.All(j => j.RecordId != l.RecordId)));
        foreach (var kept in _scopeLines.Where(l => lines.All(j => j.LineId != l.Id)))
        {
            kept.LeftAgain(carriedOutAtUtc);
            // Every record that an inspection order listed was sealed (D19).
            if (endedWithItsRecords && Gone(kept) is { } gone)
                kept.EndAsRemoved(gone.WasRestricted, IsInspection || gone.WasSealed, nowUtc);
        }
        foreach (var line in lines)
        {
            if (_scopeLines.Find(l => l.Id == line.LineId) is not { } there)
                _scopeLines.Add(there = CourtOrderScopeLine.WrittenAgain(Id, line, carriedOutAtUtc));
            there.DoneAsJournaled(line, carriedOutAtUtc, today);
        }
        ScopeVersion = Guid.NewGuid();
        ClearHold();
        ClearProposedClose();
        (CarriedOutAtUtc, Status) = (carriedOutAtUtc, CourtOrders.CarriedOut);
        MarkContentChanged();
        AddDomainEvent(Changed("carried out again after a restored backup"));
    }

    /// <summary>
    /// The journal says that this order ended, and a restored backup has it from before (D29): it ends again, and the register forgets the person (D28). Its
    /// letters are those the journal names, the ones among them that the backup does not have.
    /// </summary>
    /// <remarks>An order that marked its records ends so only once another order has removed every one of them (B11 (4)): the caller ends those lines first.</remarks>
    public void EndAgain(CourtOrderEnded ended, CourtOrderReduction reduction)
    {
        var canEnd = ended.Status switch
        {
            CourtOrders.Verified => CarriedOutAtUtc is not null
                && (CourtOrders.ForgetsPerson(Effect, CourtOrders.Verified) || _scopeLines.TrueForAll(l => l.IsEndedAsRemoved || (IsInspection && l.IsPersonOut))),
            CourtOrders.NoRecords => CarriedOutAtUtc is null && CourtOrders.ForgetsPerson(Effect, CourtOrders.NoRecords),
            CourtOrders.Withdrawn => CarriedOutAtUtc is null,
            _ => false,
        };
        if (!canEnd || IsReduced || IsFinishedBySystem || (CourtOrders.FinalOutcomes.Contains(Status) && Status != ended.Status))
            throw new InvalidOperationException("The order is not one that can have ended so.");
        // One on which nothing was found has none: what the backup has was taken off before the order was closed.
        if (ended.Status == CourtOrders.NoRecords)
            _scopeLines.Clear();
        // One that was withdrawn ended so because nobody was left on any of its records.
        else if (ended.Status == CourtOrders.Withdrawn)
            _scopeLines.ForEach(l => l.PersonOut(keepName: false));
        // Of an order that found nothing the entry says who ended it, and not who confirmed that nothing was found: that is known where the backup has it.
        if (Status != ended.Status)
            (ClosedAtUtc, ClosedByUserId) = (ended.AtUtc, ended.Status == CourtOrders.NoRecords ? null : ended.ByUserId);
        SetLettersAsJournaled(ended);
        ReceivedOn = ended.ReceivedOn ?? ReceivedOn;
        Status = ended.Status;
        if (!IsLifted)
            Lift = null;
        Reduce(reduction);
        ReductionSaidBy(ended.JournalEntryId);
        AddDomainEvent(Changed("ended again after a restored backup"));
    }

    /// <summary>
    /// The order was reduced just now because its last record was removed again (<see cref="EndAsRemoved"/>), as it had been the first time: it ended then.
    /// </summary>
    public void EndedAsJournaled(CourtOrderEnded ended)
    {
        if (Status != ended.Status)
            throw new InvalidOperationException("The order did not end as the journal says.");
        // One can have been recorded after the backup was made: of an order that marked its records the certificate can go once it is verified.
        SetLettersAsJournaled(ended);
        ReductionSaidBy(ended.JournalEntryId);
        (ClosedAtUtc, ClosedByUserId) = (ended.AtUtc, ended.ByUserId);
    }

    private void SetLettersAsJournaled(CourtOrderEnded ended)
    {
        foreach (var letter in ended.Letters)
        {
            if (_letters.Find(l => l.Kind == letter.Kind) is { } there)
                there.Replace(letter.SentOn, letter.Method);
            else
                _letters.Add(there = new CourtOrderLetter(Id, letter.Kind, letter.SentOn, letter.Method));
            if (letter.IsOfEarlierReceipt)
                there.OrderCameAgain();
        }
    }

    /// <summary>
    /// Writes an order that had ended again in a register that a restored backup left without it (D29): with what the register still said of it, and the records
    /// the journal names. Which record the order let the agency keep in ordinary use, and what lifts the retention of one it keeps closed, are on the paper alone.
    /// </summary>
    /// <param name="number">The order's own number, or another where that one was given out again since.</param>
    /// <param name="lines">
    /// Every line the journal has of the order, one of a record kept closed among them. Whether everyone could open a record that is gone can no longer be asked:
    /// the caller says no.
    /// </param>
    /// <param name="carriedOutAtUtc">When the journal says that it was carried out; null for one that found no records, or was withdrawn.</param>
    /// <param name="ofRetainedLineId">
    /// The line of another order from which the journal says this one was logged, to destroy a record kept closed (<see cref="OfRetainedLineId"/>), or null.
    /// </param>
    public static CourtOrder WriteEndedAgain(
        Guid id, Guid jurisdictionId, Guid agencyId, int year, long number, CourtOrderKind kind, IReadOnlyCollection<CourtOrderMarkedLine> lines,
        DateTime? carriedOutAtUtc, CourtOrderEnded ended, DateOnly today, DateTime nowUtc, Guid? ofRetainedLineId = null)
    {
        if (id == Guid.Empty || jurisdictionId == Guid.Empty || agencyId == Guid.Empty || year <= 0 || number <= 0)
            throw new ArgumentException("A court order belongs to an agency, and has its number.");
        if ((ended.Status != CourtOrders.Verified) != carriedOutAtUtc is null || (carriedOutAtUtc is null && lines.Count > 0))
            throw new ArgumentException("An order that was carried out says when, and one that was not has no lines.");
        var order = new CourtOrder
        {
            Id = id, JurisdictionId = jurisdictionId, AgencyId = agencyId, Year = year, Number = number, KindCode = kind.Code, Effect = kind.Effect,
            Status = carriedOutAtUtc is null ? CourtOrders.Received : CourtOrders.CarriedOut, ScopeVersion = Guid.NewGuid(),
            LoggedAtUtc = carriedOutAtUtc ?? ended.AtUtc, CarriedOutAtUtc = carriedOutAtUtc, OfRetainedLineId = ofRetainedLineId,
        };
        foreach (var line in lines)
        {
            var written = CourtOrderScopeLine.WrittenAgain(id, line, carriedOutAtUtc!.Value);
            written.DoneAsJournaled(line, carriedOutAtUtc.Value, today);
            order._scopeLines.Add(written);
            // An order that marked its records ended because another removed every one of them.
            if (order.MarksRecords)
                written.EndAsRemoved(wasRestricted: true, line.Marked.WasSealed, nowUtc);
        }
        order.EndAgain(ended, CourtOrderReduction.Of(keepsCourtReference: false));
        return order;
    }
}
