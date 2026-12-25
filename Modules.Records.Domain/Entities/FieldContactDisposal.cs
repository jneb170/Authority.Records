using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>Where a <see cref="FieldContactDisposal"/> stands.</summary>
public static class FieldContactDisposalStatuses
{
    /// <summary>Proposed, and nothing removed: somebody has yet to confirm it.</summary>
    public const string Proposed = "Proposed";

    /// <summary>Confirmed and carried out. It cannot be undone.</summary>
    public const string Confirmed = "Confirmed";

    /// <summary>Taken back before anything was removed.</summary>
    public const string Withdrawn = "Withdrawn";

    public static readonly IReadOnlyList<string> All = [Proposed, Confirmed, Withdrawn];
}

/// <summary>
/// The disposal of field contacts whose retention period has run out (roadmap 1.17, D20): proposed by one person, confirmed by a second unless
/// the agency lets one do both, and carried out as it is confirmed. What stays of it is the record of the act: which contacts by number, under
/// which item of the retention schedule, why, who and when. It names nobody who was on them.
/// </summary>
/// <remarks>
/// Nothing makes one but a person's proposal, and nothing carries one out but a person's confirmation. That each contact may still be disposed of
/// is asked again as it is confirmed, by the caller: a hold, a report or a court order that came in between always wins.
/// </remarks>
public sealed class FieldContactDisposal : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public const int ScheduleItemMaxLength = 100;
    public const int ReasonMaxLength = FieldContact.ReasonMaxLength;

    /// <summary>The refusal of a proposal, or of the confirming of one, that breaks a rule of the disposal itself.</summary>
    public const string Code = "field-contact.disposal";

    /// <summary>The refusal of a proposal that is confirmed or withdrawn already.</summary>
    public const string NotOpenCode = "field-contact.disposal-not-open";

    /// <summary>The refusal of the person who proposed it, where a second person has to confirm.</summary>
    public const string AnotherUserCode = "field-contact.disposal-another-user";

    /// <summary>The refusal of a selection of which something may not be disposed of, or not any more.</summary>
    public const string SelectionChangedCode = "field-contact.disposal-selection-changed";

    /// <summary>The refusal of a confirmation that met another save of the same records. Nothing was removed.</summary>
    public const string BusyCode = "field-contact.disposal-busy";

    private readonly List<FieldContactDisposalLine> _lines = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="FieldContactDisposalStatuses"/>.</summary>
    public string Status { get; private set; } = FieldContactDisposalStatuses.Proposed;

    /// <summary>The item of the agency's retention schedule the contacts are disposed of under, as typed.</summary>
    public string ScheduleItem { get; private set; } = string.Empty;

    /// <summary>
    /// Why, as typed, for as long as the record of the disposal is kept: it should name nobody, and a protected victim it does name is written with
    /// the pseudonym (<c>FieldContactPseudonyms</c>). None once the proposal is withdrawn.
    /// </summary>
    public string? Reason { get; private set; }

    /// <summary>
    /// Whether the agency asked for a second person when it was proposed. A setting that changes in between can ask for one, and never lets a
    /// proposal that asked for one do without.
    /// </summary>
    public bool RequiresAnotherUser { get; private set; }

    public DateTime ProposedAtUtc { get; private set; }
    public Guid ProposedByUserId { get; private set; }

    /// <summary>When it was confirmed or withdrawn; null while it is open.</summary>
    public DateTime? DecidedAtUtc { get; private set; }
    public Guid? DecidedByUserId { get; private set; }

    /// <summary>How many contacts it names.</summary>
    public int ContactCount { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; } = Guid.NewGuid();

    public IReadOnlyList<FieldContactDisposalLine> Lines => _lines;

    private FieldContactDisposal() { } // EF

    /// <summary>Proposes the disposal of <paramref name="contacts"/>, which the caller has found expired and open to the person who proposes it.</summary>
    /// <param name="requiresAnotherUser">Whether the agency's setting asks for a second person now.</param>
    public static FieldContactDisposal Propose(
        Guid jurisdictionId, Guid agencyId, IReadOnlyCollection<FieldContact> contacts, string scheduleItem, string reason,
        bool requiresAnotherUser, DateTime nowUtc, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        if (contacts.Count == 0)
            throw new DomainException(Code, "Choose the field contacts to dispose of.");
        if (contacts.Any(c => c.JurisdictionId != jurisdictionId || c.AgencyId != agencyId))
            throw new InvalidOperationException("A disposal names contacts of its own agency.");
        if (userId == Guid.Empty)
            throw new DomainException(Code, "A disposal is proposed by a signed-in user.");

        var disposal = new FieldContactDisposal
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ScheduleItem = FieldContact.Clean(scheduleItem, ScheduleItemMaxLength, "The retention schedule item")
                ?? throw new DomainException(Code, "Give the retention schedule item these field contacts are disposed of under."),
            Reason = FieldContact.Clean(reason, ReasonMaxLength, "The reason")
                ?? throw new DomainException(FieldContact.ReasonRequiredCode, "Give the reason to dispose of these field contacts."),
            RequiresAnotherUser = requiresAnotherUser,
            ProposedAtUtc = nowUtc,
            ProposedByUserId = userId,
            ContactCount = contacts.Count,
        };
        disposal._lines.AddRange(contacts.OrderBy(c => c.RecordNumber).Select((c, i) => new FieldContactDisposalLine(disposal.Id, c, i + 1)));
        disposal.AddDomainEvent(new FieldContactDisposalProposedDomainEvent(disposal.Id, disposal.ContactCount, requiresAnotherUser, userId));
        return disposal;
    }

    /// <summary>
    /// Refuses whoever may not confirm it as it stands: a proposal already decided, one that changed since they read it, or the person who
    /// proposed it where a second person is asked for, then or now.
    /// </summary>
    /// <param name="expectedVersion">The <see cref="ContentVersion"/> the caller read.</param>
    /// <param name="anotherUserAskedForNow">Whether the agency's setting asks for a second person now.</param>
    public void EnsureMayConfirm(Guid expectedVersion, bool anotherUserAskedForNow, Guid userId)
    {
        EnsureOpen();
        EnsureVersion(expectedVersion);
        if (userId == Guid.Empty)
            throw new DomainException(Code, "A disposal is confirmed by a signed-in user.");
        if (!MayBeConfirmedBy(userId, anotherUserAskedForNow))
            throw new DomainException(AnotherUserCode, "Someone other than the person who proposed this disposal must confirm it.");
    }

    /// <summary>Whether <paramref name="userId"/> is enough to confirm it, by who proposed it alone.</summary>
    public bool MayBeConfirmedBy(Guid userId, bool anotherUserAskedForNow) =>
        userId != ProposedByUserId || !(RequiresAnotherUser || anotherUserAskedForNow);

    /// <summary>
    /// Puts what was typed as it may be read by anybody, whatever reports the contacts were tied to: a protected victim by the pseudonym. What
    /// has grown past its length is cut.
    /// </summary>
    public void Reword(string scheduleItem, string? reason)
    {
        EnsureOpen();
        ScheduleItem = Cut(scheduleItem, ScheduleItemMaxLength);
        Reason = reason is null ? null : Cut(reason, ReasonMaxLength);
    }

    /// <summary>
    /// Records that the contacts were disposed of. The event names them by number and nobody on them: their entries in the audit log are emptied,
    /// and this one says what became of them.
    /// </summary>
    public void Confirm(Guid expectedVersion, bool anotherUserAskedForNow, DateTime nowUtc, Guid userId)
    {
        EnsureMayConfirm(expectedVersion, anotherUserAskedForNow, userId);
        Decide(FieldContactDisposalStatuses.Confirmed, nowUtc, userId);
        AddDomainEvent(new FieldContactDisposalConfirmedDomainEvent(
            Id, [.. _lines.OrderBy(l => l.Sequence).Select(l => l.RecordNumber)], ProposedByUserId, userId));
    }

    /// <summary>
    /// Takes the proposal back. Nothing was removed, and the reason typed goes: the contacts live on, and it is no longer why anything was done.
    /// </summary>
    public void Withdraw(DateTime nowUtc, Guid userId)
    {
        EnsureOpen();
        Reason = null;
        Decide(FieldContactDisposalStatuses.Withdrawn, nowUtc, userId);
        AddDomainEvent(new FieldContactDisposalWithdrawnDomainEvent(Id, ContactCount, userId));
    }

    private static string Cut(string text, int maxLength) => text.Length > maxLength ? text[..maxLength] : text;

    private void EnsureOpen()
    {
        if (Status != FieldContactDisposalStatuses.Proposed)
            throw new DomainException(NotOpenCode, Status == FieldContactDisposalStatuses.Confirmed
                ? "This disposal is already confirmed." : "This disposal was withdrawn.");
    }

    private void EnsureVersion(Guid expected)
    {
        if (expected != ContentVersion)
            throw new RecordVersionConflictException("disposal");
    }

    private void Decide(string status, DateTime nowUtc, Guid userId)
    {
        Status = status;
        DecidedAtUtc = nowUtc;
        DecidedByUserId = userId;
        MarkContentChanged();
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;
}

/// <summary>A field contact a <see cref="FieldContactDisposal"/> names. It outlives what the contact said, so it holds its number and no more.</summary>
public sealed class FieldContactDisposalLine
{
    public Guid Id { get; private set; }
    public Guid DisposalId { get; private set; }
    public Guid FieldContactId { get; private set; }
    public long RecordNumber { get; private set; }
    public int Sequence { get; private set; }

    private FieldContactDisposalLine() { } // EF

    internal FieldContactDisposalLine(Guid disposalId, FieldContact contact, int sequence)
    {
        Id = Guid.NewGuid();
        DisposalId = disposalId;
        FieldContactId = contact.Id;
        RecordNumber = contact.RecordNumber;
        Sequence = sequence;
    }
}
