using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An order's history (roadmap 1.18, PR 3): service, modifications, expiry changes, custody notices, terminations,
/// related orders and the records it arose from. Every change is refused while another user has the order open (D22),
/// and on a deleted order. Each raises one <see cref="ProtectionOrderHistoryRecordedDomainEvent"/> naming the entry,
/// never its text.
/// </summary>
public sealed partial class ProtectionOrder
{
    public const int MaxServiceEntries = 50;
    public const int MaxModifications = 50;
    public const int MaxExpiryChanges = 50;
    public const int MaxCustodyNotices = 50;
    public const int MaxTerminations = 20;
    public const int MaxRelatedOrders = 20;

    private readonly List<ProtectionOrderServiceEntry> _serviceEntries = [];
    public IReadOnlyList<ProtectionOrderServiceEntry> ServiceEntries => _serviceEntries.AsReadOnly();

    private readonly List<ProtectionOrderModification> _modifications = [];
    public IReadOnlyList<ProtectionOrderModification> Modifications => _modifications.AsReadOnly();

    private readonly List<ProtectionOrderExpiryChange> _expiryChanges = [];
    public IReadOnlyList<ProtectionOrderExpiryChange> ExpiryChanges => _expiryChanges.AsReadOnly();

    private readonly List<ProtectionOrderCustodyNotice> _custodyNotices = [];
    public IReadOnlyList<ProtectionOrderCustodyNotice> CustodyNotices => _custodyNotices.AsReadOnly();

    private readonly List<ProtectionOrderTermination> _terminations = [];
    public IReadOnlyList<ProtectionOrderTermination> Terminations => _terminations.AsReadOnly();

    private readonly List<ProtectionOrderRelatedOrder> _relatedOrders = [];
    public IReadOnlyList<ProtectionOrderRelatedOrder> RelatedOrders => _relatedOrders.AsReadOnly();

    /// <summary>The incident the order arose from, if recorded.</summary>
    public Guid? IncidentId { get; private set; }

    /// <summary>The arrest the order arose from (a magistrate's order at magistration), if recorded.</summary>
    public Guid? ArrestId { get; private set; }

    /// <summary>
    /// The expiry columns move only by <see cref="ChangeExpiry"/>, and the record links only by <see cref="LinkRecords"/>,
    /// each its own request, so neither moves the version an edit of the order began with (#278).
    /// </summary>
    public override bool IsSavedSeparately(string column) =>
        column is nameof(ExpiryKind) or nameof(ExpiresOn) or nameof(ExpiresAtTime) or nameof(IncidentId) or nameof(ArrestId);

    /// <summary>The termination that stands (not withdrawn), if any: at most one (D17).</summary>
    public ProtectionOrderTermination? StandingTermination() => _terminations.FirstOrDefault(t => !t.IsWithdrawn);

    /// <summary>The last recorded modification still standing, the order's latest version for service (D16, D19).</summary>
    public ProtectionOrderModification? LatestModification() =>
        _modifications.Where(m => !m.IsWithdrawn).OrderBy(m => m.ModifiedOn).ThenBy(m => m.RecordedAtUtc).LastOrDefault();

    /// <summary>Whether the order as it now stands is served, by this agency's records (D16).</summary>
    public ProtectionOrderServiceState ServiceState()
    {
        var entries = _serviceEntries.Where(e => !e.IsWithdrawn).ToList();
        var served = entries.Where(e => e.Outcome == ProtectionOrderServiceOutcome.Served).ToList();
        var latest = LatestModification()?.Id;
        if (served.Any(e => e.ModificationId == latest))
            return ProtectionOrderServiceState.Served;
        if (served.Count > 0)
            return ProtectionOrderServiceState.ModificationNotServed;
        return entries.Count > 0 ? ProtectionOrderServiceState.NotServed : ProtectionOrderServiceState.NoServiceRecorded;
    }

    /// <summary>The latest custody notice still standing (D20), if any.</summary>
    public ProtectionOrderCustodyNotice? LatestCustodyNotice() =>
        _custodyNotices.Where(n => !n.IsWithdrawn).OrderBy(n => n.OccurredOn).ThenBy(n => n.RecordedAtUtc).LastOrDefault();

    /// <summary>Records that the order, or a modification of it, was served or that service was attempted (D16).</summary>
    public Guid RecordService(ProtectionOrderServiceInput input, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange(context);
        if (_serviceEntries.Count >= MaxServiceEntries)
            throw Invalid($"An order holds at most {MaxServiceEntries} service entries.");

        DateOnly versionDate;
        if (input.ModificationId is { } modificationId)
        {
            var modification = _modifications.FirstOrDefault(m => m.Id == modificationId && !m.IsWithdrawn)
                ?? throw Invalid("The modification served is not on this order.");
            versionDate = modification.ModifiedOn;
        }
        else
        {
            versionDate = IssuedOn;
        }

        if (input.ServedOn < versionDate)
            throw Invalid("The order cannot be served before the version served was issued.");
        if (input.ServedOn > agencyToday)
            throw Invalid("Service cannot be recorded for a future date.");
        if (StandingTermination() is { } termination && input.ServedOn > termination.EffectiveOn)
            throw Invalid("The order cannot be served after it was terminated.");
        if (ExpiryKind == ProtectionOrderExpiryKind.Date && ExpiresOn is { } expiresOn && input.ServedOn > expiresOn)
            throw Invalid("The order cannot be served after its expiry date.");

        var servedByText = Clean(input.ServedByText, ProtectionOrderServiceEntry.ServedByTextMaxLength, "Who served it");
        if ((input.ServedByUserId is null) == (servedByText is null))
            throw Invalid("Name who served the order: a user of the agency, or another agency or person.");

        var place = Clean(input.Place, ProtectionOrderServiceEntry.PlaceMaxLength, "The place of service");
        var notes = Clean(input.Notes, ProtectionOrderServiceEntry.NotesMaxLength, "The notes");
        var entry = new ProtectionOrderServiceEntry(Id, input, servedByText, place, notes, context.UserId);
        _serviceEntries.Add(entry);
        Raise(ProtectionOrderHistoryKind.Service, entry.Id, ProtectionOrderHistoryAction.Recorded, context);
        return entry.Id;
    }

    public void WithdrawService(Guid entryId, string reason, IModificationContext context) =>
        Withdraw(_serviceEntries, entryId, reason, ProtectionOrderHistoryKind.Service, context);

    /// <summary>Records a court modification, before its terms are edited; it becomes the version to serve (D19).</summary>
    public Guid RecordModification(ProtectionOrderModificationInput input, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange(context);
        if (_modifications.Count >= MaxModifications)
            throw Invalid($"An order holds at most {MaxModifications} modifications.");
        if (input.ModifiedOn < IssuedOn)
            throw Invalid("A modification cannot be dated before the order was issued.");
        if (input.ModifiedOn > agencyToday)
            throw Invalid("A modification cannot be dated in the future.");
        EnsureReceipt(input.ReceivedOn, input.ModifiedOn, agencyToday);

        var modification = new ProtectionOrderModification(Id, input,
            Clean(input.CourtText, ProtectionOrderModification.CourtTextMaxLength, "The court"),
            Clean(input.Summary, ProtectionOrderModification.SummaryMaxLength, "The summary"),
            context.UserId);
        _modifications.Add(modification);
        Raise(ProtectionOrderHistoryKind.Modification, modification.Id, ProtectionOrderHistoryAction.Recorded, context);
        return modification.Id;
    }

    public void WithdrawModification(Guid modificationId, string reason, IModificationContext context)
    {
        if (_serviceEntries.Any(e => e.ModificationId == modificationId && !e.IsWithdrawn))
            throw Invalid("Withdraw the service of this modification first.");
        Withdraw(_modifications, modificationId, reason, ProtectionOrderHistoryKind.Modification, context);
    }

    /// <summary>
    /// Changes the stated expiry, the only way it changes (D6): what the court or the law set, why, and when the
    /// agency learned of it. Every earlier expiry stays in the history.
    /// </summary>
    public Guid ChangeExpiry(ProtectionOrderExpiryChangeInput input, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Expiry);
        EnsureHistoryCanChange(context);
        if (_expiryChanges.Count >= MaxExpiryChanges)
            throw Invalid($"An order holds at most {MaxExpiryChanges} expiry changes.");
        EnsureReceipt(input.ReceivedOn, IssuedOn, agencyToday);
        var note = Clean(input.Note, ProtectionOrderExpiryChange.NoteMaxLength, "The note");
        if (input.Reason == ProtectionOrderExpiryChangeReason.Other && note is null)
            throw Invalid("Say why the expiry changed.");

        var previous = new ProtectionOrderExpiry(ExpiryKind, ExpiresOn, ExpiresAtTime);
        if (previous == input.Expiry)
            throw Invalid("The new expiry is the same as the current one.");

        var (kind, expiresOn, expiresAtTime) = (ExpiryKind, ExpiresOn, ExpiresAtTime);
        try
        {
            ApplyExpiry(input.Expiry);
        }
        catch
        {
            (ExpiryKind, ExpiresOn, ExpiresAtTime) = (kind, expiresOn, expiresAtTime);
            throw;
        }
        var change = new ProtectionOrderExpiryChange(Id, previous, input, note, context.UserId);
        _expiryChanges.Add(change);
        Raise(ProtectionOrderHistoryKind.ExpiryChange, change.Id, ProtectionOrderHistoryAction.Recorded, context);
        return change.Id;
    }

    /// <summary>Records that the restrained person was confined or released (D20). It never changes the expiry by itself.</summary>
    public Guid RecordCustodyNotice(ProtectionOrderCustodyNoticeInput input, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange(context);
        if (_custodyNotices.Count >= MaxCustodyNotices)
            throw Invalid($"An order holds at most {MaxCustodyNotices} custody notices.");
        if (input.OccurredOn > agencyToday)
            throw Invalid("A custody notice cannot be dated in the future.");
        if (input.ReceivedOn > agencyToday)
            throw Invalid("The date received cannot be in the future.");
        if (input.ReceivedOn < input.OccurredOn)
            throw Invalid("A custody notice cannot be received before the date it reports.");

        var notice = new ProtectionOrderCustodyNotice(Id, input,
            Clean(input.Note, ProtectionOrderCustodyNotice.NoteMaxLength, "The note"), context.UserId);
        _custodyNotices.Add(notice);
        Raise(ProtectionOrderHistoryKind.CustodyNotice, notice.Id, ProtectionOrderHistoryAction.Recorded, context);
        return notice.Id;
    }

    public void WithdrawCustodyNotice(Guid noticeId, string reason, IModificationContext context) =>
        Withdraw(_custodyNotices, noticeId, reason, ProtectionOrderHistoryKind.CustodyNotice, context);

    /// <summary>
    /// Records that the court ended the order from a date (D17), which may be after today: the status changes on that
    /// date. The order stays on record. <paramref name="input"/>'s superseding order is checked by the caller to be
    /// another order of the agency.
    /// </summary>
    public Guid Terminate(ProtectionOrderTerminationInput input, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange(context);
        if (StandingTermination() is not null)
            throw Invalid("The order already has a termination. Withdraw it first if it was recorded in error.");
        if (_terminations.Count >= MaxTerminations)
            throw Invalid($"An order holds at most {MaxTerminations} terminations.");
        if (input.EffectiveOn < IssuedOn)
            throw Invalid("A termination cannot take effect before the order was issued.");
        EnsureReceipt(input.ReceivedOn, IssuedOn, agencyToday);
        if (input.SupersedingOrderId == Id)
            throw Invalid("An order cannot supersede itself.");
        if (input.SupersedingOrderId is not null && input.Kind != ProtectionOrderTerminationKind.Superseded)
            throw Invalid("A superseding order is named only when the order was superseded.");

        var termination = new ProtectionOrderTermination(Id, input,
            Clean(input.CourtText, ProtectionOrderTermination.CourtTextMaxLength, "The court"),
            Clean(input.Note, ProtectionOrderTermination.NoteMaxLength, "The note"),
            context.UserId);
        _terminations.Add(termination);
        Raise(ProtectionOrderHistoryKind.Termination, termination.Id, ProtectionOrderHistoryAction.Recorded, context);
        return termination.Id;
    }

    public void WithdrawTermination(Guid terminationId, string reason, IModificationContext context) =>
        Withdraw(_terminations, terminationId, reason, ProtectionOrderHistoryKind.Termination, context);

    /// <summary>Links another order of the agency (D18), checked by the caller. A link never changes either status.</summary>
    public Guid LinkRelatedOrder(ProtectionOrderRelatedOrderInput input, IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange(context);
        if (input.OtherOrderId == Id || input.OtherOrderId == Guid.Empty)
            throw Invalid("Choose another order.");
        if (_relatedOrders.Any(r => r.OtherOrderId == input.OtherOrderId && r.Kind == input.Kind))
            throw Invalid("That order is already linked this way.");
        if (_relatedOrders.Count >= MaxRelatedOrders)
            throw Invalid($"An order links at most {MaxRelatedOrders} other orders.");

        var link = new ProtectionOrderRelatedOrder(Id, input,
            Clean(input.Note, ProtectionOrderRelatedOrder.NoteMaxLength, "The note"), context.UserId);
        _relatedOrders.Add(link);
        Raise(ProtectionOrderHistoryKind.RelatedOrder, link.Id, ProtectionOrderHistoryAction.Recorded, context, otherOrderId: link.OtherOrderId);
        return link.Id;
    }

    public void UnlinkRelatedOrder(Guid linkId, IModificationContext context)
    {
        EnsureHistoryCanChange(context);
        var link = _relatedOrders.FirstOrDefault(r => r.Id == linkId)
            ?? throw EntryNotFound("That link is not on this order.");
        _relatedOrders.Remove(link);
        Raise(ProtectionOrderHistoryKind.RelatedOrder, link.Id, ProtectionOrderHistoryAction.Removed, context, otherOrderId: link.OtherOrderId);
    }

    /// <summary>
    /// Records the incident and the arrest the order arose from, either one or neither; the caller has checked that each
    /// record newly named is one of the agency the user may read, and passes a link the user cannot see through unchanged.
    /// Returns false when nothing changed.
    /// </summary>
    public bool LinkRecords(Guid? incidentId, Guid? arrestId, IModificationContext context)
    {
        EnsureHistoryCanChange(context);
        if (IncidentId == incidentId && ArrestId == arrestId)
            return false;
        IncidentId = incidentId;
        ArrestId = arrestId;
        var action = incidentId is null && arrestId is null ? ProtectionOrderHistoryAction.Removed : ProtectionOrderHistoryAction.Recorded;
        Raise(ProtectionOrderHistoryKind.RecordLinks, Id, action, context, incidentId: incidentId, arrestId: arrestId);
        return true;
    }

    private void EnsureHistoryCanChange(IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureNotDeleted();
        EnsureCanModify(context);
    }

    /// <summary>When the agency received something from outside (D21): not in the future, not long before it existed.</summary>
    private static void EnsureReceipt(DateOnly receivedOn, DateOnly notBefore, DateOnly agencyToday)
    {
        if (receivedOn > agencyToday)
            throw Invalid("The date received cannot be in the future.");
        if (receivedOn < notBefore.AddDays(-1))
            throw Invalid("The date received cannot be before the date it reports.");
    }

    private void Withdraw<T>(List<T> entries, Guid entryId, string reason, ProtectionOrderHistoryKind kind, IModificationContext context)
        where T : ProtectionOrderHistoryEntry
    {
        EnsureHistoryCanChange(context);
        var text = Clean(reason, ProtectionOrderHistoryEntry.ReasonMaxLength, "The reason")
            ?? throw Invalid("Say why the entry is withdrawn.");
        var entry = entries.FirstOrDefault(e => e.Id == entryId)
            ?? throw EntryNotFound("That entry is not on this order.");
        entry.Withdraw(context.UserId, text);
        Raise(kind, entry.Id, ProtectionOrderHistoryAction.Withdrawn, context);
    }

    private void Raise(ProtectionOrderHistoryKind kind, Guid entryId, ProtectionOrderHistoryAction action, IModificationContext context,
        Guid? otherOrderId = null, Guid? incidentId = null, Guid? arrestId = null) =>
        AddDomainEvent(new ProtectionOrderHistoryRecordedDomainEvent(Id, kind, entryId, action, context.UserId, otherOrderId, incidentId, arrestId));
}
